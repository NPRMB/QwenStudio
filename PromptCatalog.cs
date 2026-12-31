using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class PresetSnapshot
{
    public DateTime CapturedUtc;
    public bool FromEmbeddedFallback;
    public Dictionary<int, string> FileNames = new Dictionary<int, string>();
    public Dictionary<int, string> RawTexts = new Dictionary<int, string>(); // normalized \n in memory only, trimmed
    public Dictionary<int, Dictionary<string, string>> SectionMap = new Dictionary<int, Dictionary<string, string>>();
    public Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public List<string> CustomizedFiles = new List<string>();
    public List<string> Errors = new List<string>();

    public bool IsValid
    {
        get { return Errors.Count == 0; }
    }

    public string Read(int id)
    {
        string text;
        if (!RawTexts.TryGetValue(id, out text))
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "{0:D2} 号预设未加载。", id));
        return text;
    }

    public Dictionary<string, string> Sections(int id)
    {
        Dictionary<string, string> map;
        if (SectionMap.TryGetValue(id, out map)) return map;
        string text = Read(id);
        string parseError;
        map = PromptCatalog.ParseSections(id, text, out parseError);
        if (!string.IsNullOrEmpty(parseError))
            throw new InvalidOperationException(parseError);
        SectionMap[id] = map;
        return map;
    }

    public string Part(int id, string section, Dictionary<string, string> vars = null)
    {
        Dictionary<string, string> map = Sections(id);
        string value;
        if (!map.TryGetValue(section, out value))
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "{0} 缺少 [{1}]", id, section));
        if (vars == null || vars.Count == 0) return value;
        return PromptCatalog.ReplaceVariablesSinglePass(value, vars);
    }
}

internal sealed class PresetStatusItem
{
    public int Id;
    public string FileName = "";
    public string UserPath = "";
    public string FactorySha256 = "";
    public string CurrentSha256 = "";
    public bool ExistsOnDisk;
    public bool IsCustomized;
    public string StructuralError = "";
}

internal sealed class ConflictReport
{
    public List<string> StructuralErrors = new List<string>();
    public List<string> CustomizedFiles = new List<string>();
    public List<string> Advisories = new List<string>();
    public List<string> IntentionalPresetNotes = new List<string>();
}

internal sealed class PromptCatalog
{
    public static readonly int[] AllIds = { 4, 5, 6, 7, 9, 10, 11, 12, 13, 14, 15 };
    public static readonly string[] Tiers = { "自动", "温和", "中等", "强烈", "极端" };

    const string ManifestResourceName = "DirectorAssets.preset_manifest.json";

    static readonly Regex SectionSplitRegex = new Regex(@"(?m)^\[([^\]\r\n]+)\][ \t]*$", RegexOptions.Compiled);
    static readonly Regex VariableRegex = new Regex(@"\{([^{}]+)\}", RegexOptions.Compiled);

    static readonly object ManifestLock = new object();
    static Dictionary<string, string> cachedManifest;
    static Dictionary<int, string> cachedIdToFileName;

    public string UserDirectory { get; private set; } // <Home>\Config\DirectorPresets (never touched in ctor!)

    public PromptCatalog(string userDir)
    {
        UserDirectory = (userDir ?? "").Trim();
    }

    static Dictionary<int, string[]> RequiredSectionsMap()
    {
        return new Dictionary<int, string[]>
        {
            { 4, new string[0] },
            { 5, new string[0] },
            { 6, new string[0] },
            { 7, new string[0] },
            { 9, new string[0] },
            { 10, new[] { "中1", "中2", "中3", "中4", "英1", "英2", "英3", "英4" } },
            { 11, new[] { "中文长度", "英文长度", "中", "英", "混", "自动" } },
            { 12, new[] { "工作室", "成稿中", "成稿英", "末尾中", "末尾英", "提案", "当前主题", "最终稿" } },
            { 13, new[] { "中", "英", "固定", "历史" } },
            { 14, new[] { "手动", "自动" } },
            { 15, new[] { "内容强度", "温和", "中等", "强烈", "极端", "无审查词汇库", "使用规则" } }
        };
    }

    static Dictionary<string, string[]> RequiredVariablesFor(int id)
    {
        if (id == 11)
        {
            return new Dictionary<string, string[]>
            {
                { "中", new[] { "长度" } },
                { "英", new[] { "长度" } },
                { "混", new[] { "长度" } },
                { "自动", new[] { "长度" } }
            };
        }
        if (id == 12)
        {
            return new Dictionary<string, string[]>
            {
                { "提案", new[] { "主题" } }
            };
        }
        if (id == 13)
        {
            return new Dictionary<string, string[]>
            {
                { "中", new[] { "风格" } },
                { "英", new[] { "风格" } },
                { "固定", new[] { "锁定" } },
                { "历史", new[] { "首条", "摘录" } }
            };
        }
        return null;
    }

    static void EnsureManifestLoaded()
    {
        if (cachedManifest != null) return;
        lock (ManifestLock)
        {
            if (cachedManifest != null) return;
            Assembly asm = Assembly.GetExecutingAssembly();
            string json;
            using (Stream stream = asm.GetManifestResourceStream(ManifestResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("缺少内嵌资源：" + ManifestResourceName);
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                {
                    json = reader.ReadToEnd();
                }
            }

            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var raw = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (raw == null)
                throw new InvalidOperationException("内嵌预设清单格式无效。");

            var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var idMap = new Dictionary<int, string>();
            foreach (KeyValuePair<string, object> kv in raw)
            {
                string fileName = kv.Key ?? "";
                string sha = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "";
                manifest[fileName] = sha.Trim().ToLowerInvariant();
                if (fileName.Length >= 3 && fileName[2] == '_')
                {
                    int id;
                    if (int.TryParse(fileName.Substring(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out id))
                    {
                        idMap[id] = fileName;
                    }
                }
            }

            cachedManifest = manifest;
            cachedIdToFileName = idMap;
        }
    }

    public static Dictionary<string, string> FactoryManifest()
    {
        EnsureManifestLoaded();
        return new Dictionary<string, string>(cachedManifest, StringComparer.OrdinalIgnoreCase);
    }

    public static string FactoryFileName(int presetId)
    {
        EnsureManifestLoaded();
        string fileName;
        if (!cachedIdToFileName.TryGetValue(presetId, out fileName))
            throw new ArgumentOutOfRangeException("presetId", "未知预设编号：" + presetId.ToString(CultureInfo.InvariantCulture));
        return fileName;
    }

    public static byte[] ReadFactoryBytes(int presetId)
    {
        if (!IsValidPresetId(presetId))
            throw new ArgumentOutOfRangeException("presetId", "未知预设编号：" + presetId.ToString(CultureInfo.InvariantCulture));
        string resName = string.Format(CultureInfo.InvariantCulture, "DirectorPresets.{0:D2}.txt", presetId);
        Assembly asm = Assembly.GetExecutingAssembly();
        using (Stream stream = asm.GetManifestResourceStream(resName))
        {
            if (stream == null)
                throw new InvalidOperationException("缺少内嵌预设资源：" + resName);
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
    }

    static bool IsValidPresetId(int id)
    {
        for (int i = 0; i < AllIds.Length; i++)
        {
            if (AllIds[i] == id) return true;
        }
        return false;
    }

    static string ComputeSha256Hex(byte[] bytes)
    {
        using (var sha = new SHA256Cng())
        {
            byte[] hash = sha.ComputeHash(bytes);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }

    static string DecodeUtf8Tolerant(byte[] rawBytes, out string decodeError)
    {
        decodeError = "";
        if (rawBytes == null || rawBytes.Length == 0) return "";
        int offset = 0;
        if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
            offset = 3;
        try
        {
            var utf8Strict = new UTF8Encoding(false, true);
            return utf8Strict.GetString(rawBytes, offset, rawBytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            decodeError = "文件不是有效的 UTF-8 编码。";
            return "";
        }
    }

    internal static Dictionary<string, string> ParseSections(int id, string normalizedText, out string error)
    {
        error = "";
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] fields = SectionSplitRegex.Split(normalizedText ?? "");
        if (fields.Length < 3 || !string.IsNullOrWhiteSpace(fields[0]))
        {
            error = string.Format(CultureInfo.InvariantCulture, "{0} 首段标题缺失或区段重名", id);
            return map;
        }
        for (int i = 1; i + 1 < fields.Length; i += 2)
        {
            string key = fields[i];
            string val = fields[i + 1].Trim();
            if (map.ContainsKey(key))
            {
                error = string.Format(CultureInfo.InvariantCulture, "{0} 首段标题缺失或区段重名", id);
                return map;
            }
            map[key] = val;
        }
        return map;
    }

    static string[] FindDiskMatches(string dir, int id)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return new string[0];
        string pattern = string.Format(CultureInfo.InvariantCulture, "{0:D2}_*.txt", id);
        return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    static bool HasAnyPresetFiles(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        for (int i = 0; i < AllIds.Length; i++)
        {
            if (FindDiskMatches(dir, AllIds[i]).Length > 0) return true;
        }
        return false;
    }

    static void WriteRawBytesAtomic(string destinationPath, byte[] rawBytes)
    {
        string parent = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        string tmp = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, rawBytes);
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

    public void EnsureUserCopiesProvisioned()
    {
        if (string.IsNullOrWhiteSpace(UserDirectory)) return;
        Directory.CreateDirectory(UserDirectory);
        for (int i = 0; i < AllIds.Length; i++)
        {
            int id = AllIds[i];
            string[] existing = FindDiskMatches(UserDirectory, id);
            if (existing.Length > 0) continue; // Upgrade safety: NEVER overwrite user copies!

            byte[] factoryBytes = ReadFactoryBytes(id);
            string targetPath = Path.Combine(UserDirectory, FactoryFileName(id));
            WriteRawBytesAtomic(targetPath, factoryBytes);
        }
    }

    public PresetSnapshot CaptureSnapshot(bool allowEmbeddedFallback)
    {
        var snap = new PresetSnapshot { CapturedUtc = DateTime.UtcNow };
        Dictionary<string, string> manifest = FactoryManifest();
        Dictionary<int, string[]> schema = RequiredSectionsMap();

        bool useEmbedded = false;
        if (allowEmbeddedFallback)
        {
            if (string.IsNullOrWhiteSpace(UserDirectory) || !Directory.Exists(UserDirectory) || !HasAnyPresetFiles(UserDirectory))
            {
                useEmbedded = true;
            }
        }
        snap.FromEmbeddedFallback = useEmbedded;

        for (int i = 0; i < AllIds.Length; i++)
        {
            int id = AllIds[i];
            try
            {
                string fileName;
                byte[] rawBytes;

                if (useEmbedded)
                {
                    fileName = FactoryFileName(id);
                    rawBytes = ReadFactoryBytes(id);
                }
                else
                {
                    string[] matches = FindDiskMatches(UserDirectory, id);
                    if (matches.Length != 1)
                    {
                        snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0:D2} 预设缺失或重复", id));
                        continue;
                    }
                    string fullPath = matches[0];
                    if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    {
                        snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0:D2} 预设路径包含链接，拒绝读取", id));
                        continue;
                    }
                    fileName = Path.GetFileName(fullPath);
                    rawBytes = File.ReadAllBytes(fullPath);
                }

                // Hash RAW BYTES BEFORE any decoding or newline normalization!
                string rawSha = ComputeSha256Hex(rawBytes);
                snap.Hashes[fileName] = rawSha;
                snap.FileNames[id] = fileName;

                string expectedSha;
                if (!manifest.TryGetValue(fileName, out expectedSha)
                    || !string.Equals(rawSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    snap.CustomizedFiles.Add(fileName);
                }

                string decodeErr;
                string decoded = DecodeUtf8Tolerant(rawBytes, out decodeErr);
                if (!string.IsNullOrEmpty(decodeErr))
                {
                    snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0:D2} {1}", id, decodeErr));
                    continue;
                }

                // Normalize CRLF/CR -> LF in RAM ONLY; never modify file on disk.
                string normalized = decoded.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                snap.RawTexts[id] = normalized;

                if (string.IsNullOrEmpty(normalized))
                {
                    snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0} 为空", id));
                    continue;
                }

                string[] requiredSections = schema[id];
                if (requiredSections.Length == 0) continue;

                string parseError;
                Dictionary<string, string> sections = ParseSections(id, normalized, out parseError);
                if (!string.IsNullOrEmpty(parseError))
                {
                    snap.Errors.Add(parseError);
                    continue;
                }
                snap.SectionMap[id] = sections;

                Dictionary<string, string[]> reqVars = RequiredVariablesFor(id);
                for (int s = 0; s < requiredSections.Length; s++)
                {
                    string secKey = requiredSections[s];
                    string val;
                    if (!sections.TryGetValue(secKey, out val) || string.IsNullOrWhiteSpace(val))
                    {
                        snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0} [{1}] 缺失或空白", id, secKey));
                        continue;
                    }

                    if (reqVars != null)
                    {
                        string[] vars;
                        if (reqVars.TryGetValue(secKey, out vars))
                        {
                            for (int v = 0; v < vars.Length; v++)
                            {
                                if (val.IndexOf("{" + vars[v] + "}", StringComparison.Ordinal) < 0)
                                {
                                    snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0} [{1}] 缺少变量 {2}", id, secKey, vars[v]));
                                }
                            }
                        }
                    }

                    if (id == 11 && (secKey == "中文长度" || secKey == "英文长度"))
                    {
                        string[] lines = val.Split('\n');
                        bool badLines = lines.Length != 4;
                        if (!badLines)
                        {
                            for (int li = 0; li < lines.Length; li++)
                            {
                                if (string.IsNullOrWhiteSpace(lines[li])) { badLines = true; break; }
                            }
                        }
                        if (badLines)
                        {
                            snap.Errors.Add("11 长度表行数错误");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                snap.Errors.Add(string.Format(CultureInfo.InvariantCulture, "{0:D2} 读取失败：{1}", id, ex.Message));
            }
        }

        return snap;
    }

    public static string ReplaceVariablesSinglePass(string template, Dictionary<string, string> vars)
    {
        if (string.IsNullOrEmpty(template) || vars == null || vars.Count == 0)
            return template ?? "";

        return VariableRegex.Replace(template, delegate(Match m)
        {
            string key = m.Groups[1].Value;
            string replacement;
            if (vars.TryGetValue(key, out replacement))
                return replacement ?? "";
            return m.Value;
        });
    }

    public ConflictReport InspectConflicts(PresetSnapshot snap, DirectorMode mode, int creativity, int intensity, string lockedText)
    {
        var report = new ConflictReport();
        if (snap != null)
        {
            if (snap.Errors != null) report.StructuralErrors.AddRange(snap.Errors);
            if (snap.CustomizedFiles != null) report.CustomizedFiles.AddRange(snap.CustomizedFiles);
        }

        // 4 user-confirmed intentional preset wording notes (not corruption!)
        report.IntentionalPresetNotes.Add("09/04 第 10 行：尺度原则中“最大尺度”与具体场景直白描述属原版保留措辞，并非文件损坏。");
        report.IntentionalPresetNotes.Add("09/04 第 15 行：人物与动作中裸露棘轮与手选档位优先级的衔接属原版保留措辞。");
        report.IntentionalPresetNotes.Add("06 第 3 行：图生图专用预设对参考图细节与无审查尺度的表述属原版保留措辞。");
        report.IntentionalPresetNotes.Add("15 第 18 行：原版保留“挡位”用字以维持 11 份定稿 SHA-256 逐字节一致。");

        // Exact V5 validator.py report() static conflict advisories
        if (mode == DirectorMode.FreeChat)
        {
            report.Advisories.Add("自由聊天不加载创作规则。");
            return report;
        }

        if (creativity == 1)
            report.Advisories.Add("忠实档限制新增设定，注意检查主预设的题材默认元素。");
        if (intensity == 0)
            report.Advisories.Add("自动档由模型判断。未明确确认前，不保证多轮一致。");
        if (intensity == 1 || intensity == 2)
            report.Advisories.Add("主预设的固定题材描述和手选档位可能有冲突。");
        if (mode == DirectorMode.ImageToImage)
            report.Advisories.Add("图生图未传入图片，注意检查新增元素与保留范围。");
        if (!string.IsNullOrEmpty(lockedText))
            report.Advisories.Add("本轮明确要求可能与锁定内容冲突，请核对完整请求。");

        return report;
    }

    public PresetStatusItem[] ListStatuses()
    {
        Dictionary<string, string> manifest = FactoryManifest();
        Dictionary<int, string[]> schema = RequiredSectionsMap();
        var items = new PresetStatusItem[AllIds.Length];

        for (int i = 0; i < AllIds.Length; i++)
        {
            int id = AllIds[i];
            string factoryName = FactoryFileName(id);
            string factorySha = manifest[factoryName];
            var item = new PresetStatusItem
            {
                Id = id,
                FileName = factoryName,
                UserPath = string.IsNullOrWhiteSpace(UserDirectory) ? "" : Path.Combine(UserDirectory, factoryName),
                FactorySha256 = factorySha
            };

            string[] matches = FindDiskMatches(UserDirectory, id);
            if (matches.Length == 0)
            {
                item.ExistsOnDisk = false;
                item.IsCustomized = false;
                item.StructuralError = "";
            }
            else if (matches.Length > 1)
            {
                item.ExistsOnDisk = true;
                item.UserPath = matches[0];
                item.FileName = Path.GetFileName(matches[0]);
                item.IsCustomized = true;
                item.StructuralError = string.Format(CultureInfo.InvariantCulture, "{0:D2} 预设存在重复文件（{1} 个）", id, matches.Length);
            }
            else
            {
                string filePath = matches[0];
                item.ExistsOnDisk = true;
                item.UserPath = filePath;
                item.FileName = Path.GetFileName(filePath);
                try
                {
                    byte[] raw = File.ReadAllBytes(filePath);
                    item.CurrentSha256 = ComputeSha256Hex(raw);
                    item.IsCustomized = !string.Equals(item.FileName, factoryName, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(item.CurrentSha256, factorySha, StringComparison.OrdinalIgnoreCase);

                    string decodeErr;
                    string decoded = DecodeUtf8Tolerant(raw, out decodeErr);
                    if (!string.IsNullOrEmpty(decodeErr))
                    {
                        item.StructuralError = decodeErr;
                    }
                    else
                    {
                        string normalized = decoded.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                        if (string.IsNullOrEmpty(normalized))
                        {
                            item.StructuralError = id.ToString(CultureInfo.InvariantCulture) + " 为空";
                        }
                        else if (schema[id].Length > 0)
                        {
                            string parseErr;
                            Dictionary<string, string> map = ParseSections(id, normalized, out parseErr);
                            if (!string.IsNullOrEmpty(parseErr))
                            {
                                item.StructuralError = parseErr;
                            }
                            else
                            {
                                var errs = new List<string>();
                                Dictionary<string, string[]> reqVars = RequiredVariablesFor(id);
                                foreach (string sec in schema[id])
                                {
                                    string val;
                                    if (!map.TryGetValue(sec, out val) || string.IsNullOrWhiteSpace(val))
                                    {
                                        errs.Add("缺少 [" + sec + "]");
                                        continue;
                                    }
                                    if (reqVars != null)
                                    {
                                        string[] vars;
                                        if (reqVars.TryGetValue(sec, out vars))
                                        {
                                            foreach (string v in vars)
                                            {
                                                if (val.IndexOf("{" + v + "}", StringComparison.Ordinal) < 0)
                                                    errs.Add("[" + sec + "] 缺少 {" + v + "}");
                                            }
                                        }
                                    }
                                    if (id == 11 && (sec == "中文长度" || sec == "英文长度") && val.Split('\n').Length != 4)
                                        errs.Add("11 长度表行数错误");
                                }
                                item.StructuralError = string.Join("；", errs);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    item.StructuralError = ex.Message;
                }
            }

            items[i] = item;
        }

        return items;
    }

    public string BuildFactoryDiff(int presetId)
    {
        byte[] factoryBytes = ReadFactoryBytes(presetId);
        string factoryName = FactoryFileName(presetId);
        string factorySha = ComputeSha256Hex(factoryBytes);

        string[] matches = FindDiskMatches(UserDirectory, presetId);
        if (matches.Length == 0)
            return "本地尚未生成用户副本，当前使用内嵌出厂定稿：" + factoryName;
        if (matches.Length > 1)
            return string.Format(CultureInfo.InvariantCulture, "检测到 {0} 个 {1:D2}_*.txt 重复文件，请先清理或恢复出厂版本。", matches.Length, presetId);

        byte[] userBytes = File.ReadAllBytes(matches[0]);
        string userSha = ComputeSha256Hex(userBytes);
        if (string.Equals(factorySha, userSha, StringComparison.OrdinalIgnoreCase))
            return "与出厂定稿完全一致（SHA-256 相同：" + factorySha.Substring(0, 12) + "）。";

        string factoryErr, userErr;
        string factoryText = DecodeUtf8Tolerant(factoryBytes, out factoryErr).Replace("\r\n", "\n").Replace("\r", "\n");
        string userText = DecodeUtf8Tolerant(userBytes, out userErr).Replace("\r\n", "\n").Replace("\r", "\n");
        if (!string.IsNullOrEmpty(userErr))
            return "本地文件解码失败：" + userErr;

        if (string.Equals(factoryText, userText, StringComparison.Ordinal))
            return "正文内容与出厂定稿一致，仅换行符（CRLF/LF）或 UTF-8 BOM 不同。";

        string[] a = factoryText.Split('\n');
        string[] b = userText.Split('\n');
        return FormatLineDiff(factoryName, Path.GetFileName(matches[0]), a, b);
    }

    static string FormatLineDiff(string leftLabel, string rightLabel, string[] a, string[] b)
    {
        int n = a.Length;
        int m = b.Length;
        // Guard against huge user-edited files
        if (n * m > 250000)
        {
            return "--- 出厂定稿：" + leftLabel + " (" + n.ToString(CultureInfo.InvariantCulture) + " 行)\n"
                + "+++ 本地副本：" + rightLabel + " (" + m.ToString(CultureInfo.InvariantCulture) + " 行)\n"
                + "文件行数较多，仅显示摘要：文本内容已修改。";
        }

        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                if (string.Equals(a[i], b[j], StringComparison.Ordinal))
                    lcs[i, j] = lcs[i + 1, j + 1] + 1;
                else
                    lcs[i, j] = lcs[i + 1, j] >= lcs[i, j + 1] ? lcs[i + 1, j] : lcs[i, j + 1];
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("--- 出厂定稿：" + leftLabel);
        sb.AppendLine("+++ 本地副本：" + rightLabel);

        int ia = 0, ib = 0;
        while (ia < n && ib < m)
        {
            if (string.Equals(a[ia], b[ib], StringComparison.Ordinal))
            {
                sb.AppendLine("  " + a[ia]);
                ia++;
                ib++;
            }
            else if (lcs[ia + 1, ib] >= lcs[ia, ib + 1])
            {
                sb.AppendLine("- " + a[ia]);
                ia++;
            }
            else
            {
                sb.AppendLine("+ " + b[ib]);
                ib++;
            }
        }
        while (ia < n)
        {
            sb.AppendLine("- " + a[ia]);
            ia++;
        }
        while (ib < m)
        {
            sb.AppendLine("+ " + b[ib]);
            ib++;
        }
        return sb.ToString().TrimEnd();
    }

    public string BackupAndRestoreFactory(int presetId)
    {
        if (string.IsNullOrWhiteSpace(UserDirectory))
            throw new InvalidOperationException("未配置用户预设目录。");

        Directory.CreateDirectory(UserDirectory);
        byte[] factoryBytes = ReadFactoryBytes(presetId);
        string factoryName = FactoryFileName(presetId);
        string targetPath = Path.Combine(UserDirectory, factoryName);

        string[] existing = FindDiskMatches(UserDirectory, presetId);
        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string primaryBackup = "";

        for (int i = 0; i < existing.Length; i++)
        {
            string src = existing[i];
            string backupPath = src + ".bak-" + timestamp;
            int suffix = 1;
            while (File.Exists(backupPath))
            {
                backupPath = src + ".bak-" + timestamp + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            File.Copy(src, backupPath, false);
            if (string.IsNullOrEmpty(primaryBackup)) primaryBackup = backupPath;

            if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(src);
            }
        }

        WriteRawBytesAtomic(targetPath, factoryBytes);
        return primaryBackup;
    }
}
