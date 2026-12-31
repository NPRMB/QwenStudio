using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal static class DirectorSnapshot
{
    static readonly string[] AllowedSettingKeys =
    {
        "branch", "mode", "preset", "language", "system",
        "creativity", "intensity", "length", "style", "locked",
        "choice", "confirmed", "context", "backend", "kv",
        "repair", "autoContinue", "chatLimit",
        "temperature", "top_p", "top_k", "min_p", "repeat_penalty", "seed"
    };

    static readonly string[] AllowedBodyKeys =
    {
        "model", "messages", "stream", "stream_options", "max_tokens", "max_completion_tokens",
        "temperature", "top_p", "top_k", "min_p", "repeat_penalty", "seed",
        "chat_template_kwargs"
    };

    public static BranchSnapshot Capture(string name, DirectorState state, Dictionary<string, string> presetHashes)
    {
        if (state == null) throw new ArgumentNullException("state");
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (presetHashes != null)
        {
            foreach (KeyValuePair<string, string> kv in presetHashes)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                    hashes[kv.Key] = kv.Value ?? "";
            }
        }

        return new BranchSnapshot
        {
            Name = name ?? "",
            CapturedUtc = DateTime.UtcNow,
            State = state.DeepClone(),
            PresetHashes = hashes
        };
    }

    public static bool Restore(DirectorState target, BranchSnapshot snapshot, out bool runtimeChanged)
    {
        runtimeChanged = false;
        if (target == null || snapshot == null || snapshot.State == null)
            return false;

        RuntimeOptions currentRuntime = target.Runtime != null ? target.Runtime : new RuntimeOptions();
        RuntimeOptions snapRuntime = snapshot.State.Runtime != null ? snapshot.State.Runtime : new RuntimeOptions();
        runtimeChanged = currentRuntime.RequiresReload(snapRuntime);

        DirectorState cloned = snapshot.State.DeepClone();
        target.Mode = cloned.Mode;
        target.Preset = cloned.Preset;
        target.SystemLanguage = cloned.SystemLanguage;
        target.OutputLanguage = cloned.OutputLanguage;
        target.Style = cloned.Style;
        target.Creativity = cloned.Creativity;
        target.LengthLevel = cloned.LengthLevel;
        target.CustomLength = cloned.CustomLength;
        target.Intensity = cloned.Intensity;
        target.IntensitySource = cloned.IntensitySource;
        target.ChatLimit = cloned.ChatLimit;
        target.AutoContinue = cloned.AutoContinue;
        target.LockedText = cloned.LockedText;
        target.SelectedProposal = cloned.SelectedProposal;
        target.SelectedProposalTurnId = cloned.SelectedProposalTurnId;
        target.ConfirmedDraft = cloned.ConfirmedDraft;
        target.ConfirmedDraftId = cloned.ConfirmedDraftId;
        target.BranchName = cloned.BranchName;
        target.History = cloned.History;
        target.Params = cloned.Params;
        target.Runtime = cloned.Runtime;

        return true;
    }

    public static Dictionary<string, object> BuildSanitizedExport(IList<RequestRecord> records)
    {
        var list = new List<Dictionary<string, object>>();
        if (records != null)
        {
            for (int i = 0; i < records.Count; i++)
            {
                RequestRecord rec = records[i];
                if (rec == null) continue;
                list.Add(ProjectRecord(rec));
            }
        }

        var root = new Dictionary<string, object>();
        root["exportedAtUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        root["version"] = "4.0.0-beta2";
        root["requests"] = list;
        return root;
    }

    static Dictionary<string, object> ProjectRecord(RequestRecord rec)
    {
        RequestPlan plan = rec.Plan;

        var settingsOut = new Dictionary<string, object>();
        if (plan != null && plan.SettingsSnapshot != null)
        {
            for (int i = 0; i < AllowedSettingKeys.Length; i++)
            {
                string key = AllowedSettingKeys[i];
                object val;
                if (!plan.SettingsSnapshot.TryGetValue(key, out val))
                {
                    if (key == "autoContinue") plan.SettingsSnapshot.TryGetValue("auto_continue", out val);
                    else if (key == "chatLimit") plan.SettingsSnapshot.TryGetValue("chat_limit", out val);
                    else continue;
                }
                if (val == null) continue;

                if (key == "backend")
                {
                    string bs = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
                    if (LooksLikePathOrUrl(bs))
                        bs = (plan.Provider == DirectorProviderKind.RemoteOpenAi) ? "remote" : "local";
                    settingsOut[key] = bs;
                }
                else
                {
                    settingsOut[key] = CloneSafePrimitive(val);
                }
            }
        }

        Dictionary<string, object> rawBody = rec.Body;
        if (rawBody == null && plan != null)
            rawBody = plan.BuildRequestBody();
        var bodyOut = ProjectBody(rawBody);

        var metrics = new Dictionary<string, object>();
        metrics["finishReason"] = rec.FinishReason ?? "";
        metrics["promptTokens"] = rec.PromptTokens;
        metrics["completionTokens"] = rec.CompletionTokens;
        metrics["firstTokenSeconds"] = Math.Round(rec.FirstTokenSeconds, 3);
        metrics["totalSeconds"] = Math.Round(rec.TotalSeconds, 3);
        metrics["tokensPerSecond"] = Math.Round(rec.TokensPerSecond, 2);
        metrics["incomplete"] = rec.Incomplete;

        var routeCopy = new List<string>();
        if (plan != null && plan.Route != null)
        {
            for (int i = 0; i < plan.Route.Count; i++)
                routeCopy.Add(plan.Route[i] ?? "");
        }

        var entry = new Dictionary<string, object>();
        entry["source"] = plan != null ? (plan.SourceDescription ?? "") : "";
        entry["provider"] = plan != null ? plan.Provider.ToString() : "";
        entry["model"] = plan != null ? SanitizeModelLabel(plan.ProviderModelName) : "";
        entry["route"] = routeCopy;
        entry["effectiveContext"] = rec.EffectiveContext > 0
            ? rec.EffectiveContext
            : (plan != null ? plan.EffectiveContext : 0);
        entry["tokensEstimated"] = plan != null && plan.TokensEstimated;
        entry["settings"] = settingsOut;
        entry["body"] = bodyOut;
        entry["metrics"] = metrics;
        return entry;
    }

    static Dictionary<string, object> ProjectBody(Dictionary<string, object> rawBody)
    {
        var bodyOut = new Dictionary<string, object>();
        if (rawBody == null) return bodyOut;

        for (int i = 0; i < AllowedBodyKeys.Length; i++)
        {
            string key = AllowedBodyKeys[i];
            object val;
            if (!rawBody.TryGetValue(key, out val) || val == null) continue;

            if (key == "messages")
            {
                var msgsOut = new List<Dictionary<string, object>>();
                var enumerable = val as IEnumerable;
                if (enumerable != null && !(val is string))
                {
                    foreach (object item in enumerable)
                    {
                        var d = item as IDictionary;
                        if (d == null) continue;
                        var cleanMsg = new Dictionary<string, object>();
                        cleanMsg["role"] = d.Contains("role") && d["role"] != null
                            ? Convert.ToString(d["role"], CultureInfo.InvariantCulture)
                            : "";
                        cleanMsg["content"] = d.Contains("content") && d["content"] != null
                            ? Convert.ToString(d["content"], CultureInfo.InvariantCulture)
                            : "";
                        msgsOut.Add(cleanMsg);
                    }
                }
                bodyOut["messages"] = msgsOut;
            }
            else if (key == "stream_options")
            {
                var d = val as IDictionary;
                if (d != null && d.Contains("include_usage"))
                {
                    var so = new Dictionary<string, object>();
                    so["include_usage"] = Convert.ToBoolean(d["include_usage"], CultureInfo.InvariantCulture);
                    bodyOut["stream_options"] = so;
                }
            }
            else if (key == "chat_template_kwargs")
            {
                var d = val as IDictionary;
                if (d != null && d.Contains("enable_thinking"))
                {
                    var ctk = new Dictionary<string, object>();
                    ctk["enable_thinking"] = Convert.ToBoolean(d["enable_thinking"], CultureInfo.InvariantCulture);
                    bodyOut["chat_template_kwargs"] = ctk;
                }
            }
            else if (key == "model")
            {
                bodyOut["model"] = SanitizeModelLabel(Convert.ToString(val, CultureInfo.InvariantCulture));
            }
            else
            {
                bodyOut[key] = CloneSafePrimitive(val);
            }
        }

        return bodyOut;
    }

    static bool LooksLikePathOrUrl(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.IndexOf("://", StringComparison.Ordinal) >= 0) return true;
        if (s.IndexOf('\\') >= 0) return true;
        if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':') return true;
        return false;
    }

    static string SanitizeModelLabel(string model)
    {
        string s = model ?? "";
        if (LooksLikePathOrUrl(s)) return "model";
        return s;
    }

    static object CloneSafePrimitive(object val)
    {
        if (val == null) return "";
        if (val is bool || val is int || val is long || val is double || val is float || val is decimal || val is string)
            return val;
        return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
    }

    public static void WriteExportJson(string destinationPath, IList<RequestRecord> records, bool privacy = false)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("导出路径不能为空。", "destinationPath");

        Dictionary<string, object> exportObj = BuildSanitizedExport(records);
        if (privacy)
        {
            foreach (var item in (List<Dictionary<string,object>>)exportObj["requests"])
            {
                item.Remove("settings");
                item.Remove("model");
                item.Remove("source");
                item.Remove("route");
                ((Dictionary<string,object>)item["metrics"]).Remove("finishReason");
                var body = (Dictionary<string,object>)item["body"];
                body.Remove("messages");
                body.Remove("model");
            }
        }
        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string compact = ser.Serialize(exportObj);
        string pretty = PrettyFormatJson(compact);

        string parent = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        string tmp = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var utf8NoBom = new UTF8Encoding(false);
        try
        {
            File.WriteAllText(tmp, pretty, utf8NoBom);
            if (File.Exists(destinationPath)) File.Replace(tmp, destinationPath, null);
            else File.Move(tmp, destinationPath);
            tmp = null;
        }
        finally
        {
            if (tmp != null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static string PrettyFormatJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return "{}";
        var sb = new StringBuilder(json.Length + 256);
        int indent = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if (inString)
            {
                sb.Append(c);
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    sb.Append(c);
                    break;
                case '{':
                case '[':
                    sb.Append(c);
                    if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']'))
                    {
                        sb.Append(json[++i]);
                    }
                    else
                    {
                        indent++;
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                    }
                    break;
                case '}':
                case ']':
                    indent = Math.Max(0, indent - 1);
                    sb.AppendLine();
                    AppendIndent(sb, indent);
                    sb.Append(c);
                    break;
                case ',':
                    sb.Append(c);
                    sb.AppendLine();
                    AppendIndent(sb, indent);
                    break;
                case ':':
                    sb.Append(": ");
                    break;
                default:
                    if (!char.IsWhiteSpace(c)) sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    static void AppendIndent(StringBuilder sb, int level)
    {
        for (int i = 0; i < level; i++) sb.Append("  ");
    }
}
