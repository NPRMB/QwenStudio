using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

internal enum DirectorMode
{
    FreeChat = 1,       // 1 / A 自由聊天
    TextToImage = 2,    // 2 / B 文生图 (default)
    ImageToImage = 3,   // 3 / C 图生图
    Proposal = 4,       // 4 创意提案
    Studio = 5          // 5 多轮工作室
}

internal enum DirectorActionKind
{
    Normal = 0,
    Proposal = 1,
    FinalDraft = 2,
    ManualContinue = 3
}

internal enum DirectorProviderKind
{
    Local = 0,          // default — never auto-fallback to Remote
    RemoteOpenAi = 1
}

internal enum IntensitySourceKind
{
    Auto = 0,
    Manual = 1,
    ProposalInherited = 2
}

internal enum AssetOriginKind
{
    None = 0,
    External = 1,       // e.g. J:\Qwen-LLM-Lab (read-only reuse, never deleted/copied)
    AppOwned = 2        // <Home>\TextEngine\ (managed by Studio)
}

internal enum TextEngineState
{
    Unconfigured = 0,
    Stopped = 1,        // configured & idle (unloaded)
    Loading = 2,
    Ready = 3,          // warm & idle
    Generating = 4,
    Cancelling = 5,
    Stopping = 6,
    Error = 7
}

internal enum GpuOwnerState
{
    Idle = 0,
    TextLoading = 1,
    TextWarm = 2,
    TextGenerating = 3,
    HandingOffToImage = 4,
    ImageActive = 5,
    HandingOffToText = 6
}

internal enum TextBackendErrorKind
{
    None = 0,
    Cancelled = 1,
    MissingFile = 2,
    CorruptFile = 3,
    MissingDll = 4,
    UnsupportedArch = 5,
    PortConflict = 6,
    OutOfMemory = 7,
    ContextMismatch = 8,
    AuthError = 9,
    RateLimit = 10,
    NetworkError = 11,
    Timeout = 12,
    ProtocolError = 13,
    Unknown = 14
}

internal sealed class SamplingParams
{
    public double Temperature = 0.85;       // [0, 2]
    public double TopP = 0.95;              // (0, 1]
    public int TopK = 40;                   // [0, 1000] (local only)
    public double MinP = 0.0;               // [0, 1] (local only)
    public double RepeatPenalty = 1.05;     // (0, 3] (local only)
    public long Seed = 314;                 // [0, 4294967294]

    public SamplingParams Clone()
    {
        return new SamplingParams
        {
            Temperature = Temperature,
            TopP = TopP,
            TopK = TopK,
            MinP = MinP,
            RepeatPenalty = RepeatPenalty,
            Seed = Seed
        };
    }

    public string Validate()
    {
        if (double.IsNaN(Temperature) || double.IsInfinity(Temperature) || Temperature < 0.0 || Temperature > 2.0)
            return "温度（Temperature）必须在 0 到 2 之间。";
        if (double.IsNaN(TopP) || double.IsInfinity(TopP) || TopP <= 0.0 || TopP > 1.0)
            return "Top-P 必须在 (0, 1] 之间。";
        if (TopK < 0 || TopK > 1000)
            return "Top-K 必须在 0 到 1000 之间。";
        if (double.IsNaN(MinP) || double.IsInfinity(MinP) || MinP < 0.0 || MinP > 1.0)
            return "Min-P 必须在 0 到 1 之间。";
        if (double.IsNaN(RepeatPenalty) || double.IsInfinity(RepeatPenalty) || RepeatPenalty <= 0.0 || RepeatPenalty > 3.0)
            return "重复惩罚（RepeatPenalty）必须在 (0, 3] 之间。";
        if (Seed < 0L || Seed > 4294967294L)
            return "随机种子（Seed）必须在 0 到 4294967294 之间。";
        return "";
    }

    public bool ValueEquals(SamplingParams other)
    {
        if (other == null) return false;
        return Temperature.Equals(other.Temperature)
            && TopP.Equals(other.TopP)
            && TopK == other.TopK
            && MinP.Equals(other.MinP)
            && RepeatPenalty.Equals(other.RepeatPenalty)
            && Seed == other.Seed;
    }
}

internal sealed class RuntimeOptions
{
    public int Context = 16384;             // 4096, 8192, 16384, 32768, 65536
    public string KvMode = "默认";          // "默认", "Q8", "CPU"
    public bool RepairLora = true;
    public string Backend = "auto";         // "auto", "cuda", "vulkan", "cpu"
    public int GpuLayers = -1;              // -1 = auto (--fit on --fit-target 1350), >=0 = manual (-ngl N --fit off)
    public int Threads = 0;                 // 0 = auto: clamp(ProcessorCount/2, 2, 8)

    public RuntimeOptions Clone()
    {
        return new RuntimeOptions
        {
            Context = Context,
            KvMode = KvMode ?? "默认",
            RepairLora = RepairLora,
            Backend = Backend ?? "auto",
            GpuLayers = GpuLayers,
            Threads = Threads
        };
    }

    static string NormalizeKv(string kv)
    {
        string v = (kv ?? "默认").Trim();
        if (string.Equals(v, "Q8", StringComparison.OrdinalIgnoreCase)) return "Q8";
        if (string.Equals(v, "CPU", StringComparison.OrdinalIgnoreCase)) return "CPU";
        return "默认";
    }

    static string NormalizeBackend(string b)
    {
        string v = (b ?? "auto").Trim().ToLowerInvariant();
        if (v == "cuda" || v == "vulkan" || v == "cpu") return v;
        return "auto";
    }

    public bool RequiresReload(RuntimeOptions other)
    {
        if (other == null) return true;
        return Context != other.Context
            || !string.Equals(NormalizeKv(KvMode), NormalizeKv(other.KvMode), StringComparison.Ordinal)
            || RepairLora != other.RepairLora
            || !string.Equals(NormalizeBackend(Backend), NormalizeBackend(other.Backend), StringComparison.Ordinal)
            || GpuLayers != other.GpuLayers
            || Threads != other.Threads;
    }
}

internal sealed class HistoryTurn
{
    public string DraftId = "";
    public string UserText = "";            // raw or action-expanded user request (never framed tail)
    public string AssistantText = "";       // clean response (never reasoning_content)
    public string SourceRequestId = "";
    public string FinishReason = "";
    public DirectorActionKind OriginAction = DirectorActionKind.Normal;
    public bool WasProposalTurn;
    public int PromptVersion = -1, ReferenceVersion = -1;
    public bool? SourceEdit;
    public bool CanApply(DirectorMode mode)
    {
        return !WasProposalTurn && mode != DirectorMode.FreeChat
            && (mode != DirectorMode.Studio || OriginAction == DirectorActionKind.FinalDraft)
            && !String.IsNullOrWhiteSpace(AssistantText)
            && !FinishBlocked(FinishReason)
            && !PromptComposer.ParseProposals(AssistantText).Success;
    }

    public const string Interrupted = "interrupted";
    public long Seed = -1;                  // sampling seed used for this draft, -1 = unknown

    static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    internal static bool FinishCut(string reason)
    {
        return Same(reason, "length") || Same(reason, "max_tokens");
    }

    internal static bool FinishFiltered(string reason)
    {
        return Same(reason, "content_filter") || Same(reason, "sensitive") || Same(reason, "safety");
    }

    // Anything that did not end as a finished draft stays readable and copyable, never applicable.
    internal static bool FinishBlocked(string reason)
    {
        return FinishCut(reason) || FinishFiltered(reason) || Same(reason, Interrupted)
            || Same(reason, "error") || Same(reason, "network_error") || Same(reason, "insufficient_system_resource");
    }

    // Alternatives belong to the UI only. Never add them as conversation messages.
    public List<HistoryTurn> Alternatives = new List<HistoryTurn>();
    public int Version = 1;
    public HistoryTurn Clone()
    {
        var copy = SingleVersion();
        foreach (var v in Alternatives) copy.Alternatives.Add(v.SingleVersion());
        return copy;
    }

    public HistoryTurn SingleVersion()
    {
        return new HistoryTurn
        {
            Version = Version,
            DraftId = DraftId ?? "",
            UserText = UserText ?? "",
            AssistantText = AssistantText ?? "",
            SourceRequestId = SourceRequestId ?? "",
            FinishReason = FinishReason ?? "",
            OriginAction = OriginAction,
            PromptVersion = PromptVersion, ReferenceVersion = ReferenceVersion, SourceEdit = SourceEdit,
            WasProposalTurn = WasProposalTurn,
            Seed = Seed
        };
    }
}

internal sealed class ChatMessage
{
    public string Role = "";                // "system", "user", "assistant"
    public string Content = "";

    public ChatMessage()
    {
    }

    public ChatMessage(string role, string content)
    {
        Role = role ?? "";
        Content = content ?? "";
    }

    public ChatMessage Clone()
    {
        return new ChatMessage(Role, Content);
    }
}

internal sealed class DirectorState
{
    public DirectorMode Mode = DirectorMode.TextToImage;
    public int Preset = 9;                  // 0, 4, 9
    public string SystemLanguage = "中";    // "中", "英"
    public string OutputLanguage = "混";    // "中", "英", "混", "自动"
    public string Style = "自动";           // "自动","写实","电影","动漫","艺术","商业","自由" or custom
    public int Creativity = 3;              // 1..4 (忠实, 丰富, 大胆, 自由)
    public int LengthLevel = 3;             // 1..4 (精简, 标准, 深度, 极致)
    public int CustomLength = 0;            // 0 = use LengthLevel, else 1..2000
    public int Intensity = 0;               // 0..4 (自动, 温和, 中等, 强烈, 极端)
    public IntensitySourceKind IntensitySource = IntensitySourceKind.Auto;
    public int ChatLimit = 8192;            // 32..32768
    public bool? AutoContinue = null;       // null => Mode == FreeChat
    public string LockedText = "";
    public string SelectedProposal = "";
    public string SelectedProposalTurnId = "";
    public string ConfirmedDraft = null;    // null when unconfirmed
    public string ConfirmedDraftId = "";
    public string BranchName = "主线";
    public List<HistoryTurn> History = new List<HistoryTurn>();
    public SamplingParams Params = new SamplingParams();
    public RuntimeOptions Runtime = new RuntimeOptions();

    public bool EffectiveAutoContinue
    {
        get { return AutoContinue.HasValue ? AutoContinue.Value : (Mode == DirectorMode.FreeChat); }
    }

    public DirectorState DeepClone()
    {
        var copy = new DirectorState
        {
            Mode = Mode,
            Preset = Preset,
            SystemLanguage = SystemLanguage ?? "中",
            OutputLanguage = OutputLanguage ?? "混",
            Style = Style ?? "自动",
            Creativity = Creativity,
            LengthLevel = LengthLevel,
            CustomLength = CustomLength,
            Intensity = Intensity,
            IntensitySource = IntensitySource,
            ChatLimit = ChatLimit,
            AutoContinue = AutoContinue,
            LockedText = LockedText ?? "",
            SelectedProposal = SelectedProposal ?? "",
            SelectedProposalTurnId = SelectedProposalTurnId ?? "",
            ConfirmedDraft = ConfirmedDraft,
            ConfirmedDraftId = ConfirmedDraftId ?? "",
            BranchName = BranchName ?? "主线",
            History = new List<HistoryTurn>(),
            Params = Params != null ? Params.Clone() : new SamplingParams(),
            Runtime = Runtime != null ? Runtime.Clone() : new RuntimeOptions()
        };
        if (History != null)
        {
            for (int i = 0; i < History.Count; i++)
            {
                if (History[i] != null) copy.History.Add(History[i].Clone());
            }
        }
        return copy;
    }
}

internal sealed class BranchSnapshot
{
    public string Name = "";
    public DateTime CapturedUtc;
    public DirectorState State;             // deep clone (no sockets/tokens/CTS)
    public Dictionary<string, string> PresetHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

internal sealed class RequestPlan
{
    public string RequestId = "";
    public DirectorProviderKind Provider;
    public string ProviderModelName = "";   // "Qwen4 35B A3B IQ2_XS" or remote model ID
    public List<ChatMessage> Messages = new List<ChatMessage>();
    public List<string> Route = new List<string>();
    public int EffectiveContext;
    public int InputTokens;                 // exact (local loaded) or local estimate (online / unloaded preview)
    public bool TokensEstimated;            // true if local estimator was used
    public int MaxTokens;
    public bool HistoryCompressed;
    public int OmittedTurns;
    public SamplingParams Sampling;
    public bool IncludeSeedOnRemote;
    public Dictionary<string, object> SettingsSnapshot = new Dictionary<string, object>();
    public Dictionary<string, string> PresetHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public string OutputLanguage = "";
    public string SystemLanguage = "";
    public int PromptRevision;              // Studio main prompt revision at request start
    public int ReferenceRevision;           // Studio reference-image revision at request start
    public bool IsContinuation;
    public string SourceDescription = "";   // e.g. "正常发送" / "对比(英)" / "自动续写 #1"

    // Remote compatibility only: set after a service explicitly rejects a parameter. Messages never change.
    public bool UseMaxCompletionTokens, OmitTemperature, OmitTopP;

    internal bool AdaptToRejection(int statusCode, string errorBody)
    {
        if (Provider == DirectorProviderKind.Local || (statusCode != 400 && statusCode != 422)) return false;
        string low = (errorBody ?? "").ToLowerInvariant();
        bool unsupported = low.Contains("unsupported") || low.Contains("not supported") || low.Contains("not_supported")
            || low.Contains("does not support") || low.Contains("unrecognized") || low.Contains("unknown parameter");
        bool changed = false;
        if (!UseMaxCompletionTokens && low.Contains("max_tokens") && (unsupported || low.Contains("max_completion_tokens")))
            changed = UseMaxCompletionTokens = true;
        if (!OmitTemperature && unsupported && low.Contains("temperature")) changed = OmitTemperature = true;
        if (!OmitTopP && unsupported && low.Contains("top_p")) changed = OmitTopP = true;
        return changed;
    }

    // Exact wire JSON body (Provider-filtered!):
    // - Local:  messages, stream=true, stream_options={include_usage:true}, max_tokens,
    //           temperature, top_p, top_k, min_p, repeat_penalty, seed,
    //           chat_template_kwargs={enable_thinking:false}
    // - Remote: model, messages, stream=true, max_tokens, temperature, top_p
    //           (+ seed ONLY if IncludeSeedOnRemote == true).
    //           STRICTLY OMITS: top_k, min_p, repeat_penalty, chat_template_kwargs, stream_options.
    public Dictionary<string, object> BuildRequestBody()
    {
        var wireMessages = new List<Dictionary<string, object>>();
        if (Messages != null)
        {
            for (int i = 0; i < Messages.Count; i++)
            {
                ChatMessage msg = Messages[i];
                if (msg == null) continue;
                var item = new Dictionary<string, object>();
                item["role"] = msg.Role ?? "";
                item["content"] = msg.Content ?? "";
                wireMessages.Add(item);
            }
        }

        SamplingParams p = Sampling != null ? Sampling : new SamplingParams();
        var body = new Dictionary<string, object>();

        if (Provider == DirectorProviderKind.Local)
        {
            var streamOpts = new Dictionary<string, object>();
            streamOpts["include_usage"] = true;

            var templateKwargs = new Dictionary<string, object>();
            templateKwargs["enable_thinking"] = false;

            body["messages"] = wireMessages;
            body["stream"] = true;
            body["stream_options"] = streamOpts;
            body["max_tokens"] = MaxTokens;
            body["temperature"] = p.Temperature;
            body["top_p"] = p.TopP;
            body["top_k"] = p.TopK;
            body["min_p"] = p.MinP;
            body["repeat_penalty"] = p.RepeatPenalty;
            body["seed"] = p.Seed;
            body["chat_template_kwargs"] = templateKwargs;
        }
        else
        {
            body["model"] = ProviderModelName ?? "";
            body["messages"] = wireMessages;
            body["stream"] = true;
            body[UseMaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = MaxTokens;
            if (!OmitTemperature) body["temperature"] = p.Temperature;
            if (!OmitTopP) body["top_p"] = p.TopP;
            if (IncludeSeedOnRemote)
            {
                body["seed"] = p.Seed;
            }
        }

        return body;
    }
}

internal sealed class RequestRecord
{
    public RequestPlan Plan;
    public Dictionary<string, object> Body; // exact body sent (sanitized, no auth/paths)
    public int EffectiveContext;            // captured at request time for TokenBreakdown!
    public string FinishReason = "";
    public int PromptTokens;
    public int CompletionTokens;
    public double FirstTokenSeconds;
    public double TotalSeconds;
    public double TokensPerSecond;
    public double PeakVramGiB;
    public double PeakProcessGiB;
    public bool Incomplete;
    public string ErrorSummary = "";
}

internal sealed class TokenBreakdown
{
    public int SystemTokens;
    public int HistoryTokens;
    public int CurrentTurnTokens;
    public int TotalInputTokens;
    public int EffectiveContext;
    public int RequestedMaxTokens;
    public bool Estimated;
}

internal sealed class TextStreamChunk
{
    public string Delta = "";
    public string FinishReason = "";
    public bool IsDone;
    public int CompletionTokens;
    public int PromptTokens;
    public double PredictedPerSecond;
    public int PredictedN;
    public string ErrorMessage = "";
}

internal sealed class CompletionResult
{
    public string Text = "";
    public string FinishReason = "";        // "stop", "length", etc.
    public bool IsCut
    {
        get { return HistoryTurn.FinishCut(FinishReason); }
    }
    public bool IsIncomplete;               // true if EOF without [DONE] and without terminal finish_reason
    public int PromptTokens;
    public int CompletionTokens;
    public double FirstTokenSeconds;
    public double TotalSeconds;
    public double TokensPerSecond;
    public double PeakVramGiB;
    public double PeakProcessGiB;
    public string ErrorMessage = "";
    public TextBackendErrorKind ErrorKind = TextBackendErrorKind.None;
}

internal sealed class ProviderTestResult
{
    public bool Success;
    public string Summary = "";
    public string Detail = "";
    public TextBackendErrorKind ErrorKind = TextBackendErrorKind.None;
    public int LatencyMs;
}

internal sealed class ProposalParseResult
{
    public bool Success;
    public Dictionary<string, string> Items = new Dictionary<string, string>(); // keys "1","2","3"
    public string Reason = "";
}

internal sealed class DirectorTextException : Exception
{
    public TextBackendErrorKind Kind { get; private set; }

    public DirectorTextException(TextBackendErrorKind kind, string message, Exception inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }
}

internal interface ITextInferenceClient : IDisposable
{
    DirectorProviderKind ProviderKind { get; }
    string DisplayModelName { get; }
    bool IsLocal { get; }
    bool IsReady { get; }                   // Local: backend.Running && backend.OwnsListener; Remote: config validated
    int EffectiveContext { get; }
    string EffectiveBackendSummary { get; }

    Task EnsureReadyAsync(RuntimeOptions runtime, Action<string> onProgress, CancellationToken token);
    // Tokenizes via /apply-template+/tokenize when IsLocal && IsReady; otherwise uses PromptComposer.EstimateTokensLocal
    Task<int> CountTokensAsync(IList<ChatMessage> messages, CancellationToken token);
    Task<CompletionResult> StreamCompletionAsync(RequestPlan plan, Action<string> onDelta, Action<string> onStage, CancellationToken token);
    Task<ProviderTestResult> TestConnectionAsync(CancellationToken token);
    Task UnloadAsync();
}
