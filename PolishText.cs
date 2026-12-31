using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class DiffPiece
{
    public int Kind;                        // -1 removed, 0 unchanged, 1 added
    public string Text = "";
}

// Local text helpers for the polish card. Nothing here is ever sent to a model.
internal static class PolishText
{
    const long MaxCells = 9000000;
    static readonly Regex TokenRegex = new Regex(@"[A-Za-z0-9]+|\s+|[\uD800-\uDBFF][\uDC00-\uDFFF]|.", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex QuoteRegex = new Regex("“([^”\n]{1,60})”|\"([^\"\n]{1,60})\"|「([^」\n]{1,60})」|『([^』\n]{1,60})』", RegexOptions.Compiled);
    static readonly Regex[] ReferenceIn =
    {
        new Regex(@"图\s*[一1](?![0-9])", RegexOptions.Compiled),
        new Regex(@"图\s*[二2](?![0-9])", RegexOptions.Compiled)
    };
    static readonly Regex[] ReferenceOut =
    {
        new Regex(@"图\s*[一1](?![0-9])|第一张|原图|(image|picture|photo|figure|reference)\s*#?\s*(1(?![0-9])|one\b)|first\s+(image|picture|photo|reference)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new Regex(@"图\s*[二2](?![0-9])|第二张|(image|picture|photo|figure|reference)\s*#?\s*(2(?![0-9])|two\b)|second\s+(image|picture|photo|reference)", RegexOptions.Compiled | RegexOptions.IgnoreCase)
    };

    static string Squeeze(string text)
    {
        return Regex.Replace(text ?? "", @"\s+", "");
    }

    public static List<string> MissingKeys(string source, string output)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(output)) return missing;
        string flat = Squeeze(output);
        foreach (Match m in QuoteRegex.Matches(source))
        {
            string inner = "";
            for (int g = 1; g < m.Groups.Count; g++)
                if (m.Groups[g].Success) inner = m.Groups[g].Value.Trim();
            if (inner.Length == 0 || flat.IndexOf(Squeeze(inner), StringComparison.OrdinalIgnoreCase) >= 0) continue;
            string label = "“" + inner + "”";
            if (!missing.Contains(label)) missing.Add(label);
        }
        for (int i = 0; i < ReferenceIn.Length; i++)
            if (ReferenceIn[i].IsMatch(source) && !ReferenceOut[i].IsMatch(output))
                missing.Add(i == 0 ? "图一" : "图二");
        return missing;
    }

    internal static string Review(string source,string text)
    {
        if(String.IsNullOrWhiteSpace(text))return "";
        var notes=new List<string>();
        var missing=MissingKeys(source,text);
        if(missing.Count>0)notes.Add("未找到 "+String.Join("、",missing));
        if(Regex.IsMatch(text,@"</?think>",RegexOptions.IgnoreCase))notes.Add("可能残留推理标签");
        if(Regex.IsMatch(text,@"(?m)^\s*[*# ]*(摄影参数|尺度定位|创作说明|提示词说明)[* ]*[：:]"))notes.Add("含额外说明");
        var seen=new HashSet<string>();
        foreach(var line in text.Split('\n')){
            string paragraph=line.Trim();
            if(paragraph.Length>=10 && !seen.Add(paragraph)){ notes.Add("可能有重复段落");break; }
        }
        if(Regex.IsMatch(text,@"[，、：,;；]\s*$"))notes.Add("结尾可能不完整");
        return notes.Count==0?"":"请核对 · "+String.Join(" · ",notes);
    }

    // Models sometimes restart the draft instead of continuing it. Returns only the text that is really new.
    internal static string FreshPart(string existing, string appended)
    {
        const int least = 6;
        string tail = (existing ?? "").Trim(), head = (appended ?? "").TrimStart();
        // Exact repeats are unambiguous even for a short fragment. Keep short partial overlaps.
        if (tail.Length > 0 && String.Equals(tail, head.TrimEnd(), StringComparison.Ordinal)) return "";
        if (tail.Length < least || head.Length < least) return appended ?? "";
        if (head.StartsWith(tail, StringComparison.Ordinal)) return head.Substring(tail.Length);
        if (tail.StartsWith(head.TrimEnd(), StringComparison.Ordinal)) return "";
        for (int k = Math.Min(tail.Length, head.Length); k >= least; k--)
            if (String.CompareOrdinal(tail, tail.Length - k, head, 0, k) == 0) return head.Substring(k);
        return appended;
    }

    static List<string> Tokens(string text)
    {
        var list = new List<string>();
        foreach (Match m in TokenRegex.Matches((text ?? "").Replace("\r\n", "\n"))) list.Add(m.Value);
        return list;
    }

    static void Add(List<DiffPiece> pieces, int kind, string text)
    {
        if (text.Length == 0) return;
        if (pieces.Count > 0 && pieces[pieces.Count - 1].Kind == kind) pieces[pieces.Count - 1].Text += text;
        else pieces.Add(new DiffPiece { Kind = kind, Text = text });
    }

    static string Slice(List<string> tokens, int from, int to)
    {
        var sb = new StringBuilder();
        for (int i = from; i < to; i++) sb.Append(tokens[i]);
        return sb.ToString();
    }

    public static List<DiffPiece> Diff(string before, string after)
    {
        List<string> a = Tokens(before), b = Tokens(after);
        var pieces = new List<DiffPiece>();
        int head = 0;
        while (head < a.Count && head < b.Count && a[head] == b[head]) head++;
        int endA = a.Count, endB = b.Count;
        while (endA > head && endB > head && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        Add(pieces, 0, Slice(a, 0, head));

        int n = endA - head, m = endB - head;
        if ((long)(n + 1) * (m + 1) > MaxCells)
        {
            Add(pieces, -1, Slice(a, head, endA));
            Add(pieces, 1, Slice(b, head, endB));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[head + i] == b[head + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int x = 0, y = 0;
            while (x < n || y < m)
            {
                if (x < n && y < m && a[head + x] == b[head + y]) { Add(pieces, 0, a[head + x]); x++; y++; }
                else if (x < n && (y == m || lcs[x + 1, y] >= lcs[x, y + 1])) { Add(pieces, -1, a[head + x]); x++; }
                else { Add(pieces, 1, b[head + y]); y++; }
            }
        }
        Add(pieces, 0, Slice(a, endA, a.Count));
        return pieces;
    }
}
