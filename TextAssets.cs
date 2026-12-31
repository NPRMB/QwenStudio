using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class TextWeightSpec
{
    public string Dir = "", Name = "", Sha256 = "", Url = "", Role = "";
    public long Bytes;
    public bool Required;
}

internal sealed class TextRuntimePackSpec
{
    public string Name = "", Backend = "", Sha256 = "", Url = "";
}

internal sealed class TextAssetManifest
{
    public string ModelRepo = "", RuntimeBuild = "";
    public TextWeightSpec[] Weights = new TextWeightSpec[0];
    public TextRuntimePackSpec[] RuntimePacks = new TextRuntimePackSpec[0];
}

internal sealed class TextAssetCheckItem
{
    public string Id = "", Label = "", FileName = "", Url = "", ExpectedSha256 = "", FoundPath = "", Status = "", Detail = "";
    public long ExpectedBytes;
    public bool Required;
    public AssetOriginKind Origin;
}

internal sealed class TextEnvironmentScan
{
    public AssetOriginKind Origin;
    public string ModelsRoot = "", RuntimeRoot = "";
    public string Shard1Path = "", Shard2Path = "", RepairLoraPath = "";
    public Dictionary<string, string> BackendExePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public TextAssetCheckItem[] Items = new TextAssetCheckItem[0];
    public long NeedDownloadBytes, ReusedBytes, EstimatedNewDiskBytes;
    public bool WeightsReady, RepairReady, AnyRuntimeReady;
    public string PairingWarning = "";      // T07: non-empty if shard1/shard2 missing or in different directories!
}

internal static partial class TextAssets
{
    const string ManifestResourceName = "DirectorAssets.assets-qwen4.json";
    const string DataOwnerFile = ".qwen-data-v3";
    const string DataOwnerValue = "QwenDesk portable engine 3";
    const long MinFreeExtractBytes = 4L * 1024 * 1024 * 1024;
    const long EstimatedRuntimeZipBytes = 1200L * 1024 * 1024;
    const long EstimatedRuntimeExtractBytes = 900L * 1024 * 1024;

    static readonly string[] PartialSuffixes = { ".part", ".crdownload", ".tmp", ".downloading", ".partial" };
    static readonly string[] RuntimeBackends = { "cuda", "vulkan", "cpu" };

    static readonly object ManifestLock = new object();
    static TextAssetManifest cachedManifest;

    static readonly object HashCacheLock = new object();
    static readonly Dictionary<string, string> HashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static TextAssetManifest LoadManifest()
    {
        if (cachedManifest != null) return CloneManifest(cachedManifest);
        lock (ManifestLock)
        {
            if (cachedManifest == null)
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string json;
                using (Stream stream = asm.GetManifestResourceStream(ManifestResourceName))
                {
                    if (stream == null)
                        throw new InvalidOperationException("缺少内嵌文字模型资源清单：" + ManifestResourceName);
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                    {
                        json = reader.ReadToEnd();
                    }
                }

                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null)
                    throw new InvalidOperationException("文字模型资源清单 JSON 格式无效。");

                var manifest = new TextAssetManifest
                {
                    ModelRepo = ReadString(root, "model", ""),
                    RuntimeBuild = ReadString(root, "runtimeBuild", "")
                };

                var weights = new List<TextWeightSpec>();
                object weightsObj;
                if (root.TryGetValue("weights", out weightsObj))
                {
                    var arr = weightsObj as object[];
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Length; i++)
                        {
                            var w = arr[i] as Dictionary<string, object>;
                            if (w == null) continue;
                            weights.Add(new TextWeightSpec
                            {
                                Dir = ReadString(w, "dir", ""),
                                Name = ReadString(w, "name", ""),
                                Bytes = ReadLong(w, "bytes", 0L),
                                Sha256 = NormalizeSha256(ReadString(w, "sha256", "")),
                                Url = ReadString(w, "url", ""),
                                Role = ReadString(w, "role", ""),
                                Required = ReadBool(w, "required", false)
                            });
                        }
                    }
                }
                manifest.Weights = weights.ToArray();

                var packs = new List<TextRuntimePackSpec>();
                object rtObj;
                if (root.TryGetValue("runtime", out rtObj))
                {
                    var arr = rtObj as object[];
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Length; i++)
                        {
                            var r = arr[i] as Dictionary<string, object>;
                            if (r == null) continue;
                            string name = ReadString(r, "name", "");
                            string url = ReadString(r, "browser_download_url", "");
                            if (string.IsNullOrEmpty(url)) url = ReadString(r, "url", "");
                            string digest = ReadString(r, "digest", "");
                            if (string.IsNullOrEmpty(digest)) digest = ReadString(r, "sha256", "");
                            packs.Add(new TextRuntimePackSpec
                            {
                                Name = name,
                                Backend = InferBackendFromPackName(name),
                                Sha256 = NormalizeSha256(digest),
                                Url = url
                            });
                        }
                    }
                }
                manifest.RuntimePacks = packs.ToArray();

                cachedManifest = manifest;
            }
            return CloneManifest(cachedManifest);
        }
    }

    static TextAssetManifest CloneManifest(TextAssetManifest src)
    {
        var copy = new TextAssetManifest
        {
            ModelRepo = src.ModelRepo,
            RuntimeBuild = src.RuntimeBuild,
            Weights = new TextWeightSpec[src.Weights.Length],
            RuntimePacks = new TextRuntimePackSpec[src.RuntimePacks.Length]
        };
        for (int i = 0; i < src.Weights.Length; i++)
        {
            TextWeightSpec w = src.Weights[i];
            copy.Weights[i] = new TextWeightSpec
            {
                Dir = w.Dir,
                Name = w.Name,
                Bytes = w.Bytes,
                Sha256 = w.Sha256,
                Url = w.Url,
                Role = w.Role,
                Required = w.Required
            };
        }
        for (int i = 0; i < src.RuntimePacks.Length; i++)
        {
            TextRuntimePackSpec r = src.RuntimePacks[i];
            copy.RuntimePacks[i] = new TextRuntimePackSpec
            {
                Name = r.Name,
                Backend = r.Backend,
                Sha256 = r.Sha256,
                Url = r.Url
            };
        }
        return copy;
    }

    static string InferBackendFromPackName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        if (name.StartsWith("cudart-", StringComparison.OrdinalIgnoreCase)) return "cudart";
        if (name.IndexOf("-cuda-", StringComparison.OrdinalIgnoreCase) >= 0) return "cuda";
        if (name.IndexOf("-vulkan-", StringComparison.OrdinalIgnoreCase) >= 0) return "vulkan";
        if (name.IndexOf("-cpu-", StringComparison.OrdinalIgnoreCase) >= 0) return "cpu";
        return "";
    }

    static string NormalizeSha256(string digest)
    {
        string s = (digest ?? "").Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(7).Trim();
        return s.ToLowerInvariant();
    }

    public static TextWeightSpec FindWeightByRole(TextAssetManifest manifest, string role)
    {
        if (manifest == null || manifest.Weights == null || string.IsNullOrEmpty(role))
            return null;
        for (int i = 0; i < manifest.Weights.Length; i++)
        {
            TextWeightSpec w = manifest.Weights[i];
            if (w != null && string.Equals(w.Role, role, StringComparison.OrdinalIgnoreCase))
                return w;
        }
        return null;
    }

    public static string[] DefaultProbeRoots(
        string studioHome,
        string downloadsDir,
        string configuredModelsRoot,
        string configuredRuntimeRoot)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddRoot(roots, seen, configuredModelsRoot);
        AddRoot(roots, seen, configuredRuntimeRoot);

        if (!string.IsNullOrWhiteSpace(studioHome))
        {
            AddRoot(roots, seen, Path.Combine(studioHome, "TextEngine"));
        }

        AddRoot(roots, seen, downloadsDir);

        string userDownloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        AddRoot(roots, seen, userDownloads);

        string[] fixedDrives = LocalDisks.FixedRoots(studioHome ?? "");
        for (int i = 0; i < fixedDrives.Length; i++)
        {
            string drive = fixedDrives[i];
            AddRoot(roots, seen, Path.Combine(drive, "Qwen-LLM-Lab"));
            AddRoot(roots, seen, Path.Combine(drive, @"QwenStudioData\TextEngine"));
            AddRoot(roots, seen, Path.Combine(drive, @"AI\Qwen-LLM-Lab"));
            AddRoot(roots, seen, Path.Combine(drive, "models"));
        }

        return roots.ToArray();
    }

    static void AddRoot(List<string> list, HashSet<string> seen, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string trimmed = path.Trim();
            if (!LocalDisks.Local(trimmed)) return;
            string full = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
            if (full.Length == 2 && full[1] == ':') full += "\\";
            if (!Directory.Exists(full)) return;
            if (!LocalDisks.Ordinary(full)) return;
            if (seen.Add(full)) list.Add(full);
        }
        catch (Exception ex)
        {
            if (!LocalDisks.FileError(ex)) throw;
        }
    }

    static List<string> ExpandWeightDirs(IEnumerable<string> roots)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in roots)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            AddRoot(dirs, seen, r);
            AddRoot(dirs, seen, Path.Combine(r, "Qwen4"));
            AddRoot(dirs, seen, Path.Combine(r, "models"));
            AddRoot(dirs, seen, Path.Combine(r, @"models\Qwen4"));
            AddRoot(dirs, seen, Path.Combine(r, @"TextEngine\models\Qwen4"));
            AddRoot(dirs, seen, Path.Combine(r, @"TextEngine\Qwen4"));
        }
        return dirs;
    }

    static List<string> ExpandRuntimeRoots(IEnumerable<string> roots)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in roots)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            AddRoot(dirs, seen, r);
            AddRoot(dirs, seen, Path.Combine(r, "runtime"));
            AddRoot(dirs, seen, Path.Combine(r, @"TextEngine\runtime"));
        }
        return dirs;
    }

    public static TextEnvironmentScan ProbeQuick(
        string studioHome,
        string downloadsDir,
        string configuredModelsRoot,
        string configuredRuntimeRoot)
    {
        return ScanInternal(
            studioHome,
            downloadsDir,
            configuredModelsRoot,
            configuredRuntimeRoot,
            false,
            null,
            CancellationToken.None);
    }

    public static TextEnvironmentScan VerifyFull(
        string studioHome,
        string downloadsDir,
        string configuredModelsRoot,
        string configuredRuntimeRoot,
        Action<string, int> progress,
        CancellationToken token)
    {
        return ScanInternal(
            studioHome,
            downloadsDir,
            configuredModelsRoot,
            configuredRuntimeRoot,
            true,
            progress,
            token);
    }

    static TextEnvironmentScan ScanInternal(
        string studioHome,
        string downloadsDir,
        string configuredModelsRoot,
        string configuredRuntimeRoot,
        bool verifySha256,
        Action<string, int> progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TextAssetManifest manifest = LoadManifest();
        var scan = new TextEnvironmentScan();

        string appOwnedRoot = string.IsNullOrWhiteSpace(studioHome)
            ? ""
            : SafeFullPath(Path.Combine(studioHome, "TextEngine"));

        // Determine scoped candidate roots:
        // If caller passed an explicit configured root (e.g. user folder or isolated T06/T07 test dir),
        // stay strictly scoped to explicit/home/downloads roots and NEVER leak unrelated global drives!
        var weightBaseRoots = new List<string>();
        var weightSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(configuredModelsRoot))
        {
            AddRoot(weightBaseRoots, weightSeen, configuredModelsRoot);
            if (!string.IsNullOrWhiteSpace(appOwnedRoot)) AddRoot(weightBaseRoots, weightSeen, appOwnedRoot);
            AddRoot(weightBaseRoots, weightSeen, downloadsDir);
        }
        else
        {
            string[] defRoots = DefaultProbeRoots(studioHome, downloadsDir, "", configuredRuntimeRoot);
            for (int i = 0; i < defRoots.Length; i++) AddRoot(weightBaseRoots, weightSeen, defRoots[i]);
        }

        var runtimeBaseRoots = new List<string>();
        var runtimeSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(configuredRuntimeRoot))
        {
            AddRoot(runtimeBaseRoots, runtimeSeen, configuredRuntimeRoot);
            if (!string.IsNullOrWhiteSpace(appOwnedRoot)) AddRoot(runtimeBaseRoots, runtimeSeen, appOwnedRoot);
            AddRoot(runtimeBaseRoots, runtimeSeen, downloadsDir);
        }
        else if (!string.IsNullOrWhiteSpace(configuredModelsRoot))
        {
            AddRoot(runtimeBaseRoots, runtimeSeen, configuredModelsRoot);
            string parent = SafeParent(configuredModelsRoot);
            if (!string.IsNullOrEmpty(parent)) AddRoot(runtimeBaseRoots, runtimeSeen, parent);
            if (!string.IsNullOrWhiteSpace(appOwnedRoot)) AddRoot(runtimeBaseRoots, runtimeSeen, appOwnedRoot);
            AddRoot(runtimeBaseRoots, runtimeSeen, downloadsDir);
        }
        else
        {
            string[] defRoots = DefaultProbeRoots(studioHome, downloadsDir, "", "");
            for (int i = 0; i < defRoots.Length; i++) AddRoot(runtimeBaseRoots, runtimeSeen, defRoots[i]);
        }

        List<string> weightDirs = ExpandWeightDirs(weightBaseRoots);
        List<string> runtimeDirs = ExpandRuntimeRoots(runtimeBaseRoots);

        TextWeightSpec shard1Spec = FindWeightByRole(manifest, "shard1");
        TextWeightSpec shard2Spec = FindWeightByRole(manifest, "shard2");
        TextWeightSpec repairSpec = FindWeightByRole(manifest, "repair");

        // Prefer a single directory that contains BOTH shard1 and shard2 paired together!
        string preferredPairedDir = FindPairedShardDir(weightDirs, shard1Spec, shard2Spec);
        if (!string.IsNullOrEmpty(preferredPairedDir))
        {
            weightDirs.RemoveAll(d => string.Equals(d, preferredPairedDir, StringComparison.OrdinalIgnoreCase));
            weightDirs.Insert(0, preferredPairedDir);
        }

        var items = new List<TextAssetCheckItem>();

        bool shard1Ok = false;
        bool shard2Ok = false;
        bool repairOk = false;

        if (shard1Spec != null)
        {
            TextAssetCheckItem item1 = EvaluateWeight(shard1Spec, "Qwen4 分片 1/2（必需）", weightDirs, appOwnedRoot, verifySha256, progress, token);
            items.Add(item1);
            if (IsReadyStatus(item1.Status))
            {
                scan.Shard1Path = item1.FoundPath;
                shard1Ok = true;
                scan.ReusedBytes += shard1Spec.Bytes;
            }
            else
            {
                scan.NeedDownloadBytes += shard1Spec.Bytes;
                scan.EstimatedNewDiskBytes += shard1Spec.Bytes;
            }
        }

        if (shard2Spec != null)
        {
            // If shard1 was already validated in a directory, check that same directory FIRST for shard2.
            List<string> shard2Dirs = weightDirs;
            if (!string.IsNullOrEmpty(scan.Shard1Path))
            {
                string s1Dir = Path.GetDirectoryName(scan.Shard1Path);
                shard2Dirs = new List<string>(weightDirs);
                shard2Dirs.RemoveAll(d => string.Equals(d, s1Dir, StringComparison.OrdinalIgnoreCase));
                shard2Dirs.Insert(0, s1Dir);
            }

            TextAssetCheckItem item2 = EvaluateWeight(shard2Spec, "Qwen4 分片 2/2（必需）", shard2Dirs, appOwnedRoot, verifySha256, progress, token);
            items.Add(item2);
            if (IsReadyStatus(item2.Status))
            {
                scan.Shard2Path = item2.FoundPath;
                shard2Ok = true;
                scan.ReusedBytes += shard2Spec.Bytes;
            }
            else
            {
                scan.NeedDownloadBytes += shard2Spec.Bytes;
                scan.EstimatedNewDiskBytes += shard2Spec.Bytes;
            }
        }

        if (repairSpec != null)
        {
            List<string> repairDirs = weightDirs;
            if (!string.IsNullOrEmpty(scan.Shard1Path))
            {
                string s1Dir = Path.GetDirectoryName(scan.Shard1Path);
                repairDirs = new List<string>(weightDirs);
                repairDirs.RemoveAll(d => string.Equals(d, s1Dir, StringComparison.OrdinalIgnoreCase));
                repairDirs.Insert(0, s1Dir);
            }

            TextAssetCheckItem itemRepair = EvaluateWeight(repairSpec, "Qwen4 Repair LoRA（推荐）", repairDirs, appOwnedRoot, verifySha256, progress, token);
            items.Add(itemRepair);
            if (IsReadyStatus(itemRepair.Status))
            {
                scan.RepairLoraPath = itemRepair.FoundPath;
                repairOk = true;
                scan.ReusedBytes += repairSpec.Bytes;
            }
            else
            {
                scan.NeedDownloadBytes += repairSpec.Bytes;
                scan.EstimatedNewDiskBytes += repairSpec.Bytes;
            }
        }

        // T07 strict same-directory shard pairing invariant!
        bool sameDir = false;
        if (shard1Ok && shard2Ok && !string.IsNullOrEmpty(scan.Shard1Path) && !string.IsNullOrEmpty(scan.Shard2Path))
        {
            string dir1 = SafeFullPath(Path.GetDirectoryName(scan.Shard1Path));
            string dir2 = SafeFullPath(Path.GetDirectoryName(scan.Shard2Path));
            sameDir = string.Equals(dir1, dir2, StringComparison.OrdinalIgnoreCase);
            if (sameDir)
            {
                scan.ModelsRoot = dir1;
            }
        }

        scan.WeightsReady = shard1Ok && shard2Ok && sameDir;
        scan.RepairReady = repairOk;

        if (!shard1Ok && !shard2Ok)
        {
            scan.PairingWarning = "未找到完整的 Qwen4 双分片权重（需同时包含 shard1 与 shard2 并放在同一目录）。";
        }
        else if (!shard1Ok || !shard2Ok)
        {
            scan.PairingWarning = "仅检测到单个 Qwen4 分片。两个分片必须同时完整存在于同一目录，不能单分片加载或拼接。";
        }
        else if (!sameDir)
        {
            scan.PairingWarning = "Qwen4 的两个分片位于不同目录。请将两个分片移动到同一目录中（严禁拼接或单分片加载）。";
        }
        else
        {
            scan.PairingWarning = "";
        }

        // Discover extracted llama-server.exe backends
        DiscoverExtractedBackends(runtimeDirs, scan, verifySha256, progress, token);
        scan.AnyRuntimeReady = scan.BackendExePaths.Count > 0;

        // Check runtime packs (extracted readiness or ZIP presence/verification)
        var zipSearchDirs = new List<string>();
        var zipSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddRoot(zipSearchDirs, zipSeen, downloadsDir);
        foreach (string r in runtimeBaseRoots) AddRoot(zipSearchDirs, zipSeen, r);

        bool anyLocalRuntimeZip = false;
        for (int i = 0; i < manifest.RuntimePacks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            TextRuntimePackSpec pack = manifest.RuntimePacks[i];
            TextAssetCheckItem rtItem = EvaluateRuntimePack(pack, scan, zipSearchDirs, appOwnedRoot, verifySha256, progress, token);
            items.Add(rtItem);
            if (rtItem.Status == "local") anyLocalRuntimeZip = true;
        }

        if (!scan.AnyRuntimeReady)
        {
            if (anyLocalRuntimeZip)
            {
                scan.EstimatedNewDiskBytes += EstimatedRuntimeExtractBytes;
            }
            else
            {
                scan.NeedDownloadBytes += EstimatedRuntimeZipBytes;
                scan.EstimatedNewDiskBytes += EstimatedRuntimeZipBytes + EstimatedRuntimeExtractBytes;
            }
        }

        scan.Items = items.ToArray();
        scan.Origin = DetermineOverallOrigin(scan, appOwnedRoot);
        return scan;
    }

    static string FindPairedShardDir(List<string> dirs, TextWeightSpec shard1, TextWeightSpec shard2)
    {
        if (shard1 == null || shard2 == null) return "";
        for (int i = 0; i < dirs.Count; i++)
        {
            string dir = dirs[i];
            string p1 = Path.Combine(dir, shard1.Name);
            string p2 = Path.Combine(dir, shard2.Name);
            if (IsPlainCandidateFile(p1) && IsPlainCandidateFile(p2))
            {
                try
                {
                    if (new FileInfo(p1).Length == shard1.Bytes && new FileInfo(p2).Length == shard2.Bytes)
                        return dir;
                }
                catch (Exception ex)
                {
                    if (!LocalDisks.FileError(ex)) throw;
                }
            }
        }
        return "";
    }

    static TextAssetCheckItem EvaluateWeight(
        TextWeightSpec spec,
        string label,
        List<string> candidateDirs,
        string appOwnedRoot,
        bool verifySha256,
        Action<string, int> progress,
        CancellationToken token)
    {
        var item = new TextAssetCheckItem
        {
            Id = spec.Role,
            Label = label,
            FileName = spec.Name,
            Url = spec.Url,
            ExpectedSha256 = spec.Sha256,
            ExpectedBytes = spec.Bytes,
            Required = spec.Required,
            Status = "missing",
            Detail = "未找到文件",
            Origin = AssetOriginKind.None
        };

        string firstInvalidPath = "";
        string firstInvalidDetail = "";

        for (int i = 0; i < candidateDirs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string candidate = Path.Combine(candidateDirs[i], spec.Name);
            if (HasPartialSuffix(candidate)) continue;
            if (!File.Exists(candidate)) continue;

            if (!LocalDisks.Ordinary(candidate))
            {
                if (string.IsNullOrEmpty(firstInvalidPath))
                {
                    firstInvalidPath = candidate;
                    firstInvalidDetail = "文件路径包含重定向或链接，已跳过。";
                }
                continue;
            }

            AssetOriginKind origin = ClassifyPathOrigin(candidate, appOwnedRoot);
            long len;
            try
            {
                len = new FileInfo(candidate).Length;
            }
            catch (Exception ex)
            {
                if (!LocalDisks.FileError(ex)) throw;
                if (string.IsNullOrEmpty(firstInvalidPath))
                {
                    firstInvalidPath = candidate;
                    firstInvalidDetail = "文件被占用或无法读取。";
                }
                continue;
            }

            if (spec.Bytes > 0 && len != spec.Bytes)
            {
                if (string.IsNullOrEmpty(firstInvalidPath))
                {
                    firstInvalidPath = candidate;
                    firstInvalidDetail = string.Format(
                        CultureInfo.InvariantCulture,
                        "文件大小不匹配（当前 {0:N0} 字节，预期 {1:N0} 字节，原文件未删除）。",
                        len,
                        spec.Bytes);
                }
                continue;
            }

            if (verifySha256)
            {
                string err;
                if (VerifySingleFileSha256(candidate, spec.Bytes, spec.Sha256, false, progress, token, out err))
                {
                    item.FoundPath = candidate;
                    item.Origin = origin;
                    item.Status = origin == AssetOriginKind.AppOwned ? "installed" : "reusable";
                    item.Detail = origin == AssetOriginKind.External ? "已就地复用（SHA-256 一致，零复制）" : "SHA-256 校验通过";
                    return item;
                }
                else
                {
                    // T06: NEVER delete user file on hash mismatch!
                    if (string.IsNullOrEmpty(firstInvalidPath))
                    {
                        firstInvalidPath = candidate;
                        firstInvalidDetail = err;
                    }
                    continue;
                }
            }
            else
            {
                // Quick metadata probe: check if already verified in cache
                bool cachedMatch = TryCheckCachedHash(candidate, spec.Sha256);
                item.FoundPath = candidate;
                item.Origin = origin;
                item.Status = origin == AssetOriginKind.AppOwned ? "installed" : "reusable";
                item.Detail = cachedMatch
                    ? (origin == AssetOriginKind.External ? "已就地复用（SHA-256 已校验）" : "SHA-256 已校验")
                    : (origin == AssetOriginKind.External ? "已检测到外部文件（启动前将核对 SHA-256）" : "已找到文件（大小一致）");
                return item;
            }
        }

        if (!string.IsNullOrEmpty(firstInvalidPath))
        {
            item.FoundPath = firstInvalidPath;
            item.Origin = ClassifyPathOrigin(firstInvalidPath, appOwnedRoot);
            item.Status = "invalid";
            item.Detail = firstInvalidDetail;
        }

        return item;
    }

    static void DiscoverExtractedBackends(List<string> runtimeDirs, TextEnvironmentScan scan, bool full, Action<string,int> progress, CancellationToken token)
    {
        for (int i = 0; i < runtimeDirs.Count; i++)
        {
            string root = runtimeDirs[i];
            string leaf = Path.GetFileName(root.TrimEnd('\\', '/'));

            // Direct backend directory (e.g. user picked ...\runtime\cuda)
            if (IsBackendName(leaf))
            {
                string directExe = Path.Combine(root, "llama-server.exe");
                if (!scan.BackendExePaths.ContainsKey(leaf) && RuntimeMatches(directExe,leaf,full,progress,token))
                {
                    scan.BackendExePaths[leaf.ToLowerInvariant()] = directExe;
                    if (string.IsNullOrEmpty(scan.RuntimeRoot))
                    {
                        string parent = SafeParent(root);
                        scan.RuntimeRoot = string.IsNullOrEmpty(parent) ? root : parent;
                    }
                }
            }

            // Standard layout: <root>\cuda\llama-server.exe, <root>\vulkan\llama-server.exe, <root>\cpu\llama-server.exe
            for (int b = 0; b < RuntimeBackends.Length; b++)
            {
                string backend = RuntimeBackends[b];
                if (scan.BackendExePaths.ContainsKey(backend)) continue;
                string exe = Path.Combine(root, backend, "llama-server.exe");
                if (RuntimeMatches(exe,backend,full,progress,token))
                {
                    scan.BackendExePaths[backend] = exe;
                    if (string.IsNullOrEmpty(scan.RuntimeRoot))
                        scan.RuntimeRoot = root;
                }
            }
        }
    }

    static TextAssetCheckItem EvaluateRuntimePack(
        TextRuntimePackSpec pack,
        TextEnvironmentScan scan,
        List<string> zipSearchDirs,
        string appOwnedRoot,
        bool verifySha256,
        Action<string, int> progress,
        CancellationToken token)
    {
        string label = RuntimePackLabel(pack);
        var item = new TextAssetCheckItem
        {
            Id = "rt-" + pack.Backend,
            Label = label,
            FileName = pack.Name,
            Url = pack.Url,
            ExpectedSha256 = pack.Sha256,
            ExpectedBytes = 0L,
            Required = false,
            Status = "missing",
            Detail = "未找到",
            Origin = AssetOriginKind.None
        };

        if (pack.Backend == "cudart")
        {
            string cudaExe;
            if (scan.BackendExePaths.TryGetValue("cuda", out cudaExe))
            {
                string cudaDir = Path.GetDirectoryName(cudaExe);
                string cudart = Path.Combine(cudaDir, "cudart64_12.dll");
                string cublas = Path.Combine(cudaDir, "cublas64_12.dll");
                if (IsPlainCandidateFile(cudart) && IsPlainCandidateFile(cublas))
                {
                    AssetOriginKind origin = ClassifyPathOrigin(cudart, appOwnedRoot);
                    item.FoundPath = cudart;
                    item.Origin = origin;
                    item.Status = origin == AssetOriginKind.AppOwned ? "installed" : "reusable";
                    item.Detail = "CUDA 12.4 运行库已就绪";
                    return item;
                }
            }
        }
        else if (!string.IsNullOrEmpty(pack.Backend))
        {
            string exePath;
            if (scan.BackendExePaths.TryGetValue(pack.Backend, out exePath))
            {
                AssetOriginKind origin = ClassifyPathOrigin(exePath, appOwnedRoot);
                item.FoundPath = exePath;
                item.Origin = origin;
                item.Status = origin == AssetOriginKind.AppOwned ? "installed" : "reusable";
                item.Detail = verifySha256 ? "运行程序与依赖 SHA-256 符合 b13810 基线" : "已发现 b13810 组件，启动前核对 SHA-256";
                return item;
            }
        }

        // Fall back to searching for the official ZIP archive
        for (int i = 0; i < zipSearchDirs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string candidate = Path.Combine(zipSearchDirs[i], pack.Name);
            if (HasPartialSuffix(candidate) || !IsPlainCandidateFile(candidate)) continue;

            if (verifySha256)
            {
                string err;
                if (VerifySingleFileSha256(candidate, 0L, pack.Sha256, true, progress, token, out err))
                {
                    item.FoundPath = candidate;
                    item.Origin = ClassifyPathOrigin(candidate, appOwnedRoot);
                    item.Status = "local";
                    item.Detail = "压缩包 SHA-256 一致（可解压部署）";
                    return item;
                }
                else
                {
                    item.FoundPath = candidate;
                    item.Origin = ClassifyPathOrigin(candidate, appOwnedRoot);
                    item.Status = "invalid";
                    item.Detail = err;
                    return item;
                }
            }
            else
            {
                item.FoundPath = candidate;
                item.Origin = ClassifyPathOrigin(candidate, appOwnedRoot);
                item.Status = "local";
                item.Detail = "已找到压缩包（校验后可解压）";
                return item;
            }
        }

        return item;
    }

    static string RuntimePackLabel(TextRuntimePackSpec pack)
    {
        switch (pack.Backend)
        {
            case "cuda": return "llama.cpp b13810 · CUDA 12.4";
            case "cudart": return "CUDA 12.4 运行库（cudart）";
            case "vulkan": return "llama.cpp b13810 · Vulkan";
            case "cpu": return "llama.cpp b13810 · CPU";
            default: return pack.Name;
        }
    }

    public static bool VerifySingleFileSha256(
        string path,
        long expectedBytes,
        string expectedSha256,
        bool useCache,
        Action<string, int> progress,
        CancellationToken token,
        out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "文件路径为空。";
            return false;
        }
        if (HasPartialSuffix(path))
        {
            error = "检测到未下载完成的临时文件，已跳过。";
            return false;
        }
        if (!LocalDisks.Ordinary(path))
        {
            error = "路径无效或包含目录链接/符号链接。";
            return false;
        }
        if (!File.Exists(path))
        {
            error = "文件不存在。";
            return false;
        }

        string expected = NormalizeSha256(expectedSha256);

        try
        {
            string fullPath = Path.GetFullPath(path);
            string fileName = Path.GetFileName(fullPath);

            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
            {
                if (expectedBytes > 0 && fs.Length != expectedBytes)
                {
                    error = string.Format(
                        CultureInfo.InvariantCulture,
                        "文件大小不匹配（当前 {0:N0} 字节，预期 {1:N0} 字节，原文件未删除）。",
                        fs.Length,
                        expectedBytes);
                    return false;
                }

                string stampBefore = ResourceIndex.Stamp(fs);
                string cacheKey = !string.IsNullOrEmpty(stampBefore) ? (fullPath + "|" + stampBefore) : null;

                if (useCache && cacheKey != null)
                {
                    string cachedDigest;
                    lock (HashCacheLock)
                    {
                        if (HashCache.TryGetValue(cacheKey, out cachedDigest))
                        {
                            if (string.IsNullOrEmpty(expected) || string.Equals(cachedDigest, expected, StringComparison.OrdinalIgnoreCase))
                                return true;
                            error = "SHA-256 与清单不匹配（原文件已保留，未删除）。";
                            return false;
                        }
                    }
                }
                if (useCache && cacheKey != null && ValidReceipt(cacheKey, expected, false)) return true;

                string computed;
                using (var sha = new SHA256Cng())
                {
                    var buffer = new byte[2 * 1024 * 1024];
                    int read;
                    int lastPct = -1;
                    long totalLen = Math.Max(1L, fs.Length);
                    while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        if (progress != null)
                        {
                            int pct = (int)((fs.Position * 100L) / totalLen);
                            if (pct != lastPct)
                            {
                                progress("校验 " + fileName, pct);
                                lastPct = pct;
                            }
                        }
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    computed = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }

                string stampAfter = ResourceIndex.Stamp(fs);
                if (!string.IsNullOrEmpty(stampBefore) && !string.Equals(stampBefore, stampAfter, StringComparison.Ordinal))
                {
                    error = "校验期间文件发生变动，请等待下载完成后重试。";
                    return false;
                }

                if (cacheKey != null)
                {
                    lock (HashCacheLock)
                    {
                        if (HashCache.Count >= 256) HashCache.Clear();
                        HashCache[cacheKey] = computed;
                    }
                }

                if (!string.IsNullOrEmpty(expected) && !string.Equals(computed, expected, StringComparison.OrdinalIgnoreCase))
                {
                    error = "SHA-256 校验失败，文件损坏或与清单版本不符（原文件已保留，未删除）。";
                    return false;
                }

                if (cacheKey != null && computed.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    ValidReceipt(cacheKey, expected, true);
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!LocalDisks.FileError(ex)) throw;
            error = "文件被占用或无权读取：" + ex.Message;
            return false;
        }
    }

    static bool TryCheckCachedHash(string path, string expectedSha256)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            string stamp = ResourceIndex.Stamp(fullPath);
            if (string.IsNullOrEmpty(stamp)) return false;
            string cacheKey = fullPath + "|" + stamp;
            string cached;
            lock (HashCacheLock)
            {
                if (!HashCache.TryGetValue(cacheKey, out cached)) return false;
            }
            return string.Equals(cached, NormalizeSha256(expectedSha256), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void ClearHashCache()
    {
        lock (HashCacheLock)
        {
            HashCache.Clear();
        }
    }

    public static void ExtractRuntimePackIfNeeded(
        string zipPath,
        TextRuntimePackSpec spec,
        string targetRuntimeDir,
        Action<string, int> progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(zipPath)) throw new ArgumentException("压缩包路径不能为空。", "zipPath");
        if (spec == null) throw new ArgumentNullException("spec");
        if (string.IsNullOrWhiteSpace(targetRuntimeDir)) throw new ArgumentException("目标运行目录不能为空。", "targetRuntimeDir");

        string backend = (spec.Backend ?? "").Trim().ToLowerInvariant();
        if (backend != "cuda" && backend != "cudart" && backend != "vulkan" && backend != "cpu")
            throw new ArgumentException("未知的运行包后端类型：" + spec.Backend, "spec");

        string subFolder = backend == "cudart" ? "cuda" : backend;
        string fullRuntimeDir = Path.GetFullPath(targetRuntimeDir).TrimEnd('\\', '/');
        string destDir = Path.Combine(fullRuntimeDir, subFolder);

        // Validate even if a previous extraction exists. A selected bad archive must be reported.

        // Verify ZIP integrity BEFORE extracting!
        string hashErr;
        if (!VerifySingleFileSha256(zipPath, 0L, spec.Sha256, true, progress, token, out hashErr))
            throw new IOException("运行包校验失败：" + hashErr);

        // Low-space guard: require >= 4 GB free on target drive
        if (backend != "cudart" && IsRuntimeTargetAlreadyPopulated(destDir, backend)) return;
        string volumeRoot = Path.GetPathRoot(fullRuntimeDir);
        if (string.IsNullOrEmpty(volumeRoot))
            throw new IOException("无法识别目标磁盘：" + fullRuntimeDir);
        var drive = new DriveInfo(volumeRoot);
        if (!drive.IsReady || drive.AvailableFreeSpace < MinFreeExtractBytes)
            throw new IOException("目标磁盘可用空间不足 4 GB，无法安全解压运行环境。");

        EnsureNoReparseAncestors(destDir);
        EnsureTextEngineOwnershipMarker(fullRuntimeDir);
        Directory.CreateDirectory(destDir);

        string destPrefix = Path.GetFullPath(destDir).TrimEnd('\\', '/') + "\\";

        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            List<ZipArchiveEntry> fileEntries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToList();

            // Strip single common root folder if archive wraps files inside one subdir
            string commonPrefix = FindCommonZipPrefix(fileEntries);
            int total = Math.Max(1, fileEntries.Count);

            for (int i = 0; i < fileEntries.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ZipArchiveEntry entry = fileEntries[i];
                string rel = entry.FullName.Replace('/', '\\');
                if (!string.IsNullOrEmpty(commonPrefix) && rel.StartsWith(commonPrefix, StringComparison.OrdinalIgnoreCase))
                    rel = rel.Substring(commonPrefix.Length);

                rel = rel.TrimStart('\\');
                if (string.IsNullOrEmpty(rel)) continue;
                if (rel.IndexOf(':') >= 0)
                    throw new IOException("压缩包内包含非法路径：" + entry.FullName);

                string targetPath = Path.GetFullPath(Path.Combine(destDir, rel));
                if (!targetPath.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("压缩包路径越界，已拒绝解压：" + entry.FullName);

                string parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                string tmp = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    entry.ExtractToFile(tmp, true);
                    if (File.Exists(targetPath)) File.Replace(tmp, targetPath, null);
                    else File.Move(tmp, targetPath);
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

                if (progress != null)
                {
                    int pct = ((i + 1) * 100) / total;
                    progress("解压 " + spec.Name, pct);
                }
            }
        }
    }

    static bool IsRuntimeTargetAlreadyPopulated(string destDir, string backend)
    {
        // A partial extraction must never pass the deployment gate.
        if (!Directory.Exists(destDir) || !LocalDisks.Ordinary(destDir)) return false;
        if (backend == "cudart")
        {
            return IsPlainCandidateFile(Path.Combine(destDir, "cudart64_12.dll"))
                && IsPlainCandidateFile(Path.Combine(destDir, "cublas64_12.dll"))
                && IsPlainCandidateFile(Path.Combine(destDir, "cublasLt64_12.dll"));
        }

        return RuntimeMatches(Path.Combine(destDir, "llama-server.exe"), backend, true, null, CancellationToken.None, true);
    }

    static string FindCommonZipPrefix(List<ZipArchiveEntry> entries)
    {
        if (entries == null || entries.Count == 0) return "";
        string first = entries[0].FullName.Replace('/', '\\');
        int slash = first.IndexOf('\\');
        if (slash <= 0) return "";
        string candidate = first.Substring(0, slash + 1);
        for (int i = 1; i < entries.Count; i++)
        {
            string rel = entries[i].FullName.Replace('/', '\\');
            if (!rel.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                return "";
        }
        return candidate;
    }

    static void EnsureNoReparseAncestors(string path)
    {
        for (var d = new DirectoryInfo(path); d != null; d = d.Parent)
        {
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("目标路径包含目录链接，拒绝写入：" + d.FullName);
        }
    }

    static void EnsureTextEngineOwnershipMarker(string fullRuntimeDir)
    {
        string parent = SafeParent(fullRuntimeDir);
        string textEngineDir = null;
        if (string.Equals(Path.GetFileName(fullRuntimeDir), "TextEngine", StringComparison.OrdinalIgnoreCase))
            textEngineDir = fullRuntimeDir;
        else if (!string.IsNullOrEmpty(parent) && string.Equals(Path.GetFileName(parent), "TextEngine", StringComparison.OrdinalIgnoreCase))
            textEngineDir = parent;

        if (string.IsNullOrEmpty(textEngineDir)) return;
        EnsureNoReparseAncestors(textEngineDir);
        Directory.CreateDirectory(textEngineDir);
        string marker = Path.Combine(textEngineDir, DataOwnerFile);
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker, DataOwnerValue, new UTF8Encoding(false));
        }
    }

    public static string FormatHardwareMemorySummary(Rig hw)
    {
        if (hw == null) return "未检测到硬件信息";
        string vram = hw.VramMB > 0
            ? (hw.VramMB / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
            : "未知";
        string ram = hw.RamMB > 0
            ? (hw.RamMB / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
            : "未知";
        string summary = "独显显存 " + vram + " · 系统内存 " + ram;
        if (!string.IsNullOrWhiteSpace(hw.Driver))
            summary += " · 驱动 " + hw.Driver;
        return summary;
    }

    static bool HasPartialSuffix(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        for (int i = 0; i < PartialSuffixes.Length; i++)
        {
            if (path.EndsWith(PartialSuffixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool IsPlainCandidateFile(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || HasPartialSuffix(path)) return false;
            if (!File.Exists(path) || !LocalDisks.Ordinary(path)) return false;
            return new FileInfo(path).Length > 0;
        }
        catch (Exception ex)
        {
            if (!LocalDisks.FileError(ex)) throw;
            return false;
        }
    }

    static bool IsBackendName(string name)
    {
        return string.Equals(name, "cuda", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "vulkan", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "cpu", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsReadyStatus(string status)
    {
        return status == "installed" || status == "reusable" || status == "local";
    }

    static AssetOriginKind ClassifyPathOrigin(string path, string appOwnedRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return AssetOriginKind.None;
        if (!string.IsNullOrWhiteSpace(appOwnedRoot))
        {
            string full = SafeFullPath(path);
            string own = appOwnedRoot.TrimEnd('\\', '/');
            if (string.Equals(full, own, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(own + "\\", StringComparison.OrdinalIgnoreCase))
                return AssetOriginKind.AppOwned;
        }
        return AssetOriginKind.External;
    }

    static AssetOriginKind DetermineOverallOrigin(TextEnvironmentScan scan, string appOwnedRoot)
    {
        bool anyExternal = false;
        bool anyAppOwned = false;

        if (!string.IsNullOrEmpty(scan.Shard1Path))
        {
            AssetOriginKind o = ClassifyPathOrigin(scan.Shard1Path, appOwnedRoot);
            if (o == AssetOriginKind.External) anyExternal = true;
            else if (o == AssetOriginKind.AppOwned) anyAppOwned = true;
        }
        if (!string.IsNullOrEmpty(scan.Shard2Path))
        {
            AssetOriginKind o = ClassifyPathOrigin(scan.Shard2Path, appOwnedRoot);
            if (o == AssetOriginKind.External) anyExternal = true;
            else if (o == AssetOriginKind.AppOwned) anyAppOwned = true;
        }
        foreach (string exe in scan.BackendExePaths.Values)
        {
            AssetOriginKind o = ClassifyPathOrigin(exe, appOwnedRoot);
            if (o == AssetOriginKind.External) anyExternal = true;
            else if (o == AssetOriginKind.AppOwned) anyAppOwned = true;
        }

        if (anyExternal) return AssetOriginKind.External;
        if (anyAppOwned) return AssetOriginKind.AppOwned;
        return AssetOriginKind.None;
    }

    static string SafeFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception) { return path.Trim(); }
    }

    static string SafeParent(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            DirectoryInfo parent = Directory.GetParent(path.TrimEnd('\\', '/'));
            return parent != null ? parent.FullName : "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    static string ReadString(Dictionary<string, object> dict, string key, string fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        return Convert.ToString(val, CultureInfo.InvariantCulture) ?? fallback;
    }

    static long ReadLong(Dictionary<string, object> dict, string key, long fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        try { return Convert.ToInt64(val, CultureInfo.InvariantCulture); }
        catch (Exception) { return fallback; }
    }

    static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        try { return Convert.ToBoolean(val, CultureInfo.InvariantCulture); }
        catch (Exception) { return fallback; }
    }
}
