using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal sealed class TurnExecutionResult
{
    public bool Committed;                  // false if cancelled, incomplete EOF, or error
    public bool Incomplete;
    public bool StillCutAfterAutoContinue;
    public int AutoContinueRounds;
    public string AssistantText = "";
    public string DraftId = "";
    public string ErrorMessage = "";
    public RequestPlan PrimaryPlan;
    public List<RequestRecord> Records = new List<RequestRecord>();
}

internal sealed class CompareCandidate
{
    public string Key = "";                 // "中"|"英"|"混" or "中"|"英"
    public string Label = "";
    public string Text = "";
    public string RequestId = "";
    public string FinishReason = "";
    public bool Incomplete;
    public string ErrorMessage = "";
    public RequestRecord Record;
}

internal sealed class BranchRestoreResult
{
    public bool Restored;
    public bool RuntimeChanged;
    public bool PresetsChanged;
    public string Message = "";
}

internal sealed class CompareExecutionResult
{
    public string Dimension = "";           // "输出" or "系统"
    public string ExpandedUserText = "";
    public DirectorActionKind OriginAction = DirectorActionKind.Normal;
    public bool WasProposalTurn;
    public bool ReplaceLastTurn;
    public bool Cancelled;
    public bool? SourceEdit;
    public List<CompareCandidate> Candidates = new List<CompareCandidate>();
    public List<RequestRecord> AllRecords = new List<RequestRecord>();
}

internal sealed partial class DirectorSession
{
    static readonly int[] ValidContexts = { 4096, 8192, 16384, 32768, 65536 };

    public string SessionId { get; private set; }
    public int Revision { get; private set; }
    public DirectorState State { get; private set; }
    public Dictionary<string, BranchSnapshot> Branches { get; private set; }
    public List<RequestRecord> LastRequests { get; private set; }

    public string LatestDraftText
    {
        get
        {
            if (State == null || State.History == null || State.History.Count == 0) return "";
            HistoryTurn last = State.History[State.History.Count - 1];
            return last != null ? (last.AssistantText ?? "") : "";
        }
    }

    internal DirectorSession(DirectorState initial) : this()
    {
        State = initial.DeepClone();
    }

    public DirectorSession()
    {
        SessionId = Guid.NewGuid().ToString("N");
        Revision = 0;
        State = new DirectorState();
        Branches = new Dictionary<string, BranchSnapshot>(StringComparer.Ordinal);
        LastRequests = new List<RequestRecord>();
    }

    public void ApplyDefaultsFromSettings(DirectorSettings settings)
    {
        if (settings == null) return;
        DirectorSettings s = settings.Clone();

        State.Mode = Enum.IsDefined(typeof(DirectorMode), s.DefaultMode)
            ? (DirectorMode)s.DefaultMode
            : DirectorMode.TextToImage;
        State.Preset = (s.DefaultPreset == 0 || s.DefaultPreset == 4 || s.DefaultPreset == 9)
            ? s.DefaultPreset
            : 9;
        State.SystemLanguage = s.DefaultSystemLanguage == "英" ? "英" : "中";
        if (State.Preset == 4) State.SystemLanguage = "英";
        else if (State.Preset == 9) State.SystemLanguage = "中";

        State.OutputLanguage = s.DefaultOutputLanguage;
        State.Creativity = s.DefaultCreativity;
        State.Intensity = s.DefaultIntensity;
        State.IntensitySource = State.Intensity == 0 ? IntensitySourceKind.Auto : IntensitySourceKind.Manual;
        State.LengthLevel = s.DefaultLengthLevel;
        State.CustomLength = 0;
        State.Style = s.DefaultStyle;

        State.Runtime.Context = s.Context;
        State.Runtime.KvMode = s.KvMode;
        State.Runtime.RepairLora = s.RepairLora;
        State.Runtime.Backend = s.Backend;
        State.Runtime.GpuLayers = s.GpuLayers;
        State.Runtime.Threads = s.Threads;
        State.ChatLimit = Math.Max(32, Math.Min(32768, s.ChatLimit));

        Revision++;
    }

    public void SetMode(DirectorMode mode)
    {
        if (!Enum.IsDefined(typeof(DirectorMode), mode))
            throw new ArgumentOutOfRangeException("mode", "不支持的工作模式。");

        State.Mode = mode;
        ClearActiveConversation();
        Revision++;
    }

    public void NewSession()
    {
        ClearActiveConversation();
        Revision++;
    }

    void ClearActiveConversation()
    {
        State.History.Clear();
        DropFragment();
        State.LockedText = "";
        State.ConfirmedDraft = null;
        State.ConfirmedDraftId = "";
        State.SelectedProposal = "";
        State.SelectedProposalTurnId = "";
        ResetInherited();
        State.BranchName = "主线";
        LastRequests.Clear();
    }

    public void SetCreativity(int level)
    {
        if (level < 1 || level > 4)
            throw new ArgumentOutOfRangeException("level", "创意自由度必须在 1 到 4 之间。");
        State.Creativity = level; // NEVER touches Intensity
        Revision++;
    }

    public void SetIntensity(int tier, IntensitySourceKind source)
    {
        if (tier < 0 || tier > 4)
            throw new ArgumentOutOfRangeException("tier", "内容尺度必须在 0 到 4 之间。");
        State.Intensity = tier; // NEVER touches Creativity
        State.IntensitySource = (tier == 0) ? IntensitySourceKind.Auto : source;
        Revision++;
    }

    public void SetLengthLevel(int level)
    {
        if (level < 1 || level > 4)
            throw new ArgumentOutOfRangeException("level", "描述长度档位必须在 1 到 4 之间。");
        State.LengthLevel = level;
        State.CustomLength = 0;
        Revision++;
    }

    public void SetCustomLength(int count)
    {
        if (count != 0 && (count < 1 || count > 2000))
            throw new ArgumentOutOfRangeException("count", "自定义字数必须为 0 或 1 到 2000 之间。");
        State.CustomLength = count;
        Revision++;
    }

    public void SetStyle(string style)
    {
        State.Style = string.IsNullOrWhiteSpace(style) ? "自动" : style.Trim();
        Revision++;
    }

    public void SetOutputLanguage(string lang)
    {
        if (lang != "中" && lang != "英" && lang != "混" && lang != "自动")
            throw new ArgumentException("输出语言必须是 中、英、混 或 自动。", "lang");
        State.OutputLanguage = lang;
        Revision++;
    }

    // Quirk 6 exact sync matrix:
    // - SetPreset(9) -> Preset=9, SystemLanguage="中"
    // - SetPreset(4) -> Preset=4, SystemLanguage="英"
    // - SetPreset(0) -> Preset=0 (preserves SystemLanguage)
    // - SetSystemLanguage("中"|"英") -> sets SystemLanguage; if Preset!=0 sets Preset=9|4; if Preset==0 KEEPS Preset==0!
    public void SetSystemLanguage(string lang)
    {
        if (lang != "中" && lang != "英")
            throw new ArgumentException("系统语言必须是 中 或 英。", "lang");
        State.SystemLanguage = lang;
        if (State.Preset != 0)
        {
            State.Preset = (lang == "英") ? 4 : 9;
        }
        Revision++;
    }

    public void SetPreset(int preset)
    {
        if (preset != 0 && preset != 4 && preset != 9)
            throw new ArgumentOutOfRangeException("preset", "主预设编号必须是 0、4 或 9。");
        State.Preset = preset;
        if (preset == 9) State.SystemLanguage = "中";
        else if (preset == 4) State.SystemLanguage = "英";
        Revision++;
    }

    public void SetLockedText(string text)
    {
        State.LockedText = (text ?? "").Trim();
        Revision++;
    }

    public void SetAutoContinue(bool? value)
    {
        State.AutoContinue = value;
        Revision++;
    }

    public void SetChatLimit(int limit)
    {
        if (limit < 32 || limit > 32768)
            throw new ArgumentOutOfRangeException("limit", "聊天输出上限必须在 32 到 32768 之间。");
        State.ChatLimit = limit;
        Revision++;
    }

    public bool SetContext(int ctx)
    {
        if (!IsValidContext(ctx))
            throw new ArgumentOutOfRangeException("ctx", "上下文窗口必须是 4096、8192、16384、32768 或 65536。");
        bool reload = State.Runtime.Context != ctx;
        State.Runtime.Context = ctx;
        State.ChatLimit = Math.Min(32768, ctx / 2);
        Revision++;
        return reload;
    }

    public void SetSampling(SamplingParams p)
    {
        if (p == null) throw new ArgumentNullException("p");
        string err = p.Validate();
        if (!string.IsNullOrEmpty(err)) throw new ArgumentException(err, "p");
        State.Params = p.Clone();
        Revision++;
    }

    public bool SetRuntime(RuntimeOptions next)
    {
        if (next == null) throw new ArgumentNullException("next");
        if (!IsValidContext(next.Context))
            throw new ArgumentOutOfRangeException("next", "上下文窗口必须是 4096、8192、16384、32768 或 65536。");

        string kv = (next.KvMode ?? "默认").Trim();
        if (string.Equals(kv, "Q8", StringComparison.OrdinalIgnoreCase)) kv = "Q8";
        else if (string.Equals(kv, "CPU", StringComparison.OrdinalIgnoreCase)) kv = "CPU";
        else if (kv == "默认") kv = "默认";
        else throw new ArgumentException("KV 模式必须是 默认、Q8 或 CPU。", "next");

        string backend = (next.Backend ?? "auto").Trim().ToLowerInvariant();
        if (backend != "auto" && backend != "cuda" && backend != "vulkan" && backend != "cpu")
            throw new ArgumentException("后端必须是 auto、cuda、vulkan 或 cpu。", "next");

        if (next.GpuLayers < -1)
            throw new ArgumentOutOfRangeException("next", "显卡层数不能小于 -1。");
        if (next.Threads < 0)
            throw new ArgumentOutOfRangeException("next", "线程数不能小于 0。");

        var clean = new RuntimeOptions
        {
            Context = next.Context,
            KvMode = kv,
            RepairLora = next.RepairLora,
            Backend = backend,
            GpuLayers = next.GpuLayers,
            Threads = next.Threads
        };

        bool ctxChanged = State.Runtime.Context != clean.Context;
        bool reload = State.Runtime.RequiresReload(clean);
        State.Runtime = clean;
        if (ctxChanged)
            State.ChatLimit = Math.Min(32768, clean.Context / 2);

        Revision++;
        return reload;
    }

    public void CommitNormalTurn(
        string expandedUserText,
        string assistantText,
        string requestId,
        string finishReason,
        DirectorActionKind originAction,
        bool wasProposalTurn,
        bool isRetry)
    {
        HistoryTurn previous = null;
        if (isRetry && State.History.Count > 0)
        {
            HistoryTurn popped = State.History[State.History.Count - 1];
            previous = popped;
            State.History.RemoveAt(State.History.Count - 1);
            InvalidateTurnBindings(popped);
        }

        var turn = new HistoryTurn
        {
            DraftId = Guid.NewGuid().ToString("N"),
            UserText = expandedUserText ?? "",
            AssistantText = assistantText ?? "",
            SourceRequestId = requestId ?? "",
            FinishReason = finishReason ?? "",
            OriginAction = originAction,
            WasProposalTurn = wasProposalTurn
        };
        if(previous!=null) KeepVersions(turn,previous,null);
        State.History.Add(turn);
        Revision++;
    }

    public void CommitManualContinue(string appendedText, string requestId, string finishReason)
    {
        if (State.History.Count == 0)
            throw new InvalidOperationException("当前没有可续写的上一条稿件。");

        HistoryTurn last = State.History[State.History.Count - 1];
        string fresh = PolishText.FreshPart(last.AssistantText, appendedText);
        if(!String.IsNullOrEmpty(appendedText) && String.IsNullOrWhiteSpace(fresh))return;
        var prior=last.Clone();
        if (State.SelectedProposalTurnId == last.DraftId) ClearSelectedProposal();
        last.DraftId = Guid.NewGuid().ToString("N");
        KeepVersions(last,prior,State.ConfirmedDraftId);
        last.AssistantText = PromptComposer.JoinContinuation(last.AssistantText, fresh);
        if (!string.IsNullOrEmpty(requestId)) last.SourceRequestId = requestId;
        // A reply that only repeats earlier text does not finish an unfinished draft.
        if (finishReason != null && (fresh.Length > 0 || string.IsNullOrEmpty(appendedText))) last.FinishReason = finishReason;
        Revision++;
    }

    // Keeps text that already reached the screen so an interrupted draft can be copied and continued.
    public void CommitPartial(string userText, string received, bool continuing, int promptRev, int refRev, long seed)
    {
        if (string.IsNullOrWhiteSpace(received)) return;
        if (continuing && State.History.Count > 0)
        {
            CommitManualContinue(received, null, HistoryTurn.Interrupted);
            return;
        }
        CommitNormalTurn(userText, received.TrimStart(), "", HistoryTurn.Interrupted, DirectorActionKind.Normal, false, false);
        HistoryTurn turn = State.History[State.History.Count - 1];
        turn.PromptVersion = promptRev;
        turn.ReferenceVersion = refRev;
        turn.Seed = seed;
    }

    void ResetInherited()
    {
        if (State.IntensitySource == IntensitySourceKind.ProposalInherited)
        {
            State.Intensity = 0;
            State.IntensitySource = IntensitySourceKind.Auto;
        }
    }

    public ProposalParseResult ChooseProposal(string number)
    {
        string key = (number ?? "").Trim();
        if (key != "1" && key != "2" && key != "3")
        {
            return new ProposalParseResult
            {
                Success = false,
                Reason = "请选择编号 1、2 或 3。"
            };
        }

        if (State.History.Count == 0)
        {
            return new ProposalParseResult
            {
                Success = false,
                Reason = "请在得到三项提案后选择。"
            };
        }

        HistoryTurn last = State.History[State.History.Count - 1];
        if (!last.WasProposalTurn && State.Mode != DirectorMode.Proposal)
        {
            return new ProposalParseResult
            {
                Success = false,
                Reason = "请在得到三项提案后选择。"
            };
        }

        ProposalParseResult parsed = PromptComposer.ParseProposals(last.AssistantText);
        if (!parsed.Success) return parsed;

        string chosen = parsed.Items[key];
        if (State.ConfirmedDraftId == last.DraftId && State.ConfirmedDraft != chosen) Unconfirm();
        State.SelectedProposal = chosen;
        State.SelectedProposalTurnId = last.DraftId ?? "";

        ResetInherited();
        if (State.Intensity == 0)
        {
            int detected = PromptComposer.DetectSingleAutoTier(chosen);
            if (detected >= 1 && detected <= 4)
            {
                State.Intensity = detected;
                State.IntensitySource = IntensitySourceKind.ProposalInherited;
            }
        }

        Revision++;
        return parsed;
    }

    public void ChooseManualProposalText(string text)
    {
        string cleaned = (text ?? "").Trim();
        if (string.IsNullOrEmpty(cleaned))
            throw new ArgumentException("请输入你选定的方案描述。", "text");

        if (State.History.Count > 0 && State.ConfirmedDraftId == State.History.Last().DraftId && State.ConfirmedDraft != cleaned) Unconfirm();
        State.SelectedProposal = cleaned;
        State.SelectedProposalTurnId = State.History.Count > 0 ? (State.History[State.History.Count - 1].DraftId ?? "") : "";

        ResetInherited();
        if (State.Intensity == 0)
        {
            int detected = PromptComposer.DetectSingleAutoTier(cleaned);
            if (detected >= 1 && detected <= 4)
            {
                State.Intensity = detected;
                State.IntensitySource = IntensitySourceKind.ProposalInherited;
            }
        }

        Revision++;
    }

    public void ClearSelectedProposal()
    {
        ResetInherited();
        State.SelectedProposal = "";
        State.SelectedProposalTurnId = "";
        Revision++;
    }

    public void ConfirmLatest()
    {
        if (State.History.Count == 0)
            throw new InvalidOperationException("当前没有可确认的稿件。");
        HistoryTurn last = State.History[State.History.Count - 1];
        if (last.WasProposalTurn && (State.SelectedProposalTurnId != last.DraftId || String.IsNullOrWhiteSpace(State.SelectedProposal))) return;
        State.ConfirmedDraft = last.WasProposalTurn ? State.SelectedProposal : last.AssistantText;
        State.ConfirmedDraftId = last.DraftId ?? "";
        Revision++;
    }

    public void Unconfirm()
    {
        State.ConfirmedDraft = null;
        State.ConfirmedDraftId = "";
        Revision++;
    }

    public bool UndoLastTurn(out bool clearedConfirm, out bool clearedSelection)
    {
        clearedConfirm = false;
        clearedSelection = false;
        if (State.History.Count == 0) return false;

        HistoryTurn popped = State.History[State.History.Count - 1];
        State.History.RemoveAt(State.History.Count - 1);

        if (!string.IsNullOrEmpty(State.ConfirmedDraft)
            && (State.History.Count == 0
                || string.IsNullOrEmpty(State.ConfirmedDraftId)
                || string.Equals(State.ConfirmedDraftId, popped.DraftId, StringComparison.Ordinal)))
        {
            State.ConfirmedDraft = null;
            State.ConfirmedDraftId = "";
            clearedConfirm = true;
        }

        if (!string.IsNullOrEmpty(State.SelectedProposal)
            && (State.History.Count == 0
                || string.IsNullOrEmpty(State.SelectedProposalTurnId)
                || string.Equals(State.SelectedProposalTurnId, popped.DraftId, StringComparison.Ordinal)))
        {
            ResetInherited();
            State.SelectedProposal = "";
            State.SelectedProposalTurnId = "";
            clearedSelection = true;
        }

        Revision++;
        return true;
    }

    void InvalidateTurnBindings(HistoryTurn popped)
    {
        if (popped == null) return;
        if (!string.IsNullOrEmpty(State.ConfirmedDraft)
            && (string.IsNullOrEmpty(State.ConfirmedDraftId)
                || string.Equals(State.ConfirmedDraftId, popped.DraftId, StringComparison.Ordinal)))
        {
            State.ConfirmedDraft = null;
            State.ConfirmedDraftId = "";
        }
        if (!string.IsNullOrEmpty(State.SelectedProposal)
            && (string.IsNullOrEmpty(State.SelectedProposalTurnId)
                || string.Equals(State.SelectedProposalTurnId, popped.DraftId, StringComparison.Ordinal)))
        {
            ResetInherited();
            State.SelectedProposal = "";
            State.SelectedProposalTurnId = "";
        }
    }

    public void SaveBranch(string name, Dictionary<string, string> presetHashes)
    {
        string trimmed = (name ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("请输入分支名称。", "name");
        if (Branches.ContainsKey(trimmed))
            throw new InvalidOperationException("分支名称已存在，请换名保存。");

        State.BranchName = trimmed;
        Branches[trimmed] = DirectorSnapshot.Capture(trimmed, State, presetHashes);
        Revision++;
    }

    public BranchRestoreResult RestoreBranch(string name, Dictionary<string, string> currentPresetHashes)
    {
        string trimmed = (name ?? "").Trim();
        BranchSnapshot snap;
        if (string.IsNullOrEmpty(trimmed) || !Branches.TryGetValue(trimmed, out snap))
        {
            return new BranchRestoreResult
            {
                Restored = false,
                Message = "未找到分支快照：" + trimmed
            };
        }

        bool runtimeChanged;
        DropFragment();
        DirectorSnapshot.Restore(State, snap, out runtimeChanged);
        State.BranchName = snap.Name;
        LastRequests.Clear();

        bool presetsChanged = PresetHashesDiffer(snap.PresetHashes, currentPresetHashes);
        Revision++;

        var notes = new List<string>();
        notes.Add("已恢复分支：" + snap.Name);
        if (runtimeChanged) notes.Add("运行配置已变化，本地模型将在下次生成时重新加载");
        if (presetsChanged) notes.Add("当前磁盘预设文件与保存分支时不同");

        return new BranchRestoreResult
        {
            Restored = true,
            RuntimeChanged = runtimeChanged,
            PresetsChanged = presetsChanged,
            Message = string.Join("；", notes)
        };
    }

    static bool PresetHashesDiffer(Dictionary<string, string> saved, Dictionary<string, string> current)
    {
        if (saved == null || saved.Count == 0 || current == null || current.Count == 0)
            return false;
        if (saved.Count != current.Count) return true;
        foreach (KeyValuePair<string, string> kv in saved)
        {
            string cur;
            if (!current.TryGetValue(kv.Key, out cur)) return true;
            if (!string.Equals(kv.Value ?? "", cur ?? "", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void CommitCompareSelection(CompareExecutionResult result, int candidateIndex)
    {
        if (result == null) throw new ArgumentNullException("result");
        if (result.Candidates == null || candidateIndex < 0 || candidateIndex >= result.Candidates.Count)
            throw new ArgumentOutOfRangeException("candidateIndex", "无效的对比候选项索引。");

        CompareCandidate cand = result.Candidates[candidateIndex];
        if (cand == null || !string.IsNullOrEmpty(cand.ErrorMessage) || cand.Incomplete || string.IsNullOrEmpty(cand.Text))
            throw new InvalidOperationException("所选对比候选项未完整完成，无法采纳。");

        CommitNormalTurn(
            result.ExpandedUserText,
            cand.Text,
            cand.RequestId,
            cand.FinishReason,
            result.OriginAction,
            result.WasProposalTurn,
            result.ReplaceLastTurn);

        if (cand.Record != null && cand.Record.Plan != null)
        {
            var turn = State.History.Last();
            turn.PromptVersion = cand.Record.Plan.PromptRevision;
            turn.ReferenceVersion = cand.Record.Plan.ReferenceRevision;
            turn.SourceEdit = result.SourceEdit;
            if (cand.Record.Plan.Sampling != null && (cand.Record.Plan.Provider == DirectorProviderKind.Local || cand.Record.Plan.IncludeSeedOnRemote)) turn.Seed = cand.Record.Plan.Sampling.Seed;
        }
        if (result.Dimension == "输出")
        {
            SetOutputLanguage(cand.Key);
        }
        else if (result.Dimension == "系统")
        {
            SetSystemLanguage(cand.Key);
        }
    }

    public async Task<RequestPlan> PreviewTurnAsync(
        PresetSnapshot snap,
        DirectorActionKind action,
        string rawInput,
        bool isRetry,
        ITextInferenceClient client,
        bool allowModelLoad,
        bool includeSeedOnRemote,
        int promptRev,
        int refRev,
        Action<string> onStage,
        CancellationToken token)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (client == null) throw new ArgumentNullException("client");

        DirectorState frozen = State.DeepClone();
        List<HistoryTurn> past;
        DirectorActionKind resolvedAction;
        string expandedUserText;
        ResolveTurnInputs(snap, frozen, action, rawInput, isRetry, out past, out resolvedAction, out expandedUserText);

        if (allowModelLoad && client.IsLocal)
        {
            await client.EnsureReadyAsync(frozen.Runtime, onStage, token).ConfigureAwait(false);
        }

        string sourceDesc = "提交前预览";
        return await PromptComposer.BuildRequestPlanCoreAsync(
            snap,
            frozen,
            past,
            resolvedAction,
            expandedUserText,
            true,
            frozen.OutputLanguage,
            frozen.SystemLanguage,
            client,
            includeSeedOnRemote,
            promptRev,
            refRev,
            sourceDesc,
            token).ConfigureAwait(false);
    }

    public Task<TurnExecutionResult> ExecuteTurnAsync(
        PresetSnapshot snap, DirectorActionKind action, string rawInput, bool isRetry, ITextInferenceClient client,
        bool includeSeedOnRemote, int promptRev, int refRev, Action<string> onDelta, Action<string> onStage,
        CancellationToken token, long? seedOverride=null)
    {
        if(isRetry || Fragment!=null)
            return ExecuteStudioAsync(snap,action,rawInput,isRetry,client,includeSeedOnRemote,promptRev,refRev,
                Displayed!=null && Displayed.SourceEdit==true,onDelta,onStage,token,seedOverride);
        return ExecuteCoreAsync(snap,action,rawInput,false,client,includeSeedOnRemote,promptRev,refRev,onDelta,onStage,token,seedOverride);
    }

    // Worker session only. The director publishes a result after checking its finish reason.
    async Task<TurnExecutionResult> ExecuteCoreAsync(
        PresetSnapshot snap,
        DirectorActionKind action,
        string rawInput,
        bool isRetry,
        ITextInferenceClient client,
        bool includeSeedOnRemote,
        int promptRev,
        int refRev,
        Action<string> onDelta,
        Action<string> onStage,
        CancellationToken token,
        long? seedOverride = null)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (client == null) throw new ArgumentNullException("client");
        if (!snap.IsValid)
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "预设文件存在结构错误：" + string.Join("；", snap.Errors));

        DirectorState frozen = State.DeepClone();
        if (seedOverride.HasValue) frozen.Params.Seed = seedOverride.Value; // sampling only, messages stay identical
        List<HistoryTurn> past;
        DirectorActionKind resolvedAction;
        string expandedUserText;
        ResolveTurnInputs(snap, frozen, action, rawInput, isRetry, out past, out resolvedAction, out expandedUserText);
        string continuedFrom = resolvedAction == DirectorActionKind.ManualContinue ? (past[past.Count - 1].AssistantText ?? "") : "";

        var result = new TurnExecutionResult();
        LastRequests.Clear();

        try
        {
            await client.EnsureReadyAsync(frozen.Runtime, onStage, token).ConfigureAwait(false);

            string sourceDesc = DescribeActionSource(resolvedAction, isRetry);
            RequestPlan primaryPlan = await PromptComposer.BuildRequestPlanCoreAsync(
                snap,
                frozen,
                past,
                resolvedAction,
                expandedUserText,
                true,
                frozen.OutputLanguage,
                frozen.SystemLanguage,
                client,
                includeSeedOnRemote,
                promptRev,
                refRev,
                sourceDesc,
                token).ConfigureAwait(false);

            result.PrimaryPlan = primaryPlan;

            CompletionResult primaryComp = await client.StreamCompletionAsync(primaryPlan, onDelta, onStage, token).ConfigureAwait(false);
            RequestRecord primaryRec = BuildRequestRecord(primaryPlan, primaryComp);
            LastRequests.Add(primaryRec);
            result.Records.Add(primaryRec);

            if (token.IsCancellationRequested || primaryComp.ErrorKind == TextBackendErrorKind.Cancelled)
            {
                result.Committed = false;
                result.ErrorMessage = "已取消生成。";
                return result;
            }

            if (primaryComp.ErrorKind != TextBackendErrorKind.None)
            {
                result.Committed = false;
                result.Incomplete = primaryComp.IsIncomplete;
                result.AssistantText = PromptComposer.JoinContinuation(continuedFrom, PolishText.FreshPart(continuedFrom, primaryComp.Text));
                result.ErrorMessage = string.IsNullOrEmpty(primaryComp.ErrorMessage) ? "文本推理失败。" : primaryComp.ErrorMessage;
                return result;
            }

            if (primaryComp.IsIncomplete)
            {
                result.Committed = false;
                result.Incomplete = true;
                result.AssistantText = PromptComposer.JoinContinuation(continuedFrom, PolishText.FreshPart(continuedFrom, primaryComp.Text));
                result.ErrorMessage = string.IsNullOrEmpty(primaryComp.ErrorMessage)
                    ? "流式输出未正常结束（连接中断），结果未写入历史。"
                    : primaryComp.ErrorMessage;
                return result;
            }

            string accumulated = primaryComp.Text ?? "";
            if (string.IsNullOrWhiteSpace(accumulated))
            {
                result.Committed = false;
                result.ErrorMessage = "无正文，请增加输出上限或调整模型设置。";
                return result;
            }

            string lastFinish = primaryComp.FinishReason ?? "";
            string lastReqId = primaryPlan.RequestId;
            bool isCut = primaryComp.IsCut;
            int budget = primaryPlan.MaxTokens;

            for (int round = 1; round <= 2; round++)
            {
                if (!frozen.EffectiveAutoContinue || !isCut) break;
                if (token.IsCancellationRequested)
                {
                    result.Committed = false;
                    result.AssistantText = accumulated;
                    result.ErrorMessage = "已取消生成。";
                    return result;
                }

                var followMessages = new List<ChatMessage>();
                for (int i = 0; i < primaryPlan.Messages.Count; i++)
                    followMessages.Add(primaryPlan.Messages[i].Clone());
                followMessages.Add(new ChatMessage("assistant", accumulated));
                followMessages.Add(new ChatMessage("user", snap.Part(14, "自动")));

                int usedFollow = await client.CountTokensAsync(followMessages, token).ConfigureAwait(false);
                int left = primaryPlan.EffectiveContext - usedFollow - 64;
                if (left < 128) break;

                if (onStage != null) onStage("自动续写 #" + round.ToString(CultureInfo.InvariantCulture) + "…");

                var followRoute = new List<string>(primaryPlan.Route);
                followRoute.Add("14[自动]");

                var followPlan = new RequestPlan
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    Provider = primaryPlan.Provider,
                    ProviderModelName = primaryPlan.ProviderModelName,
                    Messages = followMessages,
                    Route = followRoute,
                    EffectiveContext = primaryPlan.EffectiveContext,
                    InputTokens = usedFollow,
                    TokensEstimated = !(client.IsLocal && client.IsReady),
                    MaxTokens = Math.Min(budget, left),
                    HistoryCompressed = primaryPlan.HistoryCompressed,
                    OmittedTurns = primaryPlan.OmittedTurns,
                    Sampling = primaryPlan.Sampling != null ? primaryPlan.Sampling.Clone() : frozen.Params.Clone(),
                    IncludeSeedOnRemote = includeSeedOnRemote,
                    SettingsSnapshot = new Dictionary<string, object>(primaryPlan.SettingsSnapshot),
                    PresetHashes = new Dictionary<string, string>(primaryPlan.PresetHashes, StringComparer.OrdinalIgnoreCase),
                    OutputLanguage = primaryPlan.OutputLanguage,
                    SystemLanguage = primaryPlan.SystemLanguage,
                    PromptRevision = promptRev,
                    ReferenceRevision = refRev,
                    IsContinuation = true,
                    SourceDescription = "自动续写 #" + round.ToString(CultureInfo.InvariantCulture)
                };

                CompletionResult contComp = await client.StreamCompletionAsync(followPlan, onDelta, onStage, token).ConfigureAwait(false);
                RequestRecord contRec = BuildRequestRecord(followPlan, contComp);
                LastRequests.Add(contRec);
                result.Records.Add(contRec);

                if (token.IsCancellationRequested || contComp.ErrorKind == TextBackendErrorKind.Cancelled)
                {
                    result.Committed = false;
                    result.AssistantText = accumulated;
                    result.ErrorMessage = "已取消自动续写，未覆盖历史记录。";
                    return result;
                }

                if (contComp.ErrorKind != TextBackendErrorKind.None || contComp.IsIncomplete)
                {
                    result.Committed = false;
                    result.Incomplete = true;
                    result.AssistantText = PromptComposer.JoinContinuation(accumulated, PolishText.FreshPart(accumulated, contComp.Text));
                    result.ErrorMessage = string.IsNullOrEmpty(contComp.ErrorMessage)
                        ? "自动续写中途中断，结果未写入历史。"
                        : contComp.ErrorMessage;
                    return result;
                }

                string chunk = contComp.Text ?? "";
                if (string.IsNullOrWhiteSpace(chunk) || IsDuplicateContinuation(accumulated, chunk))
                {
                    isCut = true;
                    break;
                }

                accumulated = PromptComposer.JoinContinuation(accumulated, PolishText.FreshPart(accumulated, chunk));
                lastFinish = contComp.FinishReason ?? "";
                lastReqId = followPlan.RequestId;
                isCut = contComp.IsCut;
                result.AutoContinueRounds = round;
            }

            if (token.IsCancellationRequested)
            {
                result.Committed = false;
                result.ErrorMessage = "已取消生成。";
                return result;
            }

            result.StillCutAfterAutoContinue = isCut;

            if (resolvedAction == DirectorActionKind.ManualContinue)
            {
                // Quirk 4 fix: preserve leading boundary whitespace on continuation!
                CommitManualContinue(accumulated, lastReqId, lastFinish);
                HistoryTurn updated = State.History[State.History.Count - 1];
                result.AssistantText = updated.AssistantText;
                result.DraftId = updated.DraftId;
                result.Committed = true;
            }
            else
            {
                string finalText = accumulated.Trim();
                bool wasProposal = PromptComposer.IsProposalTurn(frozen, resolvedAction, past.Count);
                CommitNormalTurn(expandedUserText, finalText, lastReqId, lastFinish, resolvedAction, wasProposal, isRetry);
                HistoryTurn added = State.History[State.History.Count - 1];
                added.PromptVersion = promptRev;
                added.ReferenceVersion = refRev;
                added.Seed = client.IsLocal || includeSeedOnRemote ? frozen.Params.Seed : -1;
                result.AssistantText = added.AssistantText;
                result.DraftId = added.DraftId;
                result.Committed = true;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            result.Committed = false;
            result.ErrorMessage = "已取消生成。";
            return result;
        }
        catch (DirectorTextException ex)
        {
            result.Committed = false;
            result.ErrorMessage = ex.Message;
            return result;
        }
    }

    static void KeepInterruptedComparison(CompareExecutionResult result,CompareCandidate candidate,DraftStream received)
    {
        candidate.Text=received.CleanText();
        if(String.IsNullOrWhiteSpace(candidate.Text))return;
        candidate.Incomplete=true;
        candidate.ErrorMessage="已停止";
        result.Candidates.Add(candidate);
    }

    public async Task<CompareExecutionResult> ExecuteCompareAsync(
        PresetSnapshot snap,
        string dimension,
        string rawInput,
        ITextInferenceClient client,
        bool includeSeedOnRemote,
        int promptRev,
        int refRev,
        Action<int, string, string> onCandidateDelta,
        Action<string> onStage,
        CancellationToken token)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (client == null) throw new ArgumentNullException("client");
        if (!snap.IsValid)
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "预设文件存在结构错误：" + string.Join("；", snap.Errors));
        if (State.Mode == DirectorMode.FreeChat || State.Preset == 0)
            throw new InvalidOperationException("请选择创作模式并启用非零预设后再进行对比。");
        if (dimension != "输出" && dimension != "系统")
            throw new ArgumentException("对比维度必须是“输出”或“系统”。", "dimension");

        bool replaceLast = string.IsNullOrWhiteSpace(rawInput);
        if (replaceLast && State.History.Count == 0)
            throw new InvalidOperationException("请输入新需求，或先生成一轮稿件后再执行对比。");

        DirectorState frozen = State.DeepClone();
        LastRequests.Clear();

        List<HistoryTurn> past;
        DirectorActionKind originAction;
        string expandedUserText;

        if (replaceLast)
        {
            HistoryTurn prev = frozen.History[frozen.History.Count - 1];
            past = frozen.History.Take(frozen.History.Count - 1).ToList();
            originAction = prev.OriginAction;
            expandedUserText = prev.UserText ?? "";
        }
        else
        {
            past = frozen.History.ToList();
            originAction = DirectorActionKind.Normal;
            expandedUserText = rawInput.Trim();
        }

        bool wasProposal = PromptComposer.IsProposalTurn(frozen, originAction, past.Count);
        string[] picks = dimension == "输出" ? new[] { "中", "英", "混" } : new[] { "中", "英" };

        var result = new CompareExecutionResult
        {
            Dimension = dimension,
            ExpandedUserText = expandedUserText,
            OriginAction = originAction,
            WasProposalTurn = wasProposal,
            ReplaceLastTurn = replaceLast
        };

        try
        {
            await client.EnsureReadyAsync(frozen.Runtime, onStage, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            return result;
        }

        for (int i = 0; i < picks.Length; i++)
        {
            if (token.IsCancellationRequested)
            {
                result.Cancelled = true;
                break;
            }

            int candIndex = i;
            string key = picks[i];
            string candOut = dimension == "输出" ? key : frozen.OutputLanguage;
            string candSys = dimension == "系统" ? key : frozen.SystemLanguage;
            string label = (dimension == "输出" ? "输出 " : "系统 ") + key;
            string sourceDesc = "对比(" + dimension + ":" + key + ")";

            var streamed=new DraftStream();
            var cand = new CompareCandidate
            {
                Key = key,
                Label = label
            };

            if (onStage != null)
                onStage(string.Format(CultureInfo.InvariantCulture, "对比生成中 ({0}/{1}) · {2}…", i + 1, picks.Length, label));

            try
            {
                RequestPlan plan = await PromptComposer.BuildRequestPlanCoreAsync(
                    snap,
                    frozen,
                    past,
                    originAction,
                    expandedUserText,
                    true,
                    candOut,
                    candSys,
                    client,
                    includeSeedOnRemote,
                    promptRev,
                    refRev,
                    sourceDesc,
                    token).ConfigureAwait(false);

                Action<string> forwardDelta = delegate(string delta)
                {
                    streamed.Append(delta);
                    if (onCandidateDelta != null) onCandidateDelta(candIndex, key, delta);
                };

                CompletionResult comp = await client.StreamCompletionAsync(plan, forwardDelta, onStage, token).ConfigureAwait(false);
                RequestRecord rec = BuildRequestRecord(plan, comp);
                LastRequests.Add(rec);
                result.AllRecords.Add(rec);
                cand.Record = rec;
                cand.RequestId = plan.RequestId;
                cand.FinishReason = comp.FinishReason ?? "";

                if (token.IsCancellationRequested || comp.ErrorKind == TextBackendErrorKind.Cancelled)
                {
                    KeepInterruptedComparison(result,cand,streamed);
                    result.Cancelled = true;
                    break;
                }

                if (comp.ErrorKind != TextBackendErrorKind.None || comp.IsIncomplete)
                {
                    cand.Incomplete = true;
                    cand.Text = comp.Text ?? "";
                    cand.ErrorMessage = string.IsNullOrEmpty(comp.ErrorMessage) ? "候选项未完整生成。" : comp.ErrorMessage;
                    result.Candidates.Add(cand);
                    continue;
                }

                string acc = comp.Text ?? "";
                bool isCut = comp.IsCut;
                int budget = plan.MaxTokens;

                for (int round = 1; round <= 2; round++)
                {
                    if (!frozen.EffectiveAutoContinue || !isCut || token.IsCancellationRequested) break;

                    var followMsgs = new List<ChatMessage>();
                    for (int m = 0; m < plan.Messages.Count; m++)
                        followMsgs.Add(plan.Messages[m].Clone());
                    followMsgs.Add(new ChatMessage("assistant", acc));
                    followMsgs.Add(new ChatMessage("user", snap.Part(14, "自动")));

                    int usedFollow = await client.CountTokensAsync(followMsgs, token).ConfigureAwait(false);
                    int left = plan.EffectiveContext - usedFollow - 64;
                    if (left < 128) break;

                    var followRoute = new List<string>(plan.Route);
                    followRoute.Add("14[自动]");

                    var followPlan = new RequestPlan
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        Provider = plan.Provider,
                        ProviderModelName = plan.ProviderModelName,
                        Messages = followMsgs,
                        Route = followRoute,
                        EffectiveContext = plan.EffectiveContext,
                        InputTokens = usedFollow,
                        TokensEstimated = !(client.IsLocal && client.IsReady),
                        MaxTokens = Math.Min(budget, left),
                        HistoryCompressed = plan.HistoryCompressed,
                        OmittedTurns = plan.OmittedTurns,
                        Sampling = plan.Sampling != null ? plan.Sampling.Clone() : frozen.Params.Clone(),
                        IncludeSeedOnRemote = includeSeedOnRemote,
                        SettingsSnapshot = new Dictionary<string, object>(plan.SettingsSnapshot),
                        PresetHashes = new Dictionary<string, string>(plan.PresetHashes, StringComparer.OrdinalIgnoreCase),
                        OutputLanguage = plan.OutputLanguage,
                        SystemLanguage = plan.SystemLanguage,
                        PromptRevision = promptRev,
                        ReferenceRevision = refRev,
                        IsContinuation = true,
                        SourceDescription = sourceDesc + " 自动续写 #" + round.ToString(CultureInfo.InvariantCulture)
                    };

                    streamed.Next();
                    CompletionResult contComp = await client.StreamCompletionAsync(followPlan, forwardDelta, onStage, token).ConfigureAwait(false);
                    RequestRecord contRec = BuildRequestRecord(followPlan, contComp);
                    LastRequests.Add(contRec);
                    result.AllRecords.Add(contRec);

                    if (token.IsCancellationRequested || contComp.ErrorKind == TextBackendErrorKind.Cancelled)
                    {
                        KeepInterruptedComparison(result,cand,streamed);
                    result.Cancelled = true;
                        break;
                    }

                    if (contComp.ErrorKind != TextBackendErrorKind.None || contComp.IsIncomplete)
                    {
                        cand.Incomplete = true;
                        cand.ErrorMessage = string.IsNullOrEmpty(contComp.ErrorMessage) ? "对比自动续写中断。" : contComp.ErrorMessage;
                        acc = PromptComposer.JoinContinuation(acc, PolishText.FreshPart(acc, contComp.Text));
                        break;
                    }

                    string chunk = contComp.Text ?? "";
                    if (string.IsNullOrWhiteSpace(chunk) || IsDuplicateContinuation(acc, chunk))
                    {
                        isCut = true;
                        break;
                    }

                    acc = PromptComposer.JoinContinuation(acc, PolishText.FreshPart(acc, chunk));
                    cand.FinishReason = contComp.FinishReason ?? "";
                    cand.RequestId = followPlan.RequestId;
                    isCut = contComp.IsCut;
                }

                if (result.Cancelled) break;

                if (isCut && !cand.Incomplete) { cand.Incomplete = true; cand.ErrorMessage = "达到输出上限，未生成完整版本。"; }
                if (!cand.Incomplete && HistoryTurn.FinishBlocked(cand.FinishReason)) { cand.Incomplete = true; cand.ErrorMessage = "服务端过滤或中断了内容，未生成完整版本。"; }
                cand.Text = acc.Trim();
                if (string.IsNullOrWhiteSpace(cand.Text) && string.IsNullOrEmpty(cand.ErrorMessage))
                {
                    cand.Incomplete = true;
                    cand.ErrorMessage = "模型未返回有效正文。";
                }
                result.Candidates.Add(cand);
            }
            catch (OperationCanceledException)
            {
                KeepInterruptedComparison(result,cand,streamed);
                    result.Cancelled = true;
                break;
            }
            catch (DirectorTextException ex)
            {
                cand.Incomplete = true;
                cand.ErrorMessage = ex.Message;
                cand.Text=streamed.CleanText();
                result.Candidates.Add(cand);
            }
        }

        return result;
    }

    public async Task<TokenBreakdown> ComputeTokenBreakdownAsync(
        RequestRecord record,
        ITextInferenceClient client,
        bool allowModelLoad,
        Action<string> onStage,
        CancellationToken token)
    {
        if (record == null || record.Plan == null)
            throw new ArgumentNullException("record");
        if (client == null)
            throw new ArgumentNullException("client");

        if (allowModelLoad && client.IsLocal && !client.IsReady)
        {
            await client.EnsureReadyAsync(State.Runtime, onStage, token).ConfigureAwait(false);
        }

        IList<ChatMessage> msgs = record.Plan.Messages ?? new List<ChatMessage>();
        int first = (msgs.Count > 0 && msgs[0] != null && string.Equals(msgs[0].Role, "system", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
        int histEnd = Math.Max(first, msgs.Count - 1);
        int totalEnd = msgs.Count;

        int sysCum = first > 0 ? await client.CountTokensAsync(TakeMessages(msgs, first), token).ConfigureAwait(false) : 0;
        int histCum = histEnd > first ? await client.CountTokensAsync(TakeMessages(msgs, histEnd), token).ConfigureAwait(false) : sysCum;
        int totalCum = totalEnd > histEnd ? await client.CountTokensAsync(TakeMessages(msgs, totalEnd), token).ConfigureAwait(false) : histCum;

        // Quirk 8 fix: always read EffectiveContext captured on record, never mutable live State.Runtime.Context!
        int capturedCtx = record.EffectiveContext > 0 ? record.EffectiveContext : record.Plan.EffectiveContext;

        return new TokenBreakdown
        {
            SystemTokens = sysCum,
            HistoryTokens = Math.Max(0, histCum - sysCum),
            CurrentTurnTokens = Math.Max(0, totalCum - histCum),
            TotalInputTokens = totalCum,
            EffectiveContext = capturedCtx,
            RequestedMaxTokens = record.Plan.MaxTokens,
            Estimated = !(client.IsLocal && client.IsReady)
        };
    }

    static void ResolveTurnInputs(
        PresetSnapshot snap,
        DirectorState state,
        DirectorActionKind action,
        string rawInput,
        bool isRetry,
        out List<HistoryTurn> past,
        out DirectorActionKind resolvedAction,
        out string expandedUserText)
    {
        if (action == DirectorActionKind.ManualContinue)
        {
            if (state.History.Count == 0)
                throw new InvalidOperationException("当前没有可续写的上一条稿件。");
            past = state.History.ToList();
            resolvedAction = DirectorActionKind.ManualContinue;
            expandedUserText = PromptComposer.ExpandActionText(snap, DirectorActionKind.ManualContinue, rawInput);
            return;
        }

        if (action == DirectorActionKind.FinalDraft && state.History.Count == 0)
            throw new InvalidOperationException("当前没有可整理的对话记录。");

        if (isRetry)
        {
            if (state.History.Count == 0)
                throw new InvalidOperationException("当前没有可重试的上一条稿件。");
            HistoryTurn prev = state.History[state.History.Count - 1];
            past = state.History.Take(state.History.Count - 1).ToList();
            if (string.IsNullOrEmpty(rawInput))
            {
                resolvedAction = prev.OriginAction;
                expandedUserText = prev.UserText ?? "";
            }
            else
            {
                resolvedAction = action;
                expandedUserText = PromptComposer.ExpandActionText(snap, action, rawInput);
            }
            return;
        }

        past = state.History.ToList();
        resolvedAction = action;
        expandedUserText = PromptComposer.ExpandActionText(snap, action, rawInput);
    }

    static string DescribeActionSource(DirectorActionKind action, bool isRetry)
    {
        if (action == DirectorActionKind.ManualContinue) return "手动续写";
        if (isRetry) return "重新生成";
        if (action == DirectorActionKind.Proposal) return "创意提案";
        if (action == DirectorActionKind.FinalDraft) return "交付最终稿";
        return "正常发送";
    }

    static RequestRecord BuildRequestRecord(RequestPlan plan, CompletionResult comp)
    {
        return new RequestRecord
        {
            Plan = plan,
            Body = plan != null ? plan.BuildRequestBody() : new Dictionary<string, object>(),
            EffectiveContext = plan != null ? plan.EffectiveContext : 0,
            FinishReason = comp != null ? (comp.FinishReason ?? "") : "",
            PromptTokens = comp != null && comp.PromptTokens > 0 ? comp.PromptTokens : (plan != null ? plan.InputTokens : 0),
            CompletionTokens = comp != null ? comp.CompletionTokens : 0,
            FirstTokenSeconds = comp != null ? comp.FirstTokenSeconds : 0.0,
            TotalSeconds = comp != null ? comp.TotalSeconds : 0.0,
            TokensPerSecond = comp != null ? comp.TokensPerSecond : 0.0,
            PeakVramGiB = comp != null ? comp.PeakVramGiB : 0.0,
            PeakProcessGiB = comp != null ? comp.PeakProcessGiB : 0.0,
            Incomplete = comp != null && comp.IsIncomplete,
            ErrorSummary = comp != null ? (comp.ErrorMessage ?? "") : ""
        };
    }

    static bool IsDuplicateContinuation(string accumulated, string chunk)
    {
        string trimmedChunk = (chunk ?? "").Trim();
        if (trimmedChunk.Length == 0 || PolishText.FreshPart(accumulated, chunk).Trim().Length == 0) return true;

        string trimmedAcc = (accumulated ?? "").Trim();
        if (string.Equals(trimmedAcc, trimmedChunk, StringComparison.Ordinal)) return true;
        if (trimmedChunk.Length >= 8 && trimmedAcc.EndsWith(trimmedChunk, StringComparison.Ordinal)) return true;
        return false;
    }

    static List<ChatMessage> TakeMessages(IList<ChatMessage> msgs, int count)
    {
        var list = new List<ChatMessage>(count);
        for (int i = 0; i < count && i < msgs.Count; i++)
        {
            list.Add(msgs[i]);
        }
        return list;
    }

    static bool IsValidContext(int ctx)
    {
        for (int i = 0; i < ValidContexts.Length; i++)
        {
            if (ValidContexts[i] == ctx) return true;
        }
        return false;
    }
}
