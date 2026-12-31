using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class SseParser
{
    const int MaxLineChars = 4 * 1024 * 1024;

    readonly Decoder utf8Decoder = Encoding.UTF8.GetDecoder();
    readonly StringBuilder lineBuffer = new StringBuilder(1024);
    readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    char[] charScratch = new char[4096];
    bool frameOverflowed;

    // Count progress without retaining or emitting hidden model tokens.
    public long ProgressFrames { get; private set; }
    public bool SawDone { get; private set; }
    public string LastFinishReason { get; private set; }
    public int PromptTokens { get; private set; }
    public int CompletionTokens { get; private set; }
    public double PredictedPerSecond { get; private set; }
    public int PredictedN { get; private set; }
    public bool IsCleanlyCompleted { get { return !reasoning && (SawDone || !string.IsNullOrEmpty(LastFinishReason)); } }

    bool reasoning;
    string pending = "";
    string VisibleText(string fragment, bool finish)
    {
        var visible = new StringBuilder();
        pending += fragment;
        int offset = 0;
        while (offset < pending.Length)
        {
            string tag = reasoning ? "</think>" : "<think>";
            int next = pending.IndexOf('<',offset);
            if (next < 0)
            {
                if (!reasoning) visible.Append(pending,offset,pending.Length-offset);
                offset = pending.Length;
                break;
            }
            if (!reasoning) visible.Append(pending,offset,next-offset);
            offset = next;
            if (pending.Length-offset < tag.Length && tag.StartsWith(pending.Substring(offset),StringComparison.OrdinalIgnoreCase)) break;
            if (String.Compare(pending,offset,tag,0,tag.Length,StringComparison.OrdinalIgnoreCase)==0)
            {
                reasoning = !reasoning;
                offset += tag.Length;
            }
            else { if (!reasoning) visible.Append('<'); offset++; }
        }
        pending = pending.Substring(offset);
        if (finish && !reasoning) { visible.Append(pending); pending = ""; }
        return visible.ToString();
    }

    // Some services drop the opening tag and stream only "</think>". Everything before it is reasoning.
    // A tag that is quoted or spaced out inside a sentence is ordinary text and stays untouched.
    internal static string CleanReply(string text)
    {
        const string tag = "</think>";
        if (string.IsNullOrEmpty(text)) return text ?? "";
        int at = text.LastIndexOf(tag, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            int end = at + tag.Length;
            int left=at-1, right=end;
            while(left>=0 && (text[left]==' ' || text[left]=='\t'))left--;
            while(right<text.Length && (text[right]==' ' || text[right]=='\t'))right++;
            bool mentioned=(left>=0 && IsMention(text[left])) || (right<text.Length && IsMention(text[right]));
            // Keep literal tag descriptions and quoted examples.
            if(left>=1 && (text.Substring(left-1,2)=="标签" || text.Substring(left-1,2)=="字符"))mentioned=true;
            if (!mentioned) return text.Substring(end).TrimStart();
            at = at == 0 ? -1 : text.LastIndexOf(tag, at - 1, StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    static bool IsMention(char c)
    {
        return "`\"'“”‘’「」『』《》（）()".IndexOf(c) >= 0;
    }

    public SseParser()
    {
        LastFinishReason = "";
    }

    public List<TextStreamChunk> Feed(byte[] buffer, int offset, int count)
    {
        var results = new List<TextStreamChunk>();
        if (buffer == null || count <= 0) return results;
        if (offset < 0 || offset + count > buffer.Length)
            throw new ArgumentOutOfRangeException("count");

        int needed = utf8Decoder.GetCharCount(buffer, offset, count, false);
        if (needed > charScratch.Length) charScratch = new char[Math.Max(needed, charScratch.Length * 2)];
        int produced = utf8Decoder.GetChars(buffer, offset, count, charScratch, 0, false);
        ConsumeChars(charScratch, produced, results);
        return results;
    }

    public List<TextStreamChunk> Complete()
    {
        var results = new List<TextStreamChunk>();
        byte[] empty = new byte[0];
        int needed = utf8Decoder.GetCharCount(empty, 0, 0, true);
        if (needed > 0)
        {
            if (needed > charScratch.Length) charScratch = new char[needed];
            int produced = utf8Decoder.GetChars(empty, 0, 0, charScratch, 0, true);
            ConsumeChars(charScratch, produced, results);
        }

        if (frameOverflowed)
        {
            frameOverflowed = false;
            lineBuffer.Length = 0;
            return results;
        }

        if (lineBuffer.Length > 0)
        {
            string remaining = ExtractLine();
            ProcessLine(remaining, results);
        }
        return results;
    }

    void ConsumeChars(char[] chars, int length, List<TextStreamChunk> results)
    {
        for (int i = 0; i < length; i++)
        {
            char c = chars[i];
            if (c == '\n')
            {
                if (frameOverflowed)
                {
                    frameOverflowed = false;
                    lineBuffer.Length = 0;
                    continue;
                }
                string line = ExtractLine();
                ProcessLine(line, results);
            }
            else
            {
                if (frameOverflowed) continue;
                if (lineBuffer.Length >= MaxLineChars)
                {
                    frameOverflowed = true;
                    lineBuffer.Length = 0;
                    results.Add(new TextStreamChunk
                    {
                        ErrorMessage = "SSE 单帧长度超过安全上限（4 MB），已中止解析。"
                    });
                    continue;
                }
                lineBuffer.Append(c);
            }
        }
    }

    string ExtractLine()
    {
        int len = lineBuffer.Length;
        if (len > 0 && lineBuffer[len - 1] == '\r') len--;
        string line = len > 0 ? lineBuffer.ToString(0, len) : "";
        lineBuffer.Length = 0;
        return line;
    }

    void ProcessLine(string line, List<TextStreamChunk> results)
    {
        if (string.IsNullOrEmpty(line)) return;
        if (line[0] == ':') return;

        if (line.StartsWith("data:", StringComparison.Ordinal))
        {
            string payload = line.Substring(5);
            if (payload.Length > 0 && payload[0] == ' ') payload = payload.Substring(1);
            payload = payload.Trim();
            if (payload.Length == 0) return;

            if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
            {
                string tail = VisibleText("", true);
                if (tail.Length > 0) results.Add(new TextStreamChunk { Delta = tail });
                SawDone = true;
                results.Add(new TextStreamChunk { IsDone = true });
                return;
            }

            ParseJsonPayload(payload, results);
            return;
        }

        // Ignore standard SSE metadata fields (event:, id:, retry:).
        if (line.StartsWith("event:", StringComparison.Ordinal) ||
            line.StartsWith("id:", StringComparison.Ordinal) ||
            line.StartsWith("retry:", StringComparison.Ordinal))
            return;

        // Defensive check: some non-compliant proxies return raw JSON error on HTTP 200.
        string trimmed = line.Trim();
        if (trimmed.Length > 1 && trimmed[0] == '{')
        {
            string err;
            if (TryExtractRawError(trimmed, out err))
            {
                results.Add(new TextStreamChunk { ErrorMessage = err });
            }
        }
    }

    void ParseJsonPayload(string payload, List<TextStreamChunk> results)
    {
        object parsed;
        try
        {
            parsed = serializer.DeserializeObject(payload);
        }
        catch (Exception)
        {
            results.Add(new TextStreamChunk { ErrorMessage = "SSE 数据解析失败（JSON 格式异常）。" });
            return;
        }

        var root = parsed as IDictionary<string, object>;
        if (root == null)
        {
            results.Add(new TextStreamChunk { ErrorMessage = "SSE 数据格式异常（非 JSON 对象）。" });
            return;
        }

        object errorObj;
        if (root.TryGetValue("error", out errorObj) && errorObj != null)
        {
            results.Add(new TextStreamChunk { ErrorMessage = ExtractErrorText(errorObj) });
            return;
        }

        var chunk = new TextStreamChunk();
        bool hasData = false;

        object usageObj;
        if (root.TryGetValue("usage", out usageObj))
        {
            var usage = usageObj as IDictionary<string, object>;
            if (usage != null)
            {
                int pt;
                if (TryGetInt(usage, "prompt_tokens", out pt) && pt >= 0)
                {
                    PromptTokens = pt;
                    chunk.PromptTokens = pt;
                    hasData = true;
                }
                int ct;
                if (TryGetInt(usage, "completion_tokens", out ct) && ct >= 0)
                {
                    CompletionTokens = ct;
                    chunk.CompletionTokens = ct;
                    hasData = true;
                }
            }
        }

        object timingsObj;
        if (root.TryGetValue("timings", out timingsObj))
        {
            var timings = timingsObj as IDictionary<string, object>;
            if (timings != null)
            {
                int predN;
                if (TryGetInt(timings, "predicted_n", out predN) && predN >= 0)
                {
                    PredictedN = predN;
                    chunk.PredictedN = predN;
                    hasData = true;
                }
                double predPerSec;
                if (TryGetDouble(timings, "predicted_per_second", out predPerSec) && predPerSec > 0)
                {
                    PredictedPerSecond = predPerSec;
                    chunk.PredictedPerSecond = predPerSec;
                    hasData = true;
                }
            }
        }

        object choicesObj;
        if (root.TryGetValue("choices", out choicesObj))
        {
            var choices = choicesObj as IList;
            if (choices != null && choices.Count > 0)
            {
                var choice0 = choices[0] as IDictionary<string, object>;
                if (choice0 != null)
                {
                    object finishObj;
                    if (choice0.TryGetValue("finish_reason", out finishObj))
                    {
                        string finish = finishObj as string;
                        if (!string.IsNullOrEmpty(finish))
                        {
                            LastFinishReason = finish;
                            chunk.FinishReason = finish;
                            hasData = true;
                        }
                    }

                    object deltaObj;
                    if (choice0.TryGetValue("delta", out deltaObj))
                    {
                        var delta = deltaObj as IDictionary<string, object>;
                        if (delta != null)
                        {
                            object hidden;
                            if((delta.TryGetValue("reasoning_content",out hidden) || delta.TryGetValue("thinking",out hidden) ||
                                delta.TryGetValue("reasoning",out hidden)) && !String.IsNullOrEmpty(hidden as string))ProgressFrames++;
                            // Only delta.content contributes to the visible draft.
                            object contentObj;
                            if (delta.TryGetValue("content", out contentObj))
                            {
                                string content = contentObj as string;
                                if (!string.IsNullOrEmpty(content))
                                {
                                    ProgressFrames++;
                                    chunk.Delta = VisibleText(content,false);
                                    hasData |= chunk.Delta.Length > 0;
                                }
                            }
                        }
                    }
                }
            }
        }

        if (hasData) results.Add(chunk);
    }

    bool TryExtractRawError(string jsonText, out string error)
    {
        error = "";
        try
        {
            var root = serializer.DeserializeObject(jsonText) as IDictionary<string, object>;
            if (root == null) return false;
            object errObj;
            if (root.TryGetValue("error", out errObj) && errObj != null)
            {
                error = ExtractErrorText(errObj);
                return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    string ExtractErrorText(object errObj)
    {
        string direct = errObj as string;
        if (!string.IsNullOrEmpty(direct)) return direct;

        var dict = errObj as IDictionary<string, object>;
        if (dict != null)
        {
            object msgObj;
            if (dict.TryGetValue("message", out msgObj) && msgObj != null)
            {
                string msg = Convert.ToString(msgObj, CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(msg)) return msg;
            }
            object typeObj;
            if (dict.TryGetValue("type", out typeObj) && typeObj != null)
            {
                string t = Convert.ToString(typeObj, CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
            try { return serializer.Serialize(dict); }
            catch (Exception) { }
        }

        string fallback = Convert.ToString(errObj, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(fallback) ? "服务端返回未知错误。" : fallback;
    }

    static bool TryGetInt(IDictionary<string, object> dict, string key, out int value)
    {
        value = 0;
        object raw;
        if (!dict.TryGetValue(key, out raw) || raw == null) return false;
        try
        {
            value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception) { return false; }
    }

    static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        object raw;
        if (!dict.TryGetValue(key, out raw) || raw == null) return false;
        try
        {
            value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
        catch (Exception) { return false; }
    }
}
