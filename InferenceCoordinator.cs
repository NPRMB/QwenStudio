using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

internal sealed class InferenceCoordinator : IDisposable
{
    readonly Func<bool> isImageBusy;
    readonly Func<bool> isComfyOwnedAndIdle;
    readonly Func<CancellationToken, Task> tryFreeComfyVramAsync;
    readonly Func<ITextInferenceClient> getActiveClient;
    readonly Func<DirectorSettings> getSettings;

    // Separate gates: local GPU operations serialize via gpuGate; online text runs
    // serialize via onlineTextGate without touching local GPU state or ComfyUI.
    readonly SemaphoreSlim gpuGate = new SemaphoreSlim(1, 1);
    readonly SemaphoreSlim onlineTextGate = new SemaphoreSlim(1, 1);
    readonly object stateLock = new object();
    readonly Timer idleTimer;

    GpuOwnerState ownerState = GpuOwnerState.Idle;
    TextEngineState textState = TextEngineState.Stopped;
    int activeTextSerial;
    int idleTimeoutSeconds;
    int idleRemainingSeconds;
    bool exporting;
    bool imageAcquired;
    bool idleUnloadTriggered;
    bool disposed;

    CancellationTokenSource activeLocalTextCts;
    CancellationTokenSource activeOnlineTextCts;
    ITextInferenceClient loadedLocalClient;

    public GpuOwnerState OwnerState
    {
        get { lock (stateLock) { return ownerState; } }
    }

    public TextEngineState TextState
    {
        get { lock (stateLock) { return textState; } }
    }

    public int ActiveTextSerial
    {
        get { lock (stateLock) { return activeTextSerial; } }
    }

    public int IdleRemainingSeconds
    {
        get { lock (stateLock) { return idleRemainingSeconds; } }
    }

    public event Action StateChanged;

    public InferenceCoordinator(
        Func<bool> isImageBusy,
        Func<bool> isComfyOwnedAndIdle,
        Func<CancellationToken, Task> tryFreeComfyVramAsync,
        Func<ITextInferenceClient> getActiveClient,
        Func<DirectorSettings> getSettings)
    {
        this.isImageBusy = isImageBusy;
        this.isComfyOwnedAndIdle = isComfyOwnedAndIdle;
        this.tryFreeComfyVramAsync = tryFreeComfyVramAsync;
        this.getActiveClient = getActiveClient;
        this.getSettings = getSettings;

        DirectorSettings s = getSettings != null ? getSettings() : null;
        int initialTimeout = s != null ? s.IdleUnloadSeconds : 120;
        idleTimeoutSeconds = initialTimeout < 0 ? 0 : initialTimeout;
        idleTimer = new Timer(OnIdleTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public async Task<T> RunTextOperationAsync<T>(
        bool requiresGpuIfLocal,
        Func<int, ITextInferenceClient, CancellationToken, Task<T>> work,
        CancellationToken externalToken)
    {
        if (work == null) throw new ArgumentNullException("work");
        ThrowIfDisposed();

        ITextInferenceClient client = getActiveClient != null ? getActiveClient() : null;
        if (client == null)
            throw new DirectorTextException(TextBackendErrorKind.Unknown, "未配置可用的文本推理客户端。");

        bool usesLocalGpu = client.IsLocal && requiresGpuIfLocal;
        if (!usesLocalGpu)
            {
            var remote = client as RemoteOpenAiClient;
            if (remote != null)
                using (var snapshot = remote.Freeze())
                    return await RunOnlineOrNoGpuTextAsync(snapshot, work, externalToken).ConfigureAwait(false);
            return await RunOnlineOrNoGpuTextAsync(client, work, externalToken).ConfigureAwait(false);
        }

        return await RunLocalGpuTextAsync(client, work, externalToken).ConfigureAwait(false);
    }

    public async Task<bool> AcquireForImageAsync(bool cancelActiveText, CancellationToken token)
    {
        if (IsDisposed()) return false;

        // Deadlock prevention: cancel in-flight local text BEFORE waiting on gpuGate.
        if (cancelActiveText)
            CancelLocalTextOnly();

        bool entered = false;
        try
        {
            await gpuGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            if (IsDisposed() || token.IsCancellationRequested) return false;

            ITextInferenceClient localClient = GetLocalClientToUnload();
            if (localClient != null && localClient.IsReady)
            {
                lock (stateLock)
                {
                    ownerState = GpuOwnerState.HandingOffToImage;
                    textState = TextEngineState.Stopping;
                    idleRemainingSeconds = 0;
                    DisarmIdleTimerLocked();
                }
                NotifyStateChanged();

                await localClient.UnloadAsync().ConfigureAwait(false);

                lock (stateLock)
                {
                    if (loadedLocalClient == localClient) loadedLocalClient = null;
                    textState = TextEngineState.Stopped;
                }
            }

            if (IsDisposed() || token.IsCancellationRequested)
            {
                lock (stateLock)
                {
                    if (ownerState == GpuOwnerState.HandingOffToImage)
                        ownerState = GpuOwnerState.Idle;
                }
                NotifyStateChanged();
                return false;
            }

            lock (stateLock)
            {
                imageAcquired = true;
                ownerState = GpuOwnerState.ImageActive;
                idleRemainingSeconds = 0;
                DisarmIdleTimerLocked();
            }
            NotifyStateChanged();
            return true;
        }
        finally
        {
            if (entered) ReleaseGateQuietly(gpuGate);
        }
    }

    public void ReleaseImage()
    {
        bool changed = false;
        lock (stateLock)
        {
            if (imageAcquired || ownerState == GpuOwnerState.ImageActive)
            {
                imageAcquired = false;
                if (ownerState == GpuOwnerState.ImageActive)
                    ownerState = GpuOwnerState.Idle;
                changed = true;
            }
        }
        if (changed) NotifyStateChanged();
    }

    public void CancelActiveText()
    {
        CancellationTokenSource localCts = null;
        CancellationTokenSource onlineCts = null;
        bool changed = false;

        lock (stateLock)
        {
            localCts = activeLocalTextCts;
            onlineCts = activeOnlineTextCts;
            if (localCts != null || onlineCts != null)
            {
                textState = TextEngineState.Cancelling;
                changed = true;
            }
        }

        CancelQuietly(localCts);
        CancelQuietly(onlineCts);
        if (changed) NotifyStateChanged();
    }

    public async Task UnloadLocalTextAsync(string reason)
    {
        if (IsDisposed()) return;

        // Cancel any active local text operation first so gpuGate does not stall.
        CancelLocalTextOnly();

        bool entered = false;
        try
        {
            await gpuGate.WaitAsync().ConfigureAwait(false);
            entered = true;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            ITextInferenceClient localClient = GetLocalClientToUnload();
            if (localClient == null)
            {
                lock (stateLock)
                {
                    idleRemainingSeconds = 0;
                    DisarmIdleTimerLocked();
                    if (ownerState == GpuOwnerState.TextWarm) ownerState = GpuOwnerState.Idle;
                    if (textState == TextEngineState.Ready) textState = TextEngineState.Stopped;
                }
                NotifyStateChanged();
                return;
            }

            lock (stateLock)
            {
                textState = TextEngineState.Stopping;
                idleRemainingSeconds = 0;
                DisarmIdleTimerLocked();
            }
            NotifyStateChanged();

            try
            {
                await localClient.UnloadAsync().ConfigureAwait(false);
            }
            finally
            {
                lock (stateLock)
                {
                    if (loadedLocalClient == localClient) loadedLocalClient = null;
                    textState = TextEngineState.Stopped;
                    if (ownerState != GpuOwnerState.ImageActive)
                        ownerState = GpuOwnerState.Idle;
                    idleRemainingSeconds = 0;
                    DisarmIdleTimerLocked();
                }
                NotifyStateChanged();
            }
        }
        finally
        {
            if (entered) ReleaseGateQuietly(gpuGate);
        }
    }

    public void PauseIdleTimerForExport(bool exporting)
    {
        lock (stateLock)
        {
            this.exporting = exporting;
            if (!exporting && !disposed && ownerState == GpuOwnerState.TextWarm && textState == TextEngineState.Ready && idleTimeoutSeconds > 0)
                ArmIdleTimerLocked();
        }
        NotifyStateChanged();
    }

    public void ResetIdleTimer()
    {
        bool changed = false;
        lock (stateLock)
        {
            if (ownerState == GpuOwnerState.TextWarm && textState == TextEngineState.Ready && idleTimeoutSeconds > 0)
            {
                idleRemainingSeconds = idleTimeoutSeconds;
                ArmIdleTimerLocked();
                changed = true;
            }
        }
        if (changed) NotifyStateChanged();
    }

    public void UpdateIdleTimeout(int seconds)
    {
        lock (stateLock)
        {
            idleTimeoutSeconds = seconds < 0 ? 0 : seconds;
            if (ownerState == GpuOwnerState.TextWarm && textState == TextEngineState.Ready)
            {
                idleRemainingSeconds = idleTimeoutSeconds;
                if (idleTimeoutSeconds > 0) ArmIdleTimerLocked();
                else DisarmIdleTimerLocked();
            }
            else if (idleTimeoutSeconds == 0)
            {
                idleRemainingSeconds = 0;
                DisarmIdleTimerLocked();
            }
        }
        NotifyStateChanged();
    }

    public void Dispose()
    {
        CancellationTokenSource localCts;
        CancellationTokenSource onlineCts;
        ITextInferenceClient localClient;

        lock (stateLock)
        {
            if (disposed) return;
            disposed = true;
            localCts = activeLocalTextCts;
            onlineCts = activeOnlineTextCts;
            localClient = loadedLocalClient;
            loadedLocalClient = null;
            DisarmIdleTimerLocked();
        }

        try { idleTimer.Dispose(); }
        catch (Exception) { }

        CancelQuietly(localCts);
        CancelQuietly(onlineCts);

        if (localClient == null && getActiveClient != null)
        {
            try
            {
                ITextInferenceClient active = getActiveClient();
                if (active != null && active.IsLocal) localClient = active;
            }
            catch (Exception) { }
        }

        if (localClient != null)
        {
            try
            {
                // Bounded teardown (<= 2.5s) on thread pool to avoid UI sync-context deadlock.
                Task.Run(delegate { return localClient.UnloadAsync(); }).Wait(2500);
            }
            catch (Exception) { }
        }

        try { gpuGate.Dispose(); }
        catch (Exception) { }
        try { onlineTextGate.Dispose(); }
        catch (Exception) { }
    }

    async Task<T> RunOnlineOrNoGpuTextAsync<T>(
        ITextInferenceClient client,
        Func<int, ITextInferenceClient, CancellationToken, Task<T>> work,
        CancellationToken externalToken)
    {
        await onlineTextGate.WaitAsync(externalToken).ConfigureAwait(false);
        CancellationTokenSource runCts = null;
        bool failed = false;
        try
        {
            ThrowIfDisposed();
            runCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            int serial;
            lock (stateLock)
            {
                serial = ++activeTextSerial;
                activeOnlineTextCts = runCts;
                if (!client.IsLocal && (ownerState == GpuOwnerState.Idle || ownerState == GpuOwnerState.ImageActive))
                    textState = TextEngineState.Generating;
            }
            NotifyStateChanged();

            return await work(serial, client, runCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            lock (stateLock)
            {
                if (runCts != null && activeOnlineTextCts == runCts)
                    activeOnlineTextCts = null;
                if (ownerState == GpuOwnerState.TextWarm && loadedLocalClient != null)
                {
                    textState = TextEngineState.Ready;
                    if (!disposed && idleTimeoutSeconds > 0) ArmIdleTimerLocked();
                }
                else if (!client.IsLocal && (ownerState == GpuOwnerState.Idle || ownerState == GpuOwnerState.ImageActive))
                {
                    if (failed && !client.IsReady) textState = TextEngineState.Error;
                    else textState = client.IsReady ? TextEngineState.Ready : TextEngineState.Stopped;
                }
            }
            DisposeQuietly(runCts);
            ReleaseGateQuietly(onlineTextGate);
            NotifyStateChanged();
        }
    }

    async Task<T> RunLocalGpuTextAsync<T>(
        ITextInferenceClient client,
        Func<int, ITextInferenceClient, CancellationToken, Task<T>> work,
        CancellationToken externalToken)
    {
        await gpuGate.WaitAsync(externalToken).ConfigureAwait(false);
        CancellationTokenSource runCts = null;
        bool enteredWork = false;
        bool failed = false;

        try
        {
            ThrowIfDisposed();

            bool busyNow;
            lock (stateLock) { busyNow = imageAcquired || ownerState == GpuOwnerState.ImageActive; }
            if (!busyNow && isImageBusy != null && isImageBusy()) busyNow = true;

            if (busyNow)
            {
                throw new DirectorTextException(TextBackendErrorKind.Cancelled,
                    "画室正在生图，请等当前批次完成后再使用本地文字助手（或切换到在线 API）。");
            }

            runCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            int serial;
            bool alreadyWarm = client.IsReady;

            lock (stateLock)
            {
                serial = ++activeTextSerial;
                activeLocalTextCts = runCts;
                loadedLocalClient = client;
                enteredWork = true;
                idleRemainingSeconds = 0;
                DisarmIdleTimerLocked();
                ownerState = alreadyWarm ? GpuOwnerState.TextGenerating : GpuOwnerState.HandingOffToText;
                textState = alreadyWarm ? TextEngineState.Generating : TextEngineState.Loading;
            }
            NotifyStateChanged();

            if (!alreadyWarm && isComfyOwnedAndIdle != null && isComfyOwnedAndIdle() && tryFreeComfyVramAsync != null)
            {
                try
                {
                    await tryFreeComfyVramAsync(runCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Best-effort VRAM release only; never block local LLM load if ComfyUI /free fails.
                }
            }

            runCts.Token.ThrowIfCancellationRequested();

            lock (stateLock)
            {
                ownerState = client.IsReady ? GpuOwnerState.TextGenerating : GpuOwnerState.TextLoading;
                textState = client.IsReady ? TextEngineState.Generating : TextEngineState.Loading;
            }
            NotifyStateChanged();

            return await work(serial, client, runCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            bool notify = false;
            lock (stateLock)
            {
                if (runCts != null && activeLocalTextCts == runCts)
                    activeLocalTextCts = null;

                if (enteredWork)
                {
                    notify = true;
                    if (client.IsReady)
                    {
                        ownerState = GpuOwnerState.TextWarm;
                        textState = TextEngineState.Ready;
                        idleRemainingSeconds = idleTimeoutSeconds;
                        if (idleTimeoutSeconds > 0 && !disposed) ArmIdleTimerLocked();
                        else DisarmIdleTimerLocked();
                    }
                    else
                    {
                        if (loadedLocalClient == client) loadedLocalClient = null;
                        if (ownerState != GpuOwnerState.ImageActive)
                            ownerState = GpuOwnerState.Idle;
                        textState = failed ? TextEngineState.Error : TextEngineState.Stopped;
                        idleRemainingSeconds = 0;
                        DisarmIdleTimerLocked();
                    }
                }
            }
            DisposeQuietly(runCts);
            ReleaseGateQuietly(gpuGate);
            if (notify) NotifyStateChanged();
        }
    }

    void CancelLocalTextOnly()
    {
        CancellationTokenSource localCts;
        bool changed = false;
        lock (stateLock)
        {
            localCts = activeLocalTextCts;
            if (localCts != null)
            {
                textState = TextEngineState.Cancelling;
                changed = true;
            }
        }
        CancelQuietly(localCts);
        if (changed) NotifyStateChanged();
    }

    ITextInferenceClient GetLocalClientToUnload()
    {
        lock (stateLock)
        {
            if (loadedLocalClient != null) return loadedLocalClient;
        }
        if (getActiveClient != null)
        {
            ITextInferenceClient active = getActiveClient();
            if (active != null && active.IsLocal) return active;
        }
        return null;
    }

    void OnIdleTick(object state)
    {
        bool triggerUnload = false;
        bool changed = false;

        lock (stateLock)
        {
            if (disposed || idleUnloadTriggered || exporting || idleTimeoutSeconds <= 0)
                return;

            if (ownerState != GpuOwnerState.TextWarm || textState != TextEngineState.Ready)
                return;

            if (idleRemainingSeconds > 0)
            {
                idleRemainingSeconds--;
                changed = true;
            }

            if (idleRemainingSeconds <= 0)
            {
                idleUnloadTriggered = true;
                triggerUnload = true;
                DisarmIdleTimerLocked();
            }
        }

        if (changed) NotifyStateChanged();

        if (triggerUnload)
        {
            Task.Run(async delegate
            {
                try
                {
                    await UnloadLocalTextIfStillIdleAsync().ConfigureAwait(false);
                }
                catch (Exception) { }
                finally
                {
                    lock (stateLock) { idleUnloadTriggered = false; }
                }
            });
        }
    }

    async Task UnloadLocalTextIfStillIdleAsync()
    {
        if (IsDisposed()) return;

        bool entered = false;
        try
        {
            entered = await gpuGate.WaitAsync(0).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (!entered) return;

        try
        {
            ITextInferenceClient localClient = null;
            bool shouldUnload = false;
            lock (stateLock)
            {
                if (!disposed &&
                    !exporting &&
                    idleTimeoutSeconds > 0 &&
                    ownerState == GpuOwnerState.TextWarm &&
                    textState == TextEngineState.Ready &&
                    idleRemainingSeconds <= 0)
                {
                    shouldUnload = true;
                    localClient = loadedLocalClient;
                }
                else if (!disposed &&
                    ownerState == GpuOwnerState.TextWarm &&
                    textState == TextEngineState.Ready &&
                    idleTimeoutSeconds > 0)
                {
                    ArmIdleTimerLocked();
                }
            }

            if (!shouldUnload) return;

            if (localClient == null && getActiveClient != null)
            {
                ITextInferenceClient active = getActiveClient();
                if (active != null && active.IsLocal) localClient = active;
            }

            if (localClient == null)
            {
                lock (stateLock)
                {
                    idleRemainingSeconds = 0;
                    DisarmIdleTimerLocked();
                    if (ownerState == GpuOwnerState.TextWarm) ownerState = GpuOwnerState.Idle;
                    if (textState == TextEngineState.Ready) textState = TextEngineState.Stopped;
                }
                NotifyStateChanged();
                return;
            }

            lock (stateLock)
            {
                textState = TextEngineState.Stopping;
                idleRemainingSeconds = 0;
                DisarmIdleTimerLocked();
            }
            NotifyStateChanged();

            try
            {
                await localClient.UnloadAsync().ConfigureAwait(false);
            }
            finally
            {
                lock (stateLock)
                {
                    if (loadedLocalClient == localClient) loadedLocalClient = null;
                    textState = TextEngineState.Stopped;
                    if (ownerState != GpuOwnerState.ImageActive)
                        ownerState = GpuOwnerState.Idle;
                    idleRemainingSeconds = 0;
                    DisarmIdleTimerLocked();
                }
                NotifyStateChanged();
            }
        }
        finally
        {
            ReleaseGateQuietly(gpuGate);
        }
    }

    void ArmIdleTimerLocked()
    {
        if (disposed) return;
        try { idleTimer.Change(1000, 1000); }
        catch (ObjectDisposedException) { }
    }

    void DisarmIdleTimerLocked()
    {
        try { idleTimer.Change(Timeout.Infinite, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    void NotifyStateChanged()
    {
        Action handler = StateChanged;
        if (handler == null) return;
        try { handler(); }
        catch (Exception) { }
    }

    bool IsDisposed()
    {
        lock (stateLock) { return disposed; }
    }

    void ThrowIfDisposed()
    {
        if (IsDisposed()) throw new ObjectDisposedException("InferenceCoordinator");
    }

    static void CancelQuietly(CancellationTokenSource cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (Exception) { }
    }

    static void DisposeQuietly(IDisposable d)
    {
        if (d == null) return;
        try { d.Dispose(); }
        catch (Exception) { }
    }

    static void ReleaseGateQuietly(SemaphoreSlim sem)
    {
        if (sem == null) return;
        try { sem.Release(); }
        catch (ObjectDisposedException) { }
        catch (SemaphoreFullException) { }
    }
}

// Deterministic offline test double for DirectorSession, InferenceCoordinator, and UI tests.
internal sealed class FakeTextClient : ITextInferenceClient
{
    readonly object gate = new object();

    public DirectorProviderKind ProviderKind { get; set; }
    public string DisplayModelName { get; set; }
    public bool IsLocal { get { return ProviderKind == DirectorProviderKind.Local; } }
    public bool IsReady { get; set; }
    public int EffectiveContext { get; set; }
    public string EffectiveBackendSummary { get; set; }

    public int LoadCalls { get; private set; }
    public int UnloadCalls { get; private set; }
    public int TokenCountCalls { get; private set; }
    public List<RequestPlan> RecordedPlans { get; private set; }
    public List<Dictionary<string, object>> RecordedBodies { get; private set; }
    public Queue<CompletionResult> ScriptedResponses { get; private set; }

    public Func<RuntimeOptions, Action<string>, CancellationToken, Task> OnEnsureReady { get; set; }
    public Func<IList<ChatMessage>, CancellationToken, Task<int>> OnCountTokens { get; set; }
    public Func<RequestPlan, Action<string>, Action<string>, CancellationToken, Task<CompletionResult>> OnStream { get; set; }
    public Func<CancellationToken, Task<ProviderTestResult>> OnTestConnection { get; set; }
    public Func<Task> OnUnload { get; set; }

    public FakeTextClient(DirectorProviderKind kind = DirectorProviderKind.Local)
    {
        ProviderKind = kind;
        DisplayModelName = kind == DirectorProviderKind.Local ? "Fake Qwen4" : "Fake Remote Model";
        EffectiveContext = 16384;
        EffectiveBackendSummary = kind == DirectorProviderKind.Local ? "FAKE-LOCAL · ctx 16384" : "FAKE-REMOTE";
        RecordedPlans = new List<RequestPlan>();
        RecordedBodies = new List<Dictionary<string, object>>();
        ScriptedResponses = new Queue<CompletionResult>();
    }

    public async Task EnsureReadyAsync(RuntimeOptions runtime, Action<string> onProgress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate) { LoadCalls++; }
        if (runtime != null && runtime.Context > 0) EffectiveContext = runtime.Context;
        if (OnEnsureReady != null)
        {
            await OnEnsureReady(runtime, onProgress, token).ConfigureAwait(false);
        }
        IsReady = true;
    }

    public Task<int> CountTokensAsync(IList<ChatMessage> messages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate) { TokenCountCalls++; }
        if (OnCountTokens != null) return OnCountTokens(messages, token);
        return Task.FromResult(PromptComposer.EstimateTokensLocal(messages));
    }

    public async Task<CompletionResult> StreamCompletionAsync(
        RequestPlan plan, Action<string> onDelta, Action<string> onStage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (plan != null)
        {
            lock (gate)
            {
                RecordedPlans.Add(plan);
                RecordedBodies.Add(plan.BuildRequestBody());
            }
        }

        if (OnStream != null)
            return await OnStream(plan, onDelta, onStage, token).ConfigureAwait(false);

        CompletionResult next = null;
        lock (gate)
        {
            if (ScriptedResponses.Count > 0)
                next = ScriptedResponses.Dequeue();
        }
        if (next == null)
        {
            next = new CompletionResult
            {
                Text = "Mock output",
                FinishReason = "stop",
                CompletionTokens = 8,
                PromptTokens = plan != null ? plan.InputTokens : 16,
                TotalSeconds = 0.05,
                TokensPerSecond = 160.0
            };
        }

        if (onStage != null) onStage("生成中…");
        if (!string.IsNullOrEmpty(next.Text) && onDelta != null) onDelta(next.Text);
        return next;
    }

    public Task<ProviderTestResult> TestConnectionAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OnTestConnection != null) return OnTestConnection(token);
        return Task.FromResult(new ProviderTestResult
        {
            Success = true,
            Summary = "模拟连接正常",
            Detail = EffectiveBackendSummary,
            ErrorKind = TextBackendErrorKind.None,
            LatencyMs = 1
        });
    }

    public async Task UnloadAsync()
    {
        lock (gate) { UnloadCalls++; }
        IsReady = false;
        if (OnUnload != null) await OnUnload().ConfigureAwait(false);
    }

    public void Dispose()
    {
        IsReady = false;
    }
}
