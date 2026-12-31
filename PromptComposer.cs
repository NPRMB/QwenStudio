using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal static class PromptComposer
{
    static readonly Regex ProposalSplitRegex = new Regex(
        @"(?m)^[ \t]*(?:\*\*)?([123])[.、．)](?:\*\*)?[ \t]*",
        RegexOptions.Compiled);

    static readonly int[] LengthTokenPresets = { 256, 512, 1024, 2048 };

    public static string ModeDisplayName(DirectorMode mode)
    {
        switch (mode)
        {
            case DirectorMode.FreeChat: return "自由聊天";
            case DirectorMode.TextToImage: return "文生图";
            case DirectorMode.ImageToImage: return "图生图";
            case DirectorMode.Proposal: return "创意提案";
            case DirectorMode.Studio: return "多轮工作室";
            default: return "文生图";
        }
    }

    public static string ExpandActionText(PresetSnapshot snap, DirectorActionKind action, string userInput)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        string input = userInput ?? "";
        switch (action)
        {
            case DirectorActionKind.Proposal:
            {
                string theme = string.IsNullOrWhiteSpace(input) ? snap.Part(12, "当前主题") : input.Trim();
                var vars = new Dictionary<string, string>();
                vars["主题"] = theme;
                return snap.Part(12, "提案", vars);
            }
            case DirectorActionKind.FinalDraft:
                return snap.Part(12, "最终稿") + (String.IsNullOrWhiteSpace(input) ? "" : "\n" + input);
            case DirectorActionKind.ManualContinue:
                return snap.Part(14, "手动");
            case DirectorActionKind.Normal:
            default:
                return input;
        }
    }

    public static bool IsProposalTurn(DirectorState state, DirectorActionKind action, int pastCount)
    {
        if (state == null) throw new ArgumentNullException("state");
        return action == DirectorActionKind.Proposal
            || (state.Mode == DirectorMode.Proposal
                && pastCount == 0
                && action != DirectorActionKind.FinalDraft
                && action != DirectorActionKind.ManualContinue);
    }

    public static List<string> BuildRouting(
        DirectorState state,
        DirectorActionKind action,
        int pastCount,
        string outputLang,
        string systemLang,
        bool compressed)
    {
        if (state == null) throw new ArgumentNullException("state");
        string outLang = string.IsNullOrEmpty(outputLang) ? (state.OutputLanguage ?? "混") : outputLang;
        string sysLang = string.IsNullOrEmpty(systemLang) ? (state.SystemLanguage ?? "中") : systemLang;

        var nodes = new List<string>();
        if (state.Mode == DirectorMode.FreeChat || state.Preset == 0)
        {
            nodes.Add("自由聊天或预设关闭");
            if (!string.IsNullOrEmpty(state.LockedText)) nodes.Add("锁定");
            if (compressed) nodes.Add("13[历史]");
            if (action == DirectorActionKind.ManualContinue) nodes.Add("14[手动]");
            return nodes;
        }

        nodes.Add(sysLang == "英" ? "04" : "09");
        if (outLang == "混") nodes.Add("05");
        if (state.Mode == DirectorMode.ImageToImage) nodes.Add("06");

        bool isProposal = IsProposalTurn(state, action, pastCount);
        if (action == DirectorActionKind.FinalDraft)
            nodes.Add("12[成稿" + sysLang + "]");
        else if (isProposal)
            nodes.Add("07");
        else if (state.Mode == DirectorMode.Studio)
            nodes.Add("12[工作室]");
        else
            nodes.Add("12[成稿" + sysLang + "]");

        nodes.Add("10[" + sysLang + state.Creativity.ToString(CultureInfo.InvariantCulture) + "]");
        int tierIndex = state.Intensity >= 0 && state.Intensity < PromptCatalog.Tiers.Length ? state.Intensity : 0;
        nodes.Add("15[" + PromptCatalog.Tiers[tierIndex] + "]");
        nodes.Add("13[" + sysLang + "]");

        if (!string.IsNullOrEmpty(state.LockedText)) nodes.Add("13[固定]");
        if (!string.IsNullOrEmpty(state.SelectedProposal)) nodes.Add("已选方案");
        if (!string.IsNullOrEmpty(state.ConfirmedDraft)) nodes.Add("已确认稿");

        if (state.Mode != DirectorMode.Proposal && state.Mode != DirectorMode.Studio && !isProposal)
            nodes.Add("12[末尾" + (outLang == "英" ? "英" : "中") + "]");

        nodes.Add("11[" + outLang + "]");

        if (compressed) nodes.Add("13[历史]");

        if (action == DirectorActionKind.ManualContinue)
        {
            var filtered = new List<string>();
            for (int i = 0; i < nodes.Count; i++)
            {
                string node = nodes[i];
                if (node.StartsWith("11[", StringComparison.Ordinal) || node.StartsWith("12[末尾", StringComparison.Ordinal))
                    continue;
                filtered.Add(node);
            }
            filtered.Add("14[手动]");
            return filtered;
        }

        return nodes;
    }

    public static string ComposeSystemRules(
        PresetSnapshot snap,
        DirectorState state,
        DirectorActionKind action,
        int pastCount,
        string outputLang,
        string systemLang)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (state == null) throw new ArgumentNullException("state");

        if (state.Mode == DirectorMode.FreeChat || state.Preset == 0)
            return state.LockedText ?? "";

        string outLang = string.IsNullOrEmpty(outputLang) ? (state.OutputLanguage ?? "混") : outputLang;
        string sysLang = string.IsNullOrEmpty(systemLang) ? (state.SystemLanguage ?? "中") : systemLang;
        bool isProposal = IsProposalTurn(state, action, pastCount);

        var bits = new List<string>();
        AddIfNonEmpty(bits, snap.Read(sysLang == "英" ? 4 : 9));
        if (outLang == "混") AddIfNonEmpty(bits, snap.Read(5));
        if (state.Mode == DirectorMode.ImageToImage) AddIfNonEmpty(bits, snap.Read(6));

        // Exclusive delivery priority (exact V5 order)
        if (action == DirectorActionKind.FinalDraft)
            AddIfNonEmpty(bits, snap.Part(12, "成稿" + sysLang));
        else if (isProposal)
            AddIfNonEmpty(bits, snap.Read(7));
        else if (state.Mode == DirectorMode.Studio)
            AddIfNonEmpty(bits, snap.Part(12, "工作室"));
        else
            AddIfNonEmpty(bits, snap.Part(12, "成稿" + sysLang));

        int creativity = state.Creativity < 1 ? 1 : (state.Creativity > 4 ? 4 : state.Creativity);
        AddIfNonEmpty(bits, snap.Part(10, sysLang + creativity.ToString(CultureInfo.InvariantCulture)));

        // Intensity (file 15):
        // tier == 0 -> FULL raw read(15) (including section headers & 无审查词汇库)
        // tier 1..4 -> 内容强度 + 当前内容档位 + [tier] + 使用规则 (NO 无审查词汇库)
        int tier = state.Intensity < 0 ? 0 : (state.Intensity > 4 ? 4 : state.Intensity);
        if (tier == 0)
        {
            AddIfNonEmpty(bits, snap.Read(15));
        }
        else
        {
            string tierName = PromptCatalog.Tiers[tier];
            string intensityBlock = string.Join("\n", new[]
            {
                snap.Part(15, "内容强度"),
                "当前内容档位：" + tierName,
                snap.Part(15, tierName),
                snap.Part(15, "使用规则")
            });
            AddIfNonEmpty(bits, intensityBlock);
        }

        var styleVars = new Dictionary<string, string>();
        styleVars["风格"] = string.IsNullOrWhiteSpace(state.Style) ? "自动" : state.Style;
        AddIfNonEmpty(bits, snap.Part(13, sysLang, styleVars));

        if (!string.IsNullOrEmpty(state.LockedText))
        {
            var lockVars = new Dictionary<string, string>();
            lockVars["锁定"] = state.LockedText;
            AddIfNonEmpty(bits, snap.Part(13, "固定", lockVars));
        }

        if (!string.IsNullOrEmpty(state.SelectedProposal))
            bits.Add("已选方案：" + state.SelectedProposal);

        if (!string.IsNullOrEmpty(state.ConfirmedDraft))
            bits.Add("用户确认过的画面：" + state.ConfirmedDraft);

        return string.Join("\n", bits);
    }

    static void AddIfNonEmpty(List<string> list, string value)
    {
        if (!string.IsNullOrEmpty(value)) list.Add(value);
    }

    public static string ComposeUserFrame(
        PresetSnapshot snap,
        DirectorState state,
        DirectorActionKind action,
        int pastCount,
        string expandedQuery,
        string outputLang)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (state == null) throw new ArgumentNullException("state");

        string q = expandedQuery ?? "";
        if (state.Mode == DirectorMode.FreeChat || state.Preset == 0 || action == DirectorActionKind.ManualContinue)
            return q;

        string outLang = string.IsNullOrEmpty(outputLang) ? (state.OutputLanguage ?? "混") : outputLang;
        bool isProposal = IsProposalTurn(state, action, pastCount);

        if (state.Mode != DirectorMode.Proposal && state.Mode != DirectorMode.Studio && !isProposal)
        {
            q = q + "\n" + snap.Part(12, outLang == "英" ? "末尾英" : "末尾中");
        }

        string sizeSection = outLang == "英" ? "英文长度" : "中文长度";
        string[] sizes = snap.Part(11, sizeSection).Split('\n');
        if (sizes.Length != 4)
            throw new InvalidOperationException("11 号文件的长度区段需要四行");

        int lvl = state.LengthLevel < 1 ? 1 : (state.LengthLevel > 4 ? 4 : state.LengthLevel);
        string lengthVal = state.CustomLength > 0
            ? state.CustomLength.ToString(CultureInfo.InvariantCulture)
            : sizes[lvl - 1].Trim();

        var vars = new Dictionary<string, string>();
        vars["长度"] = lengthVal;
        return q + "\n\n" + snap.Part(11, outLang, vars);
    }

    public static int ComputeOutputBudget(DirectorState state, int effectiveContext)
    {
        if (state == null) throw new ArgumentNullException("state");
        int ctx = effectiveContext > 0 ? effectiveContext : 4096;
        int lvl = state.LengthLevel < 1 ? 1 : (state.LengthLevel > 4 ? 4 : state.LengthLevel);
        int raw;
        if (state.Mode == DirectorMode.FreeChat)
            raw = state.ChatLimit;
        else if (state.CustomLength > 0)
            raw = Math.Min(4096, state.CustomLength * 3 + 128);
        else
            raw = LengthTokenPresets[lvl - 1];

        return Math.Min(raw, ctx / 2);
    }

    public static string SafeSliceTextElements(string text, int maxElements)
    {
        if (string.IsNullOrEmpty(text) || maxElements <= 0) return "";
        TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(text);
        var sb = new StringBuilder();
        int count = 0;
        while (count < maxElements && enumerator.MoveNext())
        {
            sb.Append(enumerator.GetTextElement());
            count++;
        }
        return sb.ToString();
    }

    static int EstimateStringTokens(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        double sum = 0.0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sum += 1.2;
                i++;
            }
            else if ((c >= 0x3000 && c <= 0x9FFF)
                || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0xFF00 && c <= 0xFFEF))
            {
                sum += 1.2;
            }
            else if (c < 0x80)
            {
                sum += 0.28;
            }
            else
            {
                sum += 0.65;
            }
        }
        int rounded = (int)Math.Ceiling(sum);
        return rounded < 1 ? 1 : rounded;
    }

    public static int EstimateTokensLocal(IList<ChatMessage> messages)
    {
        if (messages == null || messages.Count == 0) return 0;
        int total = 2; // assistant reply primer
        for (int i = 0; i < messages.Count; i++)
        {
            ChatMessage m = messages[i];
            if (m == null) continue;
            total += 4 + EstimateStringTokens(m.Content);
        }
        return total;
    }

    public static Task<RequestPlan> BuildRequestPlanAsync(
        PresetSnapshot snap,
        DirectorState state,
        IList<HistoryTurn> past,
        DirectorActionKind action,
        string rawUserInput,
        string outputLang,
        string systemLang,
        ITextInferenceClient client,
        bool includeSeedOnRemote,
        int promptRev,
        int refRev,
        string sourceDesc,
        CancellationToken token)
    {
        return BuildRequestPlanCoreAsync(
            snap, state, past, action, rawUserInput, false,
            outputLang, systemLang, client, includeSeedOnRemote,
            promptRev, refRev, sourceDesc, token);
    }

    internal static async Task<RequestPlan> BuildRequestPlanCoreAsync(
        PresetSnapshot snap,
        DirectorState state,
        IList<HistoryTurn> past,
        DirectorActionKind action,
        string userInput,
        bool alreadyExpanded,
        string outputLang,
        string systemLang,
        ITextInferenceClient client,
        bool includeSeedOnRemote,
        int promptRev,
        int refRev,
        string sourceDesc,
        CancellationToken token)
    {
        if (snap == null) throw new ArgumentNullException("snap");
        if (state == null) throw new ArgumentNullException("state");
        if (client == null) throw new ArgumentNullException("client");
        if (!snap.IsValid)
            throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "预设文件存在结构错误：" + string.Join("；", snap.Errors));

        IList<HistoryTurn> pastList = past ?? new List<HistoryTurn>();
        int pastCount = pastList.Count;

        string outLang = string.IsNullOrEmpty(outputLang) ? (state.OutputLanguage ?? "混") : outputLang;
        string sysLang = string.IsNullOrEmpty(systemLang) ? (state.SystemLanguage ?? "中") : systemLang;
        string expanded = alreadyExpanded ? (userInput ?? "") : ExpandActionText(snap, action, userInput);

        string baseSystem = ComposeSystemRules(snap, state, action, pastCount, outLang, sysLang);
        string userContent = (action == DirectorActionKind.ManualContinue)
            ? expanded
            : ComposeUserFrame(snap, state, action, pastCount, expanded, outLang);

        var local = client as LlamaClient;
        bool pendingReload = local != null && !local.Matches(state.Runtime);
        int effectiveCtx = pendingReload || client.EffectiveContext <= 0 ? state.Runtime.Context : client.EffectiveContext;
        if (effectiveCtx < 64) effectiveCtx = 4096;

        int budget = ComputeOutputBudget(state, effectiveCtx);
        bool tokensEstimated = pendingReload || !(client.IsLocal && client.IsReady);

        int keepStart = 0;
        List<ChatMessage> messages = null;
        int used = 0;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            string sysmsg = baseSystem ?? "";
            int keepCount = pastCount - keepStart;

            if (keepCount < pastCount && pastCount > 0)
            {
                int excerptStart = Math.Max(0, keepStart - 5);
                var excerpts = new List<string>();
                for (int i = excerptStart; i < keepStart; i++)
                {
                    HistoryTurn omittedTurn = pastList[i];
                    excerpts.Add(SafeSliceTextElements(omittedTurn != null ? (omittedTurn.UserText ?? "") : "", 80));
                }

                var histVars = new Dictionary<string, string>();
                histVars["首条"] = pastList[0] != null ? (pastList[0].UserText ?? "") : "";
                histVars["摘录"] = string.Join("；", excerpts);
                string historyBlock = snap.Part(13, "历史", histVars);

                // Quirk 7 fix: omit leading newline when baseSystem is empty
                sysmsg = string.IsNullOrEmpty(sysmsg) ? historyBlock : (sysmsg + "\n" + historyBlock);
            }

            messages = new List<ChatMessage>();
            if (!string.IsNullOrEmpty(sysmsg))
                messages.Add(new ChatMessage("system", sysmsg));

            for (int i = keepStart; i < pastCount; i++)
            {
                HistoryTurn turn = pastList[i];
                if (turn == null) continue;
                messages.Add(new ChatMessage("user", turn.UserText ?? ""));
                messages.Add(new ChatMessage("assistant", turn.AssistantText ?? ""));
            }

            messages.Add(new ChatMessage("user", userContent));

            used = pendingReload ? EstimateTokensLocal(messages) : await client.CountTokensAsync(messages, token).ConfigureAwait(false);
            if (used + budget + 64 <= effectiveCtx || keepCount <= 1)
                break;

            keepStart++;
        }

        int maxTokens = Math.Min(budget, effectiveCtx - used - 64);
        if (maxTokens < 32)
        {
            throw new DirectorTextException(
                TextBackendErrorKind.OutOfMemory,
                "上下文空间不足，请缩短输入、扩大上下文窗口或开启新对话。");
        }

        bool compressed = keepStart > 0;
        List<string> route = BuildRouting(state, action, pastCount, outLang, sysLang, compressed);

        var settingsSnap = BuildSettingsSnapshot(state, client, outLang, sysLang, effectiveCtx);
        var hashesCopy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (snap.Hashes != null)
        {
            foreach (KeyValuePair<string, string> kv in snap.Hashes)
                hashesCopy[kv.Key] = kv.Value;
        }

        return new RequestPlan
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Provider = client.ProviderKind,
            ProviderModelName = client.DisplayModelName ?? "",
            Messages = messages,
            Route = route,
            EffectiveContext = effectiveCtx,
            InputTokens = used,
            TokensEstimated = tokensEstimated,
            MaxTokens = maxTokens,
            HistoryCompressed = compressed,
            OmittedTurns = keepStart,
            Sampling = state.Params != null ? state.Params.Clone() : new SamplingParams(),
            IncludeSeedOnRemote = includeSeedOnRemote,
            SettingsSnapshot = settingsSnap,
            PresetHashes = hashesCopy,
            OutputLanguage = outLang,
            SystemLanguage = sysLang,
            PromptRevision = promptRev,
            ReferenceRevision = refRev,
            IsContinuation = (action == DirectorActionKind.ManualContinue),
            SourceDescription = sourceDesc ?? ""
        };
    }

    internal static Dictionary<string, object> BuildSettingsSnapshot(
        DirectorState state,
        ITextInferenceClient client,
        string outputLang,
        string systemLang,
        int effectiveContext)
    {
        SamplingParams p = state.Params != null ? state.Params : new SamplingParams();
        RuntimeOptions r = state.Runtime != null ? state.Runtime : new RuntimeOptions();
        int tierIdx = state.Intensity >= 0 && state.Intensity < PromptCatalog.Tiers.Length ? state.Intensity : 0;

        string backendLabel;
        if (client != null && !client.IsLocal)
            backendLabel = "remote";
        else if (client != null && !string.IsNullOrWhiteSpace(client.EffectiveBackendSummary))
            backendLabel = client.EffectiveBackendSummary;
        else
            backendLabel = r.Backend ?? "auto";

        var dict = new Dictionary<string, object>();
        dict["model"] = client != null ? (client.DisplayModelName ?? "") : "";
        dict["branch"] = state.BranchName ?? "主线";
        dict["mode"] = ModeDisplayName(state.Mode);
        dict["preset"] = state.Preset;
        dict["language"] = outputLang ?? state.OutputLanguage ?? "混";
        dict["system"] = systemLang ?? state.SystemLanguage ?? "中";
        dict["creativity"] = state.Creativity;
        dict["intensity"] = PromptCatalog.Tiers[tierIdx];
        dict["length"] = state.CustomLength > 0 ? state.CustomLength : state.LengthLevel;
        dict["style"] = state.Style ?? "自动";
        dict["locked"] = state.LockedText ?? "";
        dict["choice"] = state.SelectedProposal ?? "";
        dict["confirmed"] = !string.IsNullOrEmpty(state.ConfirmedDraft);
        dict["context"] = effectiveContext;
        dict["backend"] = backendLabel;
        dict["kv"] = r.KvMode ?? "默认";
        dict["repair"] = r.RepairLora;
        dict["autoContinue"] = state.EffectiveAutoContinue;
        dict["chatLimit"] = state.ChatLimit;
        dict["temperature"] = p.Temperature;
        dict["top_p"] = p.TopP;
        dict["top_k"] = p.TopK;
        dict["min_p"] = p.MinP;
        dict["repeat_penalty"] = p.RepeatPenalty;
        dict["seed"] = p.Seed;
        return dict;
    }

    public static ProposalParseResult ParseProposals(string assistantText)
    {
        var result = new ProposalParseResult();
        if (string.IsNullOrWhiteSpace(assistantText))
        {
            result.Success = false;
            result.Reason = "未识别三行编号，可直接输入你选定的描述。";
            return result;
        }

        string normalized = assistantText.Replace("\r\n", "\n").Replace("\r", "\n");
        string[] parts = ProposalSplitRegex.Split(normalized);
        if (parts.Length != 7)
        {
            result.Success = false;
            result.Reason = "未识别三行编号，可直接输入你选定的描述。";
            return result;
        }

        var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < 7; i += 2)
        {
            string label = parts[i];
            string body = (parts[i + 1] ?? "").Trim();
            if (mapped.ContainsKey(label) || string.IsNullOrWhiteSpace(body))
            {
                result.Success = false;
                result.Reason = "编号重复或内容为空，请直接输入你选定的方案描述。";
                return result;
            }
            mapped[label] = body;
        }

        if (!mapped.ContainsKey("1") || !mapped.ContainsKey("2") || !mapped.ContainsKey("3"))
        {
            result.Success = false;
            result.Reason = "未识别完整 1/2/3 编号，可直接输入你选定的描述。";
            return result;
        }

        result.Items = mapped;
        result.Success = true;
        result.Reason = "";
        return result;
    }

    public static int DetectSingleAutoTier(string selectedProposal)
    {
        if (string.IsNullOrEmpty(selectedProposal)) return 0;
        int matched = 0;
        int hitCount = 0;
        for (int j = 1; j < PromptCatalog.Tiers.Length; j++)
        {
            if (selectedProposal.IndexOf(PromptCatalog.Tiers[j], StringComparison.Ordinal) >= 0)
            {
                matched = j;
                hitCount++;
            }
        }
        return hitCount == 1 ? matched : 0;
    }

    public static string JoinContinuation(string existing, string appended)
    {
        // Quirk 4 fix: NEVER strip leading boundary whitespace on appended continuation text.
        if (string.IsNullOrEmpty(existing)) return appended ?? "";
        if (string.IsNullOrEmpty(appended)) return existing;
        return existing + appended;
    }
}
