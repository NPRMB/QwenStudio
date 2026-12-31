using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class LlamaClient : ITextInferenceClient
{
    const int StartupTimeoutSeconds = 360;
    const int PollIntervalMs = 400;
    const int ProgressTickSeconds = 10;

    readonly TextBackend backend;
    readonly Func<TextEnvironmentScan> getAssets;
    readonly Func<DirectorSettings> getSettings;
    readonly HttpClient http;
    readonly object stateGate = new object();

    RuntimeOptions requestedRuntime;
    int effectiveContext;
    string effectiveBackend = "";
    string effectiveKv = "";
    bool effectiveRepair;
    bool readyVerified;
    bool disposed;

    public DirectorProviderKind ProviderKind { get { return DirectorProviderKind.Local; } }
    public string DisplayModelName { get { return "Qwen4 35B A3B IQ2_XS"; } }
    public bool IsLocal { get { return true; } }

    public bool IsReady
    {
        get
        {
            lock (stateGate)
            {
                if (!readyVerified || disposed || backend == null) return false;
            }
            return backend.Running && backend.OwnsListener;
        }
    }

    internal bool Matches(RuntimeOptions options)
    {
        lock (stateGate) return readyVerified && requestedRuntime != null && !requestedRuntime.RequiresReload(options);
    }

    public int EffectiveContext
    {
        get
        {
            if (!IsReady) return 0;
            lock (stateGate) { return effectiveContext; }
        }
    }

    public string EffectiveBackendSummary
    {
        get
        {
            if (!IsReady) return "未加载";
            lock (stateGate)
            {
                return effectiveBackend.ToUpperInvariant() + " · ctx " +
                    effectiveContext.ToString(CultureInfo.InvariantCulture) + " · KV " +
                    effectiveKv + " · Repair " + (effectiveRepair ? "开" : "关");
            }
        }
    }

    public LlamaClient(
        TextBackend backend,
        Func<TextEnvironmentScan> getAssets,
        Func<DirectorSettings> getSettings)
    {
        if (backend == null) throw new ArgumentNullException("backend");
        this.backend = backend;
        this.getAssets = getAssets;
        this.getSettings = getSettings;

        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        };
        http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task EnsureReadyAsync(RuntimeOptions runtime, Action<string> onProgress, CancellationToken token)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();

        RuntimeOptions desired = runtime != null ? runtime.Clone() : BuildRuntimeFromSettings();
        if (desired.Context <= 0) desired.Context = 16384;
        if (string.IsNullOrWhiteSpace(desired.KvMode)) desired.KvMode = "默认";
        if (string.IsNullOrWhiteSpace(desired.Backend)) desired.Backend = "auto";

        bool alreadyReady = false;
        lock (stateGate)
        {
            if (readyVerified && requestedRuntime != null && !requestedRuntime.RequiresReload(desired))
                alreadyReady = true;
        }
        if (alreadyReady && backend.Running && backend.OwnsListener) return;

        if (backend.Running || readyVerified)
            await UnloadAsync().ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

        var assets = await Task.Run(() => {
            var scan = getAssets != null ? getAssets() : null;
            ValidateAssetsForLaunch(scan, desired, onProgress, token);
            return scan;
        }, token).ConfigureAwait(false);

        List<string> candidates = ResolveBackendCandidates(assets, desired.Backend);
        if (candidates.Count == 0)
            throw new DirectorTextException(TextBackendErrorKind.MissingFile,
                "未找到可用的 llama-server.exe 运行时（cuda / vulkan / cpu）。请先在设置中配置运行时目录。");

        Exception lastError = null;
        TextBackendErrorKind lastKind = TextBackendErrorKind.Unknown;

        for (int cIdx = 0; cIdx < candidates.Count; cIdx++)
        {
            string backendName = candidates[cIdx];
            string exePath = assets.BackendExePaths[backendName];
            if (!await Task.Run(() => TextAssets.RuntimeMatches(exePath,backendName,true,
                (m,n) => SafeInvoke(onProgress,m+" "+n+"%"),token,true), token).ConfigureAwait(false))
            {
                lastError = new IOException("运行程序或 DLL 与 b13810 基线不一致，请重新部署。");
                lastKind = TextBackendErrorKind.CorruptFile;
                continue;
            }
            string attemptKv = desired.KvMode;
            int attemptCtx = desired.Context;
            int portRetries = 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                RuntimeOptions attemptOpt = desired.Clone();
                attemptOpt.Context = attemptCtx;
                attemptOpt.KvMode = attemptKv;
                attemptOpt.Backend = backendName;

                SafeInvoke(onProgress, "正在加载 Qwen4 / " + backendName.ToUpperInvariant() +
                    "（上下文 " + attemptCtx.ToString(CultureInfo.InvariantCulture) + " · KV " + attemptKv + "）…");

                string repairPath = desired.RepairLora ? assets.RepairLoraPath : "";
                Exception attemptError = null;
                bool attemptCancelled = false;
                try
                {
                    await Task.Run(delegate
                    {
                        backend.Start(exePath, assets.Shard1Path, repairPath, attemptOpt, backendName);
                    }, token).ConfigureAwait(false);

                    int verifiedCtx = await WaitForHealthyAndVerifyPropsAsync(backendName, attemptCtx, onProgress, token).ConfigureAwait(false);
                    if (verifiedCtx != attemptCtx)
                    {
                        throw new DirectorTextException(TextBackendErrorKind.ContextMismatch,
                            "模型实际上下文窗口（" + verifiedCtx.ToString(CultureInfo.InvariantCulture) +
                            "）与预期（" + attemptCtx.ToString(CultureInfo.InvariantCulture) + "）不一致。");
                    }

                    lock (stateGate)
                    {
                        requestedRuntime = desired.Clone();
                        effectiveContext = verifiedCtx;
                        effectiveBackend = backendName;
                        effectiveKv = NormalizeKvLabel(attemptKv);
                        effectiveRepair = desired.RepairLora;
                        readyVerified = true;
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    attemptCancelled = true;
                }
                catch (Exception ex)
                {
                    attemptError = ex;
                }

                if (attemptCancelled)
                {
                    await StopBackendQuietlyAsync().ConfigureAwait(false);
                    throw new OperationCanceledException(token);
                }

                if (attemptError != null)
                {
                    int exitCode = backend.LastExitCode;
                    string tail = backend.ReadRecentLogTail(4096);
                    await StopBackendQuietlyAsync().ConfigureAwait(false);

                    TextBackendErrorKind kind;
                    var dte = attemptError as DirectorTextException;
                    if (dte != null && dte.Kind != TextBackendErrorKind.Unknown)
                        kind = dte.Kind;
                    else
                        kind = TextBackend.ClassifyLaunchFailure(exitCode, tail);

                    lastKind = kind;
                    lastError = attemptError;

                    if (kind == TextBackendErrorKind.Cancelled)
                        throw new OperationCanceledException(token);

                    if (kind == TextBackendErrorKind.PortConflict && portRetries < 4)
                    {
                        portRetries++;
                        SafeInvoke(onProgress, "本地端口被占用，正在重选空闲端口…");
                        continue;
                    }

                    // Fatal asset or architecture errors: never halve ctx or loop backends.
                    if (kind == TextBackendErrorKind.MissingFile ||
                        kind == TextBackendErrorKind.CorruptFile ||
                        kind == TextBackendErrorKind.UnsupportedArch)
                    {
                        throw new DirectorTextException(kind, FormatLaunchError(kind, backendName, exitCode, tail, attemptError), attemptError);
                    }

                    // Missing DLL / driver incompatibility: never halve ctx; move to next backend if auto.
                    if (kind == TextBackendErrorKind.MissingDll)
                    {
                        SafeInvoke(onProgress, backendName.ToUpperInvariant() + " 运行时缺少依赖或驱动不兼容，尝试切换备用后端…");
                        break;
                    }

                    // OOM or context mismatch: step down KV -> 默认 first, then halve ctx down to 4096.
                    if (kind == TextBackendErrorKind.OutOfMemory || kind == TextBackendErrorKind.ContextMismatch)
                    {
                        if (!string.Equals(NormalizeKvLabel(attemptKv), "默认", StringComparison.Ordinal))
                        {
                            attemptKv = "默认";
                            SafeInvoke(onProgress, "显存不足，自动回退 KV 为默认并重试…");
                            continue;
                        }
                        if (attemptCtx > 4096)
                        {
                            attemptCtx = Math.Max(4096, attemptCtx / 2);
                            SafeInvoke(onProgress, "显存或内存不足，自动将上下文降至 " +
                                attemptCtx.ToString(CultureInfo.InvariantCulture) + " 重试…");
                            continue;
                        }
                        break;
                    }

                    // Non-OOM unknown/timeout error: never halve ctx; try next backend if available.
                    break;
                }
            }
        }

        string finalTail = backend.ReadRecentLogTail(1024);
        throw new DirectorTextException(lastKind,
            FormatLaunchError(lastKind, desired.Backend, backend.LastExitCode, finalTail, lastError), lastError);
    }

    public async Task<int> CountTokensAsync(IList<ChatMessage> messages, CancellationToken token)
    {
        ThrowIfDisposed();
        if (messages == null || messages.Count == 0) return 0;
        if (!IsReady) return PromptComposer.EstimateTokensLocal(messages);

        token.ThrowIfCancellationRequested();

        var wireMessages = new List<Dictionary<string, object>>(messages.Count);
        for (int i = 0; i < messages.Count; i++)
        {
            ChatMessage m = messages[i];
            if (m == null) continue;
            wireMessages.Add(new Dictionary<string, object>
            {
                { "role", m.Role ?? "" },
                { "content", m.Content ?? "" }
            });
        }

        var templateReq = new Dictionary<string, object>
        {
            { "messages", wireMessages },
            { "chat_template_kwargs", new Dictionary<string, object> { { "enable_thinking", false } } }
        };

        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string templateRespText = await PostJsonOwnedAsync("/apply-template", serializer.Serialize(templateReq), 15, token).ConfigureAwait(false);
        var templateObj = serializer.DeserializeObject(templateRespText) as IDictionary<string, object>;
        if (templateObj == null || !templateObj.ContainsKey("prompt"))
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "本地引擎 /apply-template 响应格式异常。");

        string promptText = Convert.ToString(templateObj["prompt"], CultureInfo.InvariantCulture) ?? "";
        var tokReq = new Dictionary<string, object>
        {
            { "content", promptText },
            { "add_special", true },
            { "parse_special", true }
        };

        string tokRespText = await PostJsonOwnedAsync("/tokenize", serializer.Serialize(tokReq), 15, token).ConfigureAwait(false);
        var tokObj = serializer.DeserializeObject(tokRespText) as IDictionary<string, object>;
        if (tokObj == null || !tokObj.ContainsKey("tokens"))
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "本地引擎 /tokenize 响应格式异常。");

        var tokens = tokObj["tokens"] as IList;
        return tokens != null ? tokens.Count : 0;
    }

    public async Task<CompletionResult> StreamCompletionAsync(
        RequestPlan plan, Action<string> onDelta, Action<string> onStage, CancellationToken token)
    {
        ThrowIfDisposed();
        if (plan == null) throw new ArgumentNullException("plan");
        if (!IsReady)
            throw new DirectorTextException(TextBackendErrorKind.Unknown, "本地文本引擎尚未就绪，请先加载模型。");

        token.ThrowIfCancellationRequested();

        string baseUrl = backend.BaseUrl;
        string key = backend.ApiKey;
        if (!backend.OwnsListener)
            throw new DirectorTextException(TextBackendErrorKind.PortConflict, "本地推理端口归属异常，已拒绝发送请求。");

        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        Dictionary<string, object> body = plan.BuildRequestBody();
        string jsonBody = serializer.Serialize(body);

        SafeInvoke(onStage, "处理输入中…");

        Stopwatch sw = Stopwatch.StartNew();
        int monitorGpu = backend.GpuIndex;
        double peakVram = TextBackend.ReadGpuUsedGiB(monitorGpu);
        var stopMonitor = new ManualResetEventSlim(false);
        Thread monitorThread = new Thread(new ThreadStart(delegate
        {
            while (!stopMonitor.Wait(350))
            {
                double current = TextBackend.ReadGpuUsedGiB(monitorGpu);
                if (current > peakVram) peakVram = current;
            }
        })) { IsBackground = true };
        monitorThread.Start();

        HttpResponseMessage response = null;
        Stream responseStream = null;
        try
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1/chat/completions"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string errBody = "";
                    try { errBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false); }
                    catch (Exception) { }
                    string snippet = Truncate(SecretStore.Mask(errBody, key), 320);
                    TextBackendErrorKind kind = ClassifyHttpError((int)response.StatusCode, snippet);
                    throw new DirectorTextException(kind, "本地引擎返回 HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) +
                        (string.IsNullOrEmpty(snippet) ? "" : "：" + snippet));
                }

                SafeInvoke(onStage, "等待首字…");
                responseStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);

                var parser = new SseParser();
                var textBuilder = new StringBuilder(1024);
                byte[] buffer = new byte[4096];
                bool gotFirst = false;
                double firstTokenSec = 0.0;
                bool sawDone = false;

                using (token.Register(delegate
                {
                    DisposeQuietly(responseStream);
                    DisposeQuietly(response);
                }))
                {
                    while (!sawDone)
                    {
                        token.ThrowIfCancellationRequested();
                        int read;
                        try
                        {
                            read = await responseStream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                            throw;
                        }
                        if (read <= 0) break;

                        List<TextStreamChunk> chunks = parser.Feed(buffer, 0, read);
                        ProcessStreamChunks(chunks, textBuilder, sw, key, ref gotFirst, ref firstTokenSec, ref sawDone, onDelta, onStage);
                    }

                    if (!sawDone && !token.IsCancellationRequested)
                    {
                        List<TextStreamChunk> tailChunks = parser.Complete();
                        ProcessStreamChunks(tailChunks, textBuilder, sw, key, ref gotFirst, ref firstTokenSec, ref sawDone, onDelta, onStage);
                    }
                }

                token.ThrowIfCancellationRequested();
                sw.Stop();

                double totalSec = sw.Elapsed.TotalSeconds;
                int compTokens = parser.CompletionTokens > 0 ? parser.CompletionTokens : parser.PredictedN;
                double tps = parser.PredictedPerSecond > 0
                    ? parser.PredictedPerSecond
                    : (compTokens > 0 ? compTokens / Math.Max(0.001, totalSec) : 0.0);
                double peakProc = backend.ReadProcessPeakGiB();
                string finalText = SseParser.CleanReply(textBuilder.ToString());

                var result = new CompletionResult
                {
                    Text = finalText,
                    FinishReason = parser.LastFinishReason ?? "",
                    IsIncomplete = !parser.IsCleanlyCompleted,
                    PromptTokens = parser.PromptTokens,
                    CompletionTokens = compTokens,
                    FirstTokenSeconds = firstTokenSec,
                    TotalSeconds = totalSec,
                    TokensPerSecond = tps,
                    PeakVramGiB = peakVram,
                    PeakProcessGiB = peakProc
                };

                if (result.IsIncomplete)
                {
                    result.ErrorKind = TextBackendErrorKind.ProtocolError;
                    result.ErrorMessage = "流式响应意外中断（未收到结束标记），已保留片段预览但未写入历史。";
                    return result;
                }

                if (finalText.Length == 0)
                    throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "模型未返回正文内容，请增加输出上限或调整参数后重试。");

                return result;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DirectorTextException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw new DirectorTextException(TextBackendErrorKind.NetworkError,
                "本地推理连接异常：" + SecretStore.Mask(ex.Message, key), ex);
        }
        finally
        {
            stopMonitor.Set();
            try { monitorThread.Join(300); }
            catch (Exception) { }
            stopMonitor.Dispose();
            DisposeQuietly(responseStream);
            DisposeQuietly(response);
        }
    }

    public async Task<ProviderTestResult> TestConnectionAsync(CancellationToken token)
    {
        ThrowIfDisposed();
        Stopwatch sw = Stopwatch.StartNew();

        if (IsReady)
        {
            try
            {
                string health = await GetOwnedAsync("/health", 3, token).ConfigureAwait(false);
                sw.Stop();
                return new ProviderTestResult
                {
                    Success = true,
                    Summary = "本地模型服务运行正常",
                    Detail = EffectiveBackendSummary + (string.IsNullOrEmpty(health) ? "" : " · /health 200"),
                    ErrorKind = TextBackendErrorKind.None,
                    LatencyMs = (int)sw.ElapsedMilliseconds
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                sw.Stop();
                return new ProviderTestResult
                {
                    Success = false,
                    Summary = "本地服务状态检查失败",
                    Detail = SecretStore.Mask(ex.Message, backend.ApiKey),
                    ErrorKind = TextBackendErrorKind.NetworkError,
                    LatencyMs = (int)sw.ElapsedMilliseconds
                };
            }
        }

        TextEnvironmentScan assets = getAssets != null ? getAssets() : null;
        sw.Stop();
        if (assets == null)
        {
            return new ProviderTestResult
            {
                Success = false,
                Summary = "尚未配置本地模型目录",
                Detail = "请先在配置中指定 Qwen4 模型与 llama.cpp 运行时目录。",
                ErrorKind = TextBackendErrorKind.MissingFile,
                LatencyMs = (int)sw.ElapsedMilliseconds
            };
        }
        if (!string.IsNullOrEmpty(assets.PairingWarning))
        {
            return new ProviderTestResult
            {
                Success = false,
                Summary = "模型分片配置不完整",
                Detail = assets.PairingWarning,
                ErrorKind = TextBackendErrorKind.MissingFile,
                LatencyMs = (int)sw.ElapsedMilliseconds
            };
        }
        if (!assets.WeightsReady || !assets.AnyRuntimeReady)
        {
            return new ProviderTestResult
            {
                Success = false,
                Summary = "本地模型或运行时未就绪",
                Detail = (!assets.WeightsReady ? "缺少完整 Qwen4 双分片权重；" : "") +
                         (!assets.AnyRuntimeReady ? "缺少可用 llama-server.exe 运行时。" : ""),
                ErrorKind = TextBackendErrorKind.MissingFile,
                LatencyMs = (int)sw.ElapsedMilliseconds
            };
        }

        return new ProviderTestResult
        {
            Success = true,
            Summary = "本地模型与运行时已就绪（按需加载）",
            Detail = "首次发送文字请求时将自动启动 llama-server。",
            ErrorKind = TextBackendErrorKind.None,
            LatencyMs = (int)sw.ElapsedMilliseconds
        };
    }

    public Task UnloadAsync()
    {
        lock (stateGate)
        {
            readyVerified = false;
            effectiveContext = 0;
            effectiveBackend = "";
            effectiveKv = "";
            effectiveRepair = false;
            requestedRuntime = null;
        }
        return Task.Run(delegate
        {
            backend.Stop();
        });
    }

    public void Dispose()
    {
        lock (stateGate)
        {
            if (disposed) return;
            disposed = true;
            readyVerified = false;
        }
        DisposeQuietly(http);
        DisposeQuietly(backend);
    }

    void ValidateAssetsForLaunch(TextEnvironmentScan assets, RuntimeOptions desired, Action<string> onProgress, CancellationToken token)
    {
        if (assets == null)
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "未检测到本地文本模型配置，请先配置模型与运行时路径。");

        if (!string.IsNullOrEmpty(assets.PairingWarning))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, assets.PairingWarning);

        if (string.IsNullOrWhiteSpace(assets.Shard1Path) || !File.Exists(assets.Shard1Path))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "缺少主模型分片 1（00001-of-00002），请补齐后再试。");

        if (string.IsNullOrWhiteSpace(assets.Shard2Path) || !File.Exists(assets.Shard2Path))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "缺少主模型分片 2（00002-of-00002），请补齐后再试。");

        string dir1 = Path.GetDirectoryName(Path.GetFullPath(assets.Shard1Path)) ?? "";
        string dir2 = Path.GetDirectoryName(Path.GetFullPath(assets.Shard2Path)) ?? "";
        if (!string.Equals(dir1, dir2, StringComparison.OrdinalIgnoreCase))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "Qwen4 两个分片文件必须位于同一目录，请勿拆分存放。");

        if (desired.RepairLora && (string.IsNullOrWhiteSpace(assets.RepairLoraPath) || !File.Exists(assets.RepairLoraPath)))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "当前已开启 Repair LoRA，但未找到 Repair LoRA 文件。可补齐该文件或关闭 Repair LoRA。");

        TextAssetManifest manifest = TextAssets.LoadManifest();
        VerifyWeightFile(manifest, "shard1", assets.Shard1Path, "主模型分片 1", onProgress, token);
        VerifyWeightFile(manifest, "shard2", assets.Shard2Path, "主模型分片 2", onProgress, token);
        if (desired.RepairLora)
            VerifyWeightFile(manifest, "repair", assets.RepairLoraPath, "Repair LoRA", onProgress, token);
    }

    static void VerifyWeightFile(
        TextAssetManifest manifest, string role, string filePath, string label,
        Action<string> onProgress, CancellationToken token)
    {
        TextWeightSpec spec = TextAssets.FindWeightByRole(manifest, role);
        if (spec == null) return;

        string err;
        bool ok = TextAssets.VerifySingleFileSha256(
            filePath,
            spec.Bytes,
            spec.Sha256,
            true,
            delegate(string msg, int pct)
            {
                SafeInvoke(onProgress, "正在校验 " + label + " (" + pct.ToString(CultureInfo.InvariantCulture) + "%)…");
            },
            token,
            out err);

        if (!ok)
        {
            TextBackendErrorKind kind = !File.Exists(filePath)
                ? TextBackendErrorKind.MissingFile
                : TextBackendErrorKind.CorruptFile;
            throw new DirectorTextException(kind,
                string.IsNullOrWhiteSpace(err) ? (label + " 校验未通过，文件可能缺失或已损坏。") : err);
        }
    }

    static List<string> ResolveBackendCandidates(TextEnvironmentScan assets, string requested)
    {
        var list = new List<string>();
        if (assets == null || assets.BackendExePaths == null) return list;

        string req = (requested ?? "auto").Trim().ToLowerInvariant();
        string[] order = req == "auto" ? new[] { "cuda", "vulkan", "cpu" } : new[] { req };
        for (int i = 0; i < order.Length; i++)
        {
            string exe;
            if (assets.BackendExePaths.TryGetValue(order[i], out exe) &&
                !string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                list.Add(order[i]);
            }
        }
        return list;
    }

    async Task<int> WaitForHealthyAndVerifyPropsAsync(
        string backendName, int expectedCtx, Action<string> onProgress, CancellationToken token)
    {
        Stopwatch sw = Stopwatch.StartNew();
        int nextNotice = ProgressTickSeconds;
        bool sawOwnedListener = false;

        while (sw.Elapsed.TotalSeconds < StartupTimeoutSeconds)
        {
            token.ThrowIfCancellationRequested();

            if (!backend.Running)
            {
                int exitCode = backend.LastExitCode;
                string tail = backend.ReadRecentLogTail(4096);
                TextBackendErrorKind kind = TextBackend.ClassifyLaunchFailure(exitCode, tail);
                throw new DirectorTextException(kind, FormatLaunchError(kind, backendName, exitCode, tail, null));
            }

            if (sw.Elapsed.TotalSeconds >= nextNotice)
            {
                double vram = TextBackend.ReadGpuUsedGiB(backend.GpuIndex);
                string vramPart = vram > 0.05
                    ? (" · 整卡已用 " + vram.ToString("0.0", CultureInfo.InvariantCulture) + " GiB")
                    : "";
                SafeInvoke(onProgress, "仍在加载 " + backendName.ToUpperInvariant() + " · " +
                    nextNotice.ToString(CultureInfo.InvariantCulture) + " 秒" + vramPart);
                nextNotice += ProgressTickSeconds;
            }

            if (backend.OwnsListener)
            {
                sawOwnedListener = true;
                try
                {
                    using (var reqTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        reqTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                        using (var req = new HttpRequestMessage(HttpMethod.Get, backend.BaseUrl + "/health"))
                        {
                            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", backend.ApiKey);
                            using (var resp = await http.SendAsync(req, reqTimeout.Token).ConfigureAwait(false))
                            {
                                if (resp.StatusCode == HttpStatusCode.OK && backend.OwnsListener)
                                {
                                    int nCtx = await FetchEffectiveContextAsync(token).ConfigureAwait(false);
                                    SafeInvoke(onProgress, "本地模型就绪 · " +
                                        sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒");
                                    return nCtx;
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (token.IsCancellationRequested) throw;
                }
                catch (Exception) { }
            }

            await Task.Delay(PollIntervalMs, token).ConfigureAwait(false);
        }

        throw new DirectorTextException(TextBackendErrorKind.Timeout,
            sawOwnedListener
                ? "本地模型加载超过 360 秒仍未就绪，请检查内存/显存占用或缩小上下文窗口。"
                : "本地引擎超过 360 秒未监听端口，请检查运行时文件与系统日志。");
    }

    async Task<int> FetchEffectiveContextAsync(CancellationToken token)
    {
        string propsText = await GetOwnedAsync("/props", 5, token).ConfigureAwait(false);
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var root = serializer.DeserializeObject(propsText) as IDictionary<string, object>;
        if (root == null)
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "本地引擎 /props 返回数据格式异常。");

        object genObj;
        if (root.TryGetValue("default_generation_settings", out genObj))
        {
            var gen = genObj as IDictionary<string, object>;
            object nCtxObj;
            if (gen != null && gen.TryGetValue("n_ctx", out nCtxObj) && nCtxObj != null)
                return Convert.ToInt32(nCtxObj, CultureInfo.InvariantCulture);
        }

        throw new DirectorTextException(TextBackendErrorKind.ContextMismatch, "无法从本地引擎 /props 读取有效上下文窗口大小。");
    }

    async Task<string> GetOwnedAsync(string path, int timeoutSeconds, CancellationToken token)
    {
        if (!backend.Running || !backend.OwnsListener)
            throw new DirectorTextException(TextBackendErrorKind.PortConflict, "本地推理服务未在自有端口运行。");

        string key = backend.ApiKey;
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            linked.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using (var req = new HttpRequestMessage(HttpMethod.Get, backend.BaseUrl + path))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using (var resp = await http.SendAsync(req, linked.Token).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        throw new DirectorTextException(ClassifyHttpError((int)resp.StatusCode, body),
                            "本地引擎请求 " + path + " 返回 HTTP " + ((int)resp.StatusCode).ToString(CultureInfo.InvariantCulture));
                    }
                    return body;
                }
            }
        }
    }

    async Task<string> PostJsonOwnedAsync(string path, string jsonBody, int timeoutSeconds, CancellationToken token)
    {
        if (!backend.Running || !backend.OwnsListener)
            throw new DirectorTextException(TextBackendErrorKind.PortConflict, "本地推理服务未在自有端口运行。");

        string key = backend.ApiKey;
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            linked.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using (var req = new HttpRequestMessage(HttpMethod.Post, backend.BaseUrl + path))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using (var resp = await http.SendAsync(req, linked.Token).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        string snippet = Truncate(SecretStore.Mask(body, key), 260);
                        throw new DirectorTextException(ClassifyHttpError((int)resp.StatusCode, snippet),
                            "本地引擎 " + path + " 返回 HTTP " + ((int)resp.StatusCode).ToString(CultureInfo.InvariantCulture) +
                            (string.IsNullOrEmpty(snippet) ? "" : "：" + snippet));
                    }
                    return body;
                }
            }
        }
    }

    static void ProcessStreamChunks(
        List<TextStreamChunk> chunks,
        StringBuilder textBuilder,
        Stopwatch sw,
        string secretKey,
        ref bool gotFirst,
        ref double firstTokenSec,
        ref bool sawDone,
        Action<string> onDelta,
        Action<string> onStage)
    {
        for (int i = 0; i < chunks.Count; i++)
        {
            TextStreamChunk chunk = chunks[i];
            if (!string.IsNullOrEmpty(chunk.ErrorMessage))
            {
                string masked = SecretStore.Mask(chunk.ErrorMessage, secretKey);
                string low = masked.ToLowerInvariant();
                TextBackendErrorKind kind = (low.IndexOf("context", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("memory", StringComparison.Ordinal) >= 0)
                    ? TextBackendErrorKind.OutOfMemory
                    : TextBackendErrorKind.ProtocolError;
                throw new DirectorTextException(kind, "本地引擎返回错误：" + masked);
            }

            if (!string.IsNullOrEmpty(chunk.Delta))
            {
                if (!gotFirst)
                {
                    gotFirst = true;
                    firstTokenSec = sw.Elapsed.TotalSeconds;
                    SafeInvoke(onStage, "生成中…");
                }
                textBuilder.Append(chunk.Delta);
                SafeInvoke(onDelta, chunk.Delta);
            }

            if (chunk.IsDone)
            {
                sawDone = true;
                break;
            }
        }
    }

    async Task StopBackendQuietlyAsync()
    {
        lock (stateGate)
        {
            readyVerified = false;
            effectiveContext = 0;
        }
        try
        {
            await Task.Run(delegate { backend.Stop(); }).ConfigureAwait(false);
        }
        catch (Exception) { }
    }

    RuntimeOptions BuildRuntimeFromSettings()
    {
        DirectorSettings s = getSettings != null ? getSettings() : null;
        if (s == null) return new RuntimeOptions();
        return new RuntimeOptions
        {
            Context = s.Context > 0 ? s.Context : 16384,
            KvMode = string.IsNullOrWhiteSpace(s.KvMode) ? "默认" : s.KvMode,
            RepairLora = s.RepairLora,
            Backend = string.IsNullOrWhiteSpace(s.Backend) ? "auto" : s.Backend,
            GpuLayers = s.GpuLayers,
            Threads = s.Threads
        };
    }

    static string NormalizeKvLabel(string kv)
    {
        if (string.Equals(kv, "Q8", StringComparison.OrdinalIgnoreCase)) return "Q8";
        if (string.Equals(kv, "CPU", StringComparison.OrdinalIgnoreCase)) return "CPU";
        return "默认";
    }

    static TextBackendErrorKind ClassifyHttpError(int statusCode, string body)
    {
        if (statusCode == 401 || statusCode == 403) return TextBackendErrorKind.AuthError;
        if (statusCode == 429) return TextBackendErrorKind.RateLimit;
        if (statusCode == 408 || statusCode == 504) return TextBackendErrorKind.Timeout;
        string low = (body ?? "").ToLowerInvariant();
        if (low.IndexOf("exceed", StringComparison.Ordinal) >= 0 ||
            low.IndexOf("context", StringComparison.Ordinal) >= 0 ||
            low.IndexOf("out of memory", StringComparison.Ordinal) >= 0)
            return TextBackendErrorKind.OutOfMemory;
        return TextBackendErrorKind.ProtocolError;
    }

    static string FormatLaunchError(TextBackendErrorKind kind, string backendName, int exitCode, string tail, Exception inner)
    {
        string b = string.IsNullOrWhiteSpace(backendName) ? "LOCAL" : backendName.ToUpperInvariant();
        string suffix = string.IsNullOrWhiteSpace(tail)
            ? (exitCode != 0 ? "（退出码 " + exitCode.ToString(CultureInfo.InvariantCulture) + "）" : "")
            : "：" + Truncate(tail.Trim(), 260);

        switch (kind)
        {
            case TextBackendErrorKind.MissingFile:
                return (inner != null && !string.IsNullOrWhiteSpace(inner.Message)) ? inner.Message : ("缺少模型或运行时文件" + suffix);
            case TextBackendErrorKind.CorruptFile:
                return (inner != null && !string.IsNullOrWhiteSpace(inner.Message)) ? inner.Message : ("模型文件校验或解析失败，文件可能损坏" + suffix);
            case TextBackendErrorKind.MissingDll:
                return b + " 运行时缺少必要 DLL（如 cudart/cublas）或显卡驱动不兼容，请检查运行时包或切换 Vulkan/CPU 后端" + suffix;
            case TextBackendErrorKind.UnsupportedArch:
                return b + " 运行时不支持当前模型架构或 CPU 指令集" + suffix;
            case TextBackendErrorKind.PortConflict:
                return "本地回环端口被其他进程占用，请重试" + suffix;
            case TextBackendErrorKind.OutOfMemory:
                return "显存或系统内存不足，无法加载模型（已尝试自动降低上下文/KV），请缩小上下文、减少显卡层数或切换后端" + suffix;
            case TextBackendErrorKind.ContextMismatch:
                return "模型启动后的上下文窗口与配置不一致" + suffix;
            case TextBackendErrorKind.Timeout:
                return (inner != null && !string.IsNullOrWhiteSpace(inner.Message)) ? inner.Message : "本地模型加载超时。";
            default:
                if (inner is DirectorTextException && !string.IsNullOrWhiteSpace(inner.Message))
                    return inner.Message;
                return "本地文本引擎（" + b + "）启动失败" + suffix;
        }
    }

    static string Truncate(string s, int maxLen)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string singleLine = s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return singleLine.Length <= maxLen ? singleLine : singleLine.Substring(0, maxLen) + "…";
    }

    static void SafeInvoke(Action<string> callback, string value)
    {
        if (callback == null) return;
        try { callback(value); }
        catch (Exception) { }
    }

    static void DisposeQuietly(IDisposable d)
    {
        if (d == null) return;
        try { d.Dispose(); }
        catch (Exception) { }
    }

    void ThrowIfDisposed()
    {
        lock (stateGate)
        {
            if (disposed) throw new ObjectDisposedException("LlamaClient");
        }
    }
}
