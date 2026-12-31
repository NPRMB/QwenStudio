// Compiled only by build.ps1 -Test. Offline automated suite for AI Visual Director V3.2.0.
// Strict C# 5 syntax ONLY (.NET Framework 4.8 csc.exe).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class DirectorTests
{
    static void Assert(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL " + label);
        Console.WriteLine("PASS " + label);
    }

    static void RunAsync(Func<Task> body)
    {
        Task.Run(body).GetAwaiter().GetResult();
    }

    static string Sha256Hex(byte[] data)
    {
        using (var sha = SHA256.Create())
        {
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }

    static string NewTempDir(string tag)
    {
        string path = Path.Combine(StudioSetup.AppDir, "dt-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(path);
        return path;
    }

    static void SafeDeleteDir(string path)
    {
        if (String.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
        try
        {
            foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (Exception) { }
            }
            Directory.Delete(path, true);
        }
        catch (Exception) { }
    }

    static bool HasUtf8Bom(byte[] raw)
    {
        return raw != null && raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
    }

    sealed class MockTextClient : ITextInferenceClient
    {
        readonly DirectorProviderKind provider;
        readonly bool isLocal;
        bool ready;
        int effectiveCtx;
        int inFlight;
        public int MaxConcurrent;
        public int EnsureReadyCalls;
        public int UnloadCalls;
        public int CountTokensCalls;
        public List<RequestPlan> CapturedPlans = new List<RequestPlan>();
        public Func<RequestPlan, Action<string>, Action<string>, CancellationToken, Task<CompletionResult>> Handler;

        public MockTextClient(DirectorProviderKind provider, bool isLocal, bool ready, int effectiveCtx)
        {
            this.provider = provider;
            this.isLocal = isLocal;
            this.ready = ready;
            this.effectiveCtx = effectiveCtx;
        }

        public DirectorProviderKind ProviderKind { get { return provider; } }
        public string DisplayModelName { get { return isLocal ? "Qwen4 35B A3B IQ2_XS" : "gpt-test-model"; } }
        public bool IsLocal { get { return isLocal; } }
        public bool IsReady { get { return ready; } }
        public int EffectiveContext { get { return effectiveCtx; } }
        public string EffectiveBackendSummary { get { return isLocal ? "cuda" : "remote"; } }

        public Task EnsureReadyAsync(RuntimeOptions runtime, Action<string> onProgress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref EnsureReadyCalls);
            ready = true;
            if (runtime != null && runtime.Context > 0 && effectiveCtx <= 0) effectiveCtx = runtime.Context;
            return Task.FromResult(0);
        }

        public Task<int> CountTokensAsync(IList<ChatMessage> messages, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref CountTokensCalls);
            return Task.FromResult(PromptComposer.EstimateTokensLocal(messages));
        }

        public async Task<CompletionResult> StreamCompletionAsync(RequestPlan plan, Action<string> onDelta, Action<string> onStage, CancellationToken token)
        {
            int now = Interlocked.Increment(ref inFlight);
            if (now > MaxConcurrent) MaxConcurrent = now;
            try
            {
                lock (CapturedPlans) { CapturedPlans.Add(plan); }
                if (Handler != null) return await Handler(plan, onDelta, onStage, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string reply = "mock-reply-" + CapturedPlans.Count;
                if (onDelta != null) onDelta(reply);
                return new CompletionResult
                {
                    Text = reply,
                    FinishReason = "stop",
                    PromptTokens = plan.InputTokens,
                    CompletionTokens = 12,
                    FirstTokenSeconds = 0.05,
                    TotalSeconds = 0.1,
                    TokensPerSecond = 120.0
                };
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        public Task<ProviderTestResult> TestConnectionAsync(CancellationToken token)
        {
            return Task.FromResult(new ProviderTestResult { Success = true, Summary = "OK", LatencyMs = 5 });
        }

        public Task UnloadAsync()
        {
            Interlocked.Increment(ref UnloadCalls);
            ready = false;
            return Task.FromResult(0);
        }

        public void Dispose() { }
    }

    internal static void RunAll()
    {
        TestPresetsT11AndT12();
        TestAll3200CombosT14();
        TestCreativityIntensityAndFreeModeT15T16();
        TestProposalsAndUndoT19();
        TestBranchesAndCompareT21T22();
        TestBudgetAndCompressionT23();
        TestSseParserT24();
        TestAutoContinueT25();
        TestPreviewAndSanitizedExportT26T27();
        TestAssetsAndBackendT06ToT10();
        TestOnlineApiParityAndSecurityO01ToO06();
        TestCoordinatorConcurrencyT30T32T33();
        TestDeploySettingsAndTestHomeIsolation();
    }

    // T11 & T12: 11 embedded presets raw byte SHA256 + no-BOM + upgrade-safe user copy + structural validation + CRLF safety
    static void TestPresetsT11AndT12()
    {
        var manifest = PromptCatalog.FactoryManifest();
        Assert(manifest != null && manifest.Count == 11, "T11 factory manifest has 11 entries");
        Assert(PromptCatalog.AllIds.Length == 11, "T11 AllIds length is 11");

        foreach (int id in PromptCatalog.AllIds)
        {
            string fileName = PromptCatalog.FactoryFileName(id);
            Assert(!String.IsNullOrEmpty(fileName) && manifest.ContainsKey(fileName), "T11 manifest contains " + id);
            byte[] raw = PromptCatalog.ReadFactoryBytes(id);
            Assert(raw != null && raw.Length > 0, "T11 embedded bytes non-empty " + id);
            Assert(!HasUtf8Bom(raw), "T11 embedded preset has no UTF-8 BOM " + id);
            string actual = Sha256Hex(raw);
            Assert(String.Equals(actual, manifest[fileName], StringComparison.OrdinalIgnoreCase), "T11 embedded SHA256 exact match " + fileName);
        }

        string dir = NewTempDir("t11");
        try
        {
            var catalog = new PromptCatalog(dir);
            catalog.EnsureUserCopiesProvisioned();

            var snap = catalog.CaptureSnapshot(false);
            Assert(snap.IsValid && snap.CustomizedFiles.Count == 0, "T11 provisioned user copies valid and clean");
            foreach (int id in PromptCatalog.AllIds)
            {
                string full = Path.Combine(dir, PromptCatalog.FactoryFileName(id));
                byte[] diskBytes = File.ReadAllBytes(full);
                Assert(snap.Read(id) == Encoding.UTF8.GetString(diskBytes), "T11 runtime exact preset " + id);
                Assert(!HasUtf8Bom(diskBytes), "T11 user copy has no BOM " + id);
                Assert(String.Equals(Sha256Hex(diskBytes), manifest[PromptCatalog.FactoryFileName(id)], StringComparison.OrdinalIgnoreCase), "T11 user copy SHA256 match " + id);
            }

            // Modify preset 05 with CRLF (Notepad edit) and verify upgrade-safe preservation
            string p05Path = Path.Combine(dir, PromptCatalog.FactoryFileName(5));
            string customText = "自定义中英混合规则\r\n保留关键尺度词。";
            File.WriteAllText(p05Path, customText, new UTF8Encoding(false));
            catalog.EnsureUserCopiesProvisioned();
            Assert(File.ReadAllText(p05Path, Encoding.UTF8) == customText, "T11 EnsureUserCopiesProvisioned preserves user edits");

            var customSnap = catalog.CaptureSnapshot(false);
            Assert(customSnap.IsValid && customSnap.CustomizedFiles.Count == 1, "T11 customized preset detected without failing");
            Assert(customSnap.Read(5).IndexOf('\r') < 0, "T11 in-memory read normalizes CRLF to LF");
            string diff = catalog.BuildFactoryDiff(5);
            Assert(!String.IsNullOrEmpty(diff), "T11 BuildFactoryDiff produces diff text");

            string backupPath = catalog.BackupAndRestoreFactory(5);
            Assert(!String.IsNullOrEmpty(backupPath) && File.Exists(backupPath), "T11 BackupAndRestoreFactory writes .bak file");
            Assert(String.Equals(Sha256Hex(File.ReadAllBytes(p05Path)), manifest[PromptCatalog.FactoryFileName(5)], StringComparison.OrdinalIgnoreCase), "T11 BackupAndRestoreFactory restores exact factory bytes");

            // Single-pass variable replacement check (no double expansion)
            var vars = new Dictionary<string, string>();
            vars["锁定"] = "{风格}";
            vars["风格"] = "赛博朋克";
            string replaced = PromptCatalog.ReplaceVariablesSinglePass("固定：{锁定}；原样：{风格}", vars);
            Assert(replaced == "固定：{风格}；原样：赛博朋克", "T11 single-pass variable substitution prevents double expansion");

            // Conflict report smoke
            var report = catalog.InspectConflicts(snap, DirectorMode.ImageToImage, 1, 0, "保持红衣");
            Assert(report != null && report.StructuralErrors.Count == 0 && report.Advisories.Count > 0, "T11 InspectConflicts reports advisories");

            // T12 CRLF safety across all 11 files
            string crlfDir = NewTempDir("t12-crlf");
            try
            {
                var crlfCat = new PromptCatalog(crlfDir);
                crlfCat.EnsureUserCopiesProvisioned();
                foreach (string f in Directory.GetFiles(crlfDir, "*.txt"))
                {
                    string txt = File.ReadAllText(f, Encoding.UTF8).Replace("\r\n", "\n").Replace("\n", "\r\n");
                    File.WriteAllText(f, txt, new UTF8Encoding(false));
                }
                var crlfSnap = crlfCat.CaptureSnapshot(false);
                Assert(crlfSnap.IsValid, "T12 CRLF Notepad edits parse cleanly across all 11 presets");
                Assert(crlfSnap.Part(11, "中文长度").Split('\n').Length == 4, "T12 CRLF 11[中文长度] still has 4 clean lines");
                Assert(crlfSnap.Part(11, "英文长度").Split('\n').Length == 4, "T12 CRLF 11[英文长度] still has 4 clean lines");
            }
            finally { SafeDeleteDir(crlfDir); }

            // T12a: missing prefix
            string badMissing = NewTempDir("t12-miss");
            try
            {
                var cat = new PromptCatalog(badMissing);
                cat.EnsureUserCopiesProvisioned();
                File.Delete(Path.Combine(badMissing, PromptCatalog.FactoryFileName(6)));
                var badSnap = cat.CaptureSnapshot(false);
                Assert(!badSnap.IsValid && badSnap.Errors.Count > 0, "T12 rejects missing preset prefix");
            }
            finally { SafeDeleteDir(badMissing); }

            // T12b: duplicate prefix
            string badDup = NewTempDir("t12-dup");
            try
            {
                var cat = new PromptCatalog(badDup);
                cat.EnsureUserCopiesProvisioned();
                File.WriteAllText(Path.Combine(badDup, "06_额外重复.txt"), "extra", new UTF8Encoding(false));
                var badSnap = cat.CaptureSnapshot(false);
                Assert(!badSnap.IsValid, "T12 rejects duplicate preset prefix");
            }
            finally { SafeDeleteDir(badDup); }

            // T12c: duplicate section header
            string badSec = NewTempDir("t12-sec");
            try
            {
                var cat = new PromptCatalog(badSec);
                cat.EnsureUserCopiesProvisioned();
                string p10 = Path.Combine(badSec, PromptCatalog.FactoryFileName(10));
                File.AppendAllText(p10, "\n[中1]\n重复段", new UTF8Encoding(false));
                Assert(!cat.CaptureSnapshot(false).IsValid, "T12 rejects duplicate section header");
            }
            finally { SafeDeleteDir(badSec); }

            // T12d: preamble before first section in sectioned file
            string badPre = NewTempDir("t12-pre");
            try
            {
                var cat = new PromptCatalog(badPre);
                cat.EnsureUserCopiesProvisioned();
                string p10 = Path.Combine(badPre, PromptCatalog.FactoryFileName(10));
                File.WriteAllText(p10, "非法前言\n" + File.ReadAllText(p10, Encoding.UTF8), new UTF8Encoding(false));
                Assert(!cat.CaptureSnapshot(false).IsValid, "T12 rejects preamble before first section");
            }
            finally { SafeDeleteDir(badPre); }

            // T12e: missing placeholder {风格}
            string badVar = NewTempDir("t12-var");
            try
            {
                var cat = new PromptCatalog(badVar);
                cat.EnsureUserCopiesProvisioned();
                string p13 = Path.Combine(badVar, PromptCatalog.FactoryFileName(13));
                File.WriteAllText(p13, File.ReadAllText(p13, Encoding.UTF8).Replace("{风格}", "固定风格"), new UTF8Encoding(false));
                Assert(!cat.CaptureSnapshot(false).IsValid, "T12 rejects missing required placeholder");
            }
            finally { SafeDeleteDir(badVar); }

            // T12f: bad 4-line table in 11[中文长度]
            string badLen = NewTempDir("t12-len");
            try
            {
                var cat = new PromptCatalog(badLen);
                cat.EnsureUserCopiesProvisioned();
                string p11 = Path.Combine(badLen, PromptCatalog.FactoryFileName(11));
                string txt = File.ReadAllText(p11, Encoding.UTF8).Replace("300～600\n", "").Replace("300～600\r\n", "");
                File.WriteAllText(p11, txt, new UTF8Encoding(false));
                Assert(!cat.CaptureSnapshot(false).IsValid, "T12 rejects bad 4-line length table in file 11");
            }
            finally { SafeDeleteDir(badLen); }
        }
        finally { SafeDeleteDir(dir); }
    }

    // T14: Exhaustive 3,200 combinations (5 modes × 4 creativity × 4 length × 5 intensity × 4 outputLang × 2 sysLang)
    static void TestAll3200CombosT14()
    {
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-presets-fallback"));
        var snap = catalog.CaptureSnapshot(true);
        Assert(snap.IsValid, "T14 embedded fallback snapshot valid");

        DirectorMode[] modes = new[] { DirectorMode.FreeChat, DirectorMode.TextToImage, DirectorMode.ImageToImage, DirectorMode.Proposal, DirectorMode.Studio };
        string[] outLangs = new[] { "中", "英", "混", "自动" };
        string[] sysLangs = new[] { "中", "英" };
        string[] cnSizes = snap.Part(11, "中文长度").Split('\n');
        string[] enSizes = snap.Part(11, "英文长度").Split('\n');
        string p04Head = snap.Read(4);
        string p05Text = snap.Read(5);
        string p06Head = snap.Read(6);
        string p07Head = snap.Read(7);
        string p09Head = snap.Read(9);
        string p12StudioHead = snap.Part(12, "工作室");
        string p12TailCn = snap.Part(12, "末尾中");
        string p12TailEn = snap.Part(12, "末尾英");

        int count = 0;
        foreach (var mode in modes)
        foreach (int creativity in new[] { 1, 2, 3, 4 })
        foreach (int length in new[] { 1, 2, 3, 4 })
        foreach (int intensity in new[] { 0, 1, 2, 3, 4 })
        foreach (string outLang in outLangs)
        foreach (string sysLang in sysLangs)
        {
            count++;
            var state = new DirectorState
            {
                Mode = mode,
                Preset = sysLang == "英" ? 4 : 9,
                SystemLanguage = sysLang,
                OutputLanguage = outLang,
                Creativity = creativity,
                LengthLevel = length,
                Intensity = intensity,
                Style = "电影"
            };
            string sys = PromptComposer.ComposeSystemRules(snap, state, DirectorActionKind.Normal, 0, outLang, sysLang);
            string frame = PromptComposer.ComposeUserFrame(snap, state, DirectorActionKind.Normal, 0, "测试主体", outLang);
            var route = PromptComposer.BuildRouting(state, DirectorActionKind.Normal, 0, outLang, sysLang, false);

            if (mode == DirectorMode.FreeChat)
            {
                if (sys != "" || frame != "测试主体")
                    throw new InvalidOperationException("T14 FreeChat mismatch at combo #" + count);
                continue;
            }

            // Core preset routing
            if (sysLang == "中")
            {
                if (!sys.Contains(p09Head) || sys.Contains(p04Head))
                    throw new InvalidOperationException("T14 CN core preset mismatch at #" + count);
            }
            else
            {
                if (!sys.Contains(p04Head) || sys.Contains(p09Head))
                    throw new InvalidOperationException("T14 EN core preset mismatch at #" + count);
            }

            // Mixed language preset 05
            bool has05 = sys.Contains(p05Text);
            if ((outLang == "混") != has05)
                throw new InvalidOperationException("T14 preset 05 mismatch at #" + count);

            // I2I preset 06
            bool has06 = sys.Contains(p06Head);
            if ((mode == DirectorMode.ImageToImage) != has06)
                throw new InvalidOperationException("T14 preset 06 mismatch at #" + count);

            // Exclusive delivery (07 vs 12[工作室] vs 12[成稿中/英])
            bool has07 = sys.Contains(p07Head);
            bool hasStudio = sys.Contains(p12StudioHead);
            string finalRule = snap.Part(12, "成稿" + sysLang);
            bool hasFinal = sys.Contains(finalRule);
            if (mode == DirectorMode.Proposal)
            {
                if (!has07 || hasStudio || hasFinal)
                    throw new InvalidOperationException("T14 Proposal delivery mismatch at #" + count);
            }
            else if (mode == DirectorMode.Studio)
            {
                if (has07 || !hasStudio || hasFinal)
                    throw new InvalidOperationException("T14 Studio delivery mismatch at #" + count);
            }
            else
            {
                if (has07 || hasStudio || !hasFinal)
                    throw new InvalidOperationException("T14 T2I/I2I delivery mismatch at #" + count);
            }

            // Creativity rule 10[sysLang + creativity]
            if (!sys.Contains(snap.Part(10, sysLang + creativity)))
                throw new InvalidOperationException("T14 creativity section mismatch at #" + count);

            // Intensity rule 15 (critical V5 parity!)
            bool hasLexicon = sys.Contains("[无审查词汇库]") || sys.Contains("erotic, sensual");
            if (intensity == 0)
            {
                if (!hasLexicon)
                    throw new InvalidOperationException("T14 auto intensity must include full preset 15 lexicon at #" + count);
            }
            else
            {
                string tierName = PromptCatalog.Tiers[intensity];
                if (hasLexicon || !sys.Contains("当前内容档位：" + tierName) || !sys.Contains(snap.Part(15, tierName)) || !sys.Contains(snap.Part(15, "使用规则")))
                    throw new InvalidOperationException("T14 manual intensity must exclude lexicon and include exact tier at #" + count);
            }

            // Style rule 13[sysLang]
            if (sys.Contains("{风格}") || !sys.Contains("电影"))
                throw new InvalidOperationException("T14 style substitution failed at #" + count);

            // User frame tail & length
            bool expectTail = (mode == DirectorMode.TextToImage || mode == DirectorMode.ImageToImage);
            string expectedTail = outLang == "英" ? p12TailEn : p12TailCn;
            if (expectTail != frame.Contains(expectedTail))
                throw new InvalidOperationException("T14 user frame tail mismatch at #" + count);
            if (!expectTail && (frame.Contains(p12TailCn) || frame.Contains(p12TailEn)))
                throw new InvalidOperationException("T14 unexpected tail in Proposal/Studio at #" + count);

            string expectedSize = outLang == "英" ? enSizes[length - 1] : cnSizes[length - 1];
            if (frame.Contains("{长度}") || !frame.Contains(expectedSize))
                throw new InvalidOperationException("T14 length substitution mismatch at #" + count);
            if (route == null || route.Count == 0)
                throw new InvalidOperationException("T14 empty routing at #" + count);
        }

        Assert(count == 3200, "T14 verified all 3200 prompt routing & composition combinations");

        // FinalDraft & ManualContinue routing overrides
        var studioState = new DirectorState { Mode = DirectorMode.Studio, Preset = 9, SystemLanguage = "中", OutputLanguage = "中" };
        string finalSys = PromptComposer.ComposeSystemRules(snap, studioState, DirectorActionKind.FinalDraft, 1, "中", "中");
        Assert(finalSys.Contains(snap.Part(12, "成稿中")) && !finalSys.Contains(p12StudioHead), "T14 FinalDraft switches Studio delivery to 12[成稿中]");
        string contQuery = PromptComposer.ExpandActionText(snap, DirectorActionKind.ManualContinue, "");
        string contFrame = PromptComposer.ComposeUserFrame(snap, studioState, DirectorActionKind.ManualContinue, 1, contQuery, "中");
        Assert(contFrame == contQuery && !contFrame.Contains(p12TailCn), "T14 ManualContinue omits length & delivery tail");
    }

    // T15 & T16: Creativity vs Intensity independence + Mode 1 / Preset 0 lock behavior + Quirk 6
    static void TestCreativityIntensityAndFreeModeT15T16()
    {
        var session = new DirectorSession();
        session.SetIntensity(3, IntensitySourceKind.Manual);
        foreach (int c in new[] { 1, 2, 3, 4, 2 })
        {
            session.SetCreativity(c);
            Assert(session.State.Creativity == c && session.State.Intensity == 3 && session.State.IntensitySource == IntensitySourceKind.Manual,
                "T15 SetCreativity(" + c + ") never mutates Intensity");
        }
        session.SetCreativity(2);
        foreach (int i in new[] { 0, 1, 2, 3, 4, 0 })
        {
            session.SetIntensity(i, i == 0 ? IntensitySourceKind.Auto : IntensitySourceKind.Manual);
            Assert(session.State.Intensity == i && session.State.Creativity == 2,
                "T15 SetIntensity(" + i + ") never mutates Creativity");
        }

        // T16 Mode 1 & Preset 0 with empty / non-empty LockedText
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-t16"));
        var snap = catalog.CaptureSnapshot(true);

        var freeEmpty = new DirectorState { Mode = DirectorMode.FreeChat, Preset = 9, LockedText = "" };
        Assert(PromptComposer.ComposeSystemRules(snap, freeEmpty, DirectorActionKind.Normal, 0, "中", "中") == "", "T16 Mode 1 empty lock yields empty system");
        Assert(PromptComposer.ComposeUserFrame(snap, freeEmpty, DirectorActionKind.Normal, 0, "你好", "中") == "你好", "T16 Mode 1 passes raw user query");
        Assert(freeEmpty.EffectiveAutoContinue, "T16 Mode 1 defaults EffectiveAutoContinue to true");

        var freeLocked = new DirectorState { Mode = DirectorMode.FreeChat, Preset = 9, LockedText = "始终使用技术视角回答" };
        Assert(PromptComposer.ComposeSystemRules(snap, freeLocked, DirectorActionKind.Normal, 0, "中", "中") == "始终使用技术视角回答",
            "T16 Mode 1 non-empty lock passes raw LockedText directly");

        var preset0Empty = new DirectorState { Mode = DirectorMode.TextToImage, Preset = 0, LockedText = "" };
        Assert(PromptComposer.ComposeSystemRules(snap, preset0Empty, DirectorActionKind.Normal, 0, "中", "中") == "", "T16 Preset 0 empty lock yields empty system");
        Assert(PromptComposer.ComposeUserFrame(snap, preset0Empty, DirectorActionKind.Normal, 0, "一只猫", "中") == "一只猫", "T16 Preset 0 passes raw user query");

        var preset0Locked = new DirectorState { Mode = DirectorMode.TextToImage, Preset = 0, LockedText = "保留原始约束" };
        Assert(PromptComposer.ComposeSystemRules(snap, preset0Locked, DirectorActionKind.Normal, 0, "中", "中") == "保留原始约束",
            "T16 Preset 0 non-empty lock passes raw LockedText directly");

        // Quirk 6: SetSystemLanguage preserves Preset == 0
        session.SetPreset(0);
        session.SetSystemLanguage("英");
        Assert(session.State.Preset == 0 && session.State.SystemLanguage == "英", "T16 Quirk 6 SetSystemLanguage keeps Preset=0");
        session.SetPreset(4);
        Assert(session.State.Preset == 4 && session.State.SystemLanguage == "英", "T16 SetPreset(4) syncs SystemLanguage=英");
        session.SetPreset(9);
        Assert(session.State.Preset == 9 && session.State.SystemLanguage == "中", "T16 SetPreset(9) syncs SystemLanguage=中");
    }

    // T19: Proposal regex parsing, ambiguity refusal, tier inheritance, manual tier protection, DraftId Undo (Quirk 3)
    static void TestProposalsAndUndoT19()
    {
        string mdReply = "**1.** 海湾落日剪影，内容档位：温和\n**2、** 雨夜霓虹近景，内容档位：强烈\n**3)** 古堡阴影构图，内容档位：极端";
        var parsed = PromptComposer.ParseProposals(mdReply);
        Assert(parsed.Success && parsed.Items.Count == 3, "T19 parses Markdown bold + 、 + ) proposals");
        Assert(parsed.Items["1"].Contains("温和") && parsed.Items["2"].Contains("强烈") && parsed.Items["3"].Contains("极端"), "T19 maps exact items 1/2/3");

        // Label mapping by captured number, NOT array index
        var reordered = PromptComposer.ParseProposals("2. 第二号方案\n1. 第一号方案\n3. 第三号方案");
        Assert(reordered.Success && reordered.Items["1"].Contains("第一号") && reordered.Items["2"].Contains("第二号"), "T19 maps by captured label not index");

        // Ambiguity / duplicate / missing refusal
        Assert(!PromptComposer.ParseProposals("1. 甲\n2. 乙\n2. 丙").Success, "T19 rejects duplicate label 2");
        Assert(!PromptComposer.ParseProposals("1. 甲\n2. 乙").Success, "T19 rejects missing label 3");
        Assert(!PromptComposer.ParseProposals("1. 甲\n2. 乙\n3. 丙\n1. 丁").Success, "T19 rejects 4 items");

        // Single tier inheritance when Intensity == 0
        var session = new DirectorSession();
        session.SetMode(DirectorMode.Proposal);
        session.SetIntensity(0, IntensitySourceKind.Auto);
        session.CommitNormalTurn("主题", mdReply, "req-1", "stop", DirectorActionKind.Proposal, true, false);
        var chosen = session.ChooseProposal("2");
        Assert(chosen.Success && session.State.SelectedProposal.Contains("雨夜霓虹"), "T19 ChooseProposal(2) selects item 2");
        Assert(session.State.Intensity == 3 && session.State.IntensitySource == IntensitySourceKind.ProposalInherited,
            "T19 inherits unique tier 强烈(3) when Intensity==0");
        session.ClearSelectedProposal();
        Assert(session.State.SelectedProposal == "" && session.State.SelectedProposalTurnId == "",
            "T19 ClearSelectedProposal clears selected proposal cleanly");

        // FinalDraft on empty history must throw InvalidOperationException
        var emptyCatalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-final-empty"));
        var emptySnap = emptyCatalog.CaptureSnapshot(true);
        RunAsync(async () =>
        {
            var emptySession = new DirectorSession();
            emptySession.SetMode(DirectorMode.Studio);
            var fake = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            bool previewThrew = false;
            try
            {
                await emptySession.PreviewTurnAsync(emptySnap, DirectorActionKind.FinalDraft, "", false, fake, false, false, 0, 0, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException) { previewThrew = true; }
            Assert(previewThrew, "T19 FinalDraft PreviewTurnAsync on empty history throws InvalidOperationException");

            bool execThrew = false;
            try
            {
                await emptySession.ExecuteTurnAsync(emptySnap, DirectorActionKind.FinalDraft, "", false, fake, false, 0, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException) { execThrew = true; }
            Assert(execThrew, "T19 FinalDraft ExecuteTurnAsync on empty history throws InvalidOperationException");
        });

        // Ambiguous two-tier proposal does NOT overwrite Intensity == 0
        var sessionAmb = new DirectorSession();
        sessionAmb.SetMode(DirectorMode.Proposal);
        sessionAmb.SetIntensity(0, IntensitySourceKind.Auto);
        sessionAmb.CommitNormalTurn("主题", "1. 可选温和或极端\n2. 中等画面\n3. 强烈画面", "req-a", "stop", DirectorActionKind.Proposal, true, false);
        sessionAmb.ChooseProposal("1");
        Assert(sessionAmb.State.Intensity == 0 && sessionAmb.State.IntensitySource == IntensitySourceKind.Auto,
            "T19 multi-tier mention does not guess tier");

        // Manual tier NEVER overwritten by ChooseProposal
        var sessionManual = new DirectorSession();
        sessionManual.SetMode(DirectorMode.Proposal);
        sessionManual.SetIntensity(1, IntensitySourceKind.Manual);
        sessionManual.CommitNormalTurn("主题", mdReply, "req-m", "stop", DirectorActionKind.Proposal, true, false);
        sessionManual.ChooseProposal("3");
        Assert(sessionManual.State.Intensity == 1 && sessionManual.State.IntensitySource == IntensitySourceKind.Manual,
            "T19 manual Intensity(1) is never overwritten by proposal tier");

        // Quirk 3: UndoLastTurn preserves earlier confirmed DraftId when undoing newer unconfirmed turn
        var sUndo = new DirectorSession();
        sUndo.CommitNormalTurn("第一轮", "白猫与蓝花瓶", "r1", "stop", DirectorActionKind.Normal, false, false);
        sUndo.ConfirmLatest();
        sUndo.CommitNormalTurn("第二轮", "白猫与红花瓶", "r2", "stop", DirectorActionKind.Normal, false, false);
        bool clearedConfirm, clearedSel;
        Assert(sUndo.UndoLastTurn(out clearedConfirm, out clearedSel), "T19 Undo turn 2 succeeds");
        Assert(!clearedConfirm && sUndo.State.ConfirmedDraft == "白猫与蓝花瓶", "T19 Undo turn 2 preserves turn 1 confirmation");
        Assert(sUndo.UndoLastTurn(out clearedConfirm, out clearedSel), "T19 Undo turn 1 succeeds");
        Assert(clearedConfirm && sUndo.State.ConfirmedDraft == null, "T19 Undo turn 1 clears turn 1 confirmation");
    }

    // T21 & T22: Branch deep-copy isolation + serial compare commit & cancel
    static void TestBranchesAndCompareT21T22()
    {
        var session = new DirectorSession();
        session.SetMode(DirectorMode.Studio);
        session.SetCreativity(4);
        session.SetIntensity(3, IntensitySourceKind.Manual);
        session.SetLockedText("固定蓝天");
        session.CommitNormalTurn("初稿需求", "初稿回复内容", "req-b1", "stop", DirectorActionKind.Normal, false, false);
        session.ConfirmLatest();

        var hashes1 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        hashes1["09_千问视觉导演精简版.txt"] = "hash-v1";
        session.SaveBranch("分支A", hashes1);

        // Duplicate & empty name rejected
        bool dupRejected = false;
        try { session.SaveBranch("分支A", hashes1); }
        catch (Exception) { dupRejected = true; }
        Assert(dupRejected, "T21 duplicate branch name rejected");

        bool emptyRejected = false;
        try { session.SaveBranch("   ", hashes1); }
        catch (Exception) { emptyRejected = true; }
        Assert(emptyRejected, "T21 empty branch name rejected");

        // Mutate every field including nested History, Sampling, Runtime
        session.SetCreativity(1);
        session.SetIntensity(1, IntensitySourceKind.Manual);
        session.SetLockedText("已被修改");
        session.State.History[0].AssistantText = "被篡改的嵌套历史";
        session.State.Params.Temperature = 1.75;
        var nextRt = session.State.Runtime.Clone();
        nextRt.Context = 32768;
        nextRt.KvMode = "Q8";
        session.SetRuntime(nextRt);

        var hashes2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        hashes2["09_千问视觉导演精简版.txt"] = "hash-v2";
        var res = session.RestoreBranch("分支A", hashes2);
        Assert(res.Restored && res.RuntimeChanged && res.PresetsChanged, "T21 RestoreBranch reports RuntimeChanged & PresetsChanged");
        Assert(session.State.Creativity == 4 && session.State.Intensity == 3 && session.State.LockedText == "固定蓝天", "T21 restores scalar state");
        Assert(session.State.History.Count == 1 && session.State.History[0].AssistantText == "初稿回复内容", "T21 deep-copy isolates nested HistoryTurn");
        Assert(Math.Abs(session.State.Params.Temperature - 0.85) < 0.001 && session.State.Runtime.Context == 16384 && session.State.Runtime.KvMode == "默认",
            "T21 restores SamplingParams and RuntimeOptions");

        // Mutate restored state again and verify snapshot itself was never corrupted
        session.State.History[0].AssistantText = "二次篡改";
        var res2 = session.RestoreBranch("分支A", hashes1);
        Assert(res2.Restored && !res2.PresetsChanged && session.State.History[0].AssistantText == "初稿回复内容",
            "T21 second restore unaffected by mutations after first restore");

        // T22: Serial output-language compare & system-language compare (commit & cancel)
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-t22"));
        var snap = catalog.CaptureSnapshot(true);

        RunAsync(async () =>
        {
            var cmpSession = new DirectorSession();
            cmpSession.SetMode(DirectorMode.TextToImage);
            cmpSession.SetOutputLanguage("混");
            var fake = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            fake.Handler = async (plan, onDelta, onStage, ct) =>
            {
                await Task.Delay(15, ct).ConfigureAwait(false);
                string txt = "候选(" + plan.OutputLanguage + "/" + plan.SystemLanguage + ")";
                if (onDelta != null) onDelta(txt);
                return new CompletionResult { Text = txt, FinishReason = "stop", PromptTokens = 50, CompletionTokens = 10 };
            };

            var cmpOut = await cmpSession.ExecuteCompareAsync(snap, "输出", "白猫在窗台", fake, false, 1, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(fake.MaxConcurrent == 1, "T22 output compare runs strictly serially");
            Assert(cmpOut.Candidates.Count == 3, "T22 output compare produces 3 candidates (中/英/混)");
            Assert(cmpSession.State.History.Count == 0 && cmpSession.State.OutputLanguage == "混", "T22 compare does not mutate history or lang before commit");
            Assert(cmpSession.LastRequests.Count == 3, "T22 LastRequests retains all 3 compare sub-requests");

            // Commit candidate index 1 ("英")
            cmpSession.CommitCompareSelection(cmpOut, 1);
            Assert(cmpSession.State.History.Count == 1 && cmpSession.State.OutputLanguage == "英", "T22 commit updates history and OutputLanguage");

            // System language compare (2 candidates) + cancel via token
            var fake2 = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            var cmpSys = await cmpSession.ExecuteCompareAsync(snap, "系统", "再加一把伞", fake2, false, 2, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(cmpSys.Candidates.Count == 2 && fake2.MaxConcurrent == 1, "T22 system compare produces 2 serial candidates");
            Assert(cmpSession.State.History.Count == 1 && cmpSession.State.SystemLanguage == "中", "T22 abandoning system compare leaves state unchanged");
            cmpSession.CommitCompareSelection(cmpSys, 1);
            Assert(cmpSession.State.SystemLanguage == "英" && cmpSession.State.Preset == 4 && cmpSession.State.History.Count == 2,
                "T22 committing EN system compare switches SystemLanguage=英 and Preset=4");

            // Cancel mid-compare leaves history untouched
            using (var cts = new CancellationTokenSource())
            {
                var fakeCancel = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
                int callNum = 0;
                fakeCancel.Handler = (plan, onDelta, onStage, ct) =>
                {
                    if (++callNum == 2) cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(new CompletionResult { Text = "ok", FinishReason = "stop" });
                };
                int histBefore = cmpSession.State.History.Count;
                var cancelledRes = await cmpSession.ExecuteCompareAsync(snap, "输出", "取消测试", fakeCancel, false, 3, 0, null, null, cts.Token).ConfigureAwait(false);
                Assert(cancelledRes.Cancelled && cmpSession.State.History.Count == histBefore, "T22 cancelled compare leaves history unchanged");
            }

            // Blocked in FreeChat and Preset == 0
            cmpSession.SetMode(DirectorMode.FreeChat);
            bool freeBlocked = false;
            try { await cmpSession.ExecuteCompareAsync(snap, "输出", "test", fake, false, 4, 0, null, null, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception) { freeBlocked = true; }
            Assert(freeBlocked, "T22 compare blocked in FreeChat");
        });
    }

    // T23 & O06: Budget math across 4096/16K/64K, history compression, StringInfo surrogate safety, <32 abort, Quirk 7
    static void TestBudgetAndCompressionT23()
    {
        var st = new DirectorState { Mode = DirectorMode.TextToImage, LengthLevel = 3 };
        Assert(PromptComposer.ComputeOutputBudget(st, 4096) == 1024, "T23 budget 4096 L3 == 1024");
        st.LengthLevel = 4;
        Assert(PromptComposer.ComputeOutputBudget(st, 4096) == 2048, "T23 budget 4096 L4 capped at 2048 (ctx/2)");
        st.CustomLength = 1500;
        Assert(PromptComposer.ComputeOutputBudget(st, 16384) == 4096, "T23 custom length 1500 capped at 4096");
        st.Mode = DirectorMode.FreeChat;
        st.ChatLimit = 32768;
        Assert(PromptComposer.ComputeOutputBudget(st, 16384) == 8192, "T23 FreeChat 16K caps budget at 8192");
        Assert(PromptComposer.ComputeOutputBudget(st, 65536) == 32768, "T23 FreeChat 64K allows 32768");

        // StringInfo surrogate pair slicing safety
        string emojis = "";
        for (int i = 0; i < 100; i++) emojis += "🎨";
        string sliced = PromptComposer.SafeSliceTextElements(emojis, 80);
        Assert(new StringInfo(sliced).LengthInTextElements == 80, "T23 SafeSliceTextElements keeps 80 whole surrogate pairs");
        for (int i = 0; i < sliced.Length; i++)
        {
            if (Char.IsHighSurrogate(sliced[i]))
            {
                if (i + 1 >= sliced.Length || !Char.IsLowSurrogate(sliced[i + 1]))
                    throw new InvalidOperationException("T23 broken high surrogate");
                i++;
            }
            else if (Char.IsLowSurrogate(sliced[i]))
                throw new InvalidOperationException("T23 stray low surrogate");
        }
        Assert(true, "T23 SafeSliceTextElements has zero split UTF-16 surrogates");

        // O06 monotonic token estimator
        int tSmall = PromptComposer.EstimateTokensLocal(new List<ChatMessage> { new ChatMessage("user", "白猫") });
        int tMed = PromptComposer.EstimateTokensLocal(new List<ChatMessage> { new ChatMessage("user", "一只白猫在蓝花瓶旁边晒太阳，光影柔和。") });
        int tBig = PromptComposer.EstimateTokensLocal(new List<ChatMessage> { new ChatMessage("user", new string('猫', 200)) });
        Assert(tSmall > 0 && tMed > tSmall && tBig > tMed, "O06 EstimateTokensLocal is positive and monotonic");

        // History compression + Quirk 7 (empty baseSystem no leading \n) + <32 abort
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-t23"));
        var snap = catalog.CaptureSnapshot(true);

        RunAsync(async () =>
        {
            var fake4k = new MockTextClient(DirectorProviderKind.Local, true, false, 4096);
            var freeState = new DirectorState { Mode = DirectorMode.FreeChat, Preset = 9, ChatLimit = 1024, Runtime = new RuntimeOptions { Context = 4096 } };
            var past = new List<HistoryTurn>();
            for (int i = 0; i < 12; i++)
            {
                past.Add(new HistoryTurn
                {
                    DraftId = "d" + i,
                    UserText = "第" + i + "轮" + emojis,
                    AssistantText = new string('光', 450)
                });
            }
            var plan = await PromptComposer.BuildRequestPlanAsync(snap, freeState, past, DirectorActionKind.Normal, "最新问题", "中", "中", fake4k, false, 1, 0, "测试", CancellationToken.None).ConfigureAwait(false);
            Assert(plan.HistoryCompressed && plan.OmittedTurns > 0, "T23 history compression triggered at 4096 ctx");
            Assert(plan.Messages[0].Role == "system" && !plan.Messages[0].Content.StartsWith("\n"), "T23 Quirk 7 empty baseSystem produces no leading newline");
            Assert(plan.Messages[0].Content.Contains("初始创作意图："), "T23 compressed history uses 13[历史] template");
            Assert(plan.TokensEstimated, "T23 unloaded local client marks TokensEstimated=true");

            // <32 tokens remaining -> abort with OutOfMemory
            bool oomAborted = false;
            try
            {
                await PromptComposer.BuildRequestPlanAsync(snap, freeState, new List<HistoryTurn>(), DirectorActionKind.Normal, new string('字', 5000), "中", "中", fake4k, false, 1, 0, "超限", CancellationToken.None).ConfigureAwait(false);
            }
            catch (DirectorTextException ex)
            {
                oomAborted = ex.Kind == TextBackendErrorKind.OutOfMemory;
            }
            Assert(oomAborted, "T23 <32 remaining tokens aborts with OutOfMemory");
        });
    }

    // T24: SSE split UTF-8 multi-byte Chinese chunks, empty choices, reasoning_content exclusion, error frame, premature EOF
    static void TestSseParserT24()
    {
        string targetText = "一只白猫在蓝色花瓶旁，晨光柔润。";
        string payload =
            ": keep-alive comment\n\n" +
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"内部思考不得输出\",\"content\":\"一只白猫\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"在蓝色花瓶旁，\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"晨光柔润。\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":123,\"completion_tokens\":45},\"timings\":{\"predicted_n\":45,\"predicted_per_second\":19.5}}\n\n" +
            "data: [DONE]\n\n";
        byte[] raw = Encoding.UTF8.GetBytes(payload);

        // 1-byte-at-a-time split across EVERY multi-byte UTF-8 Chinese character!
        var parser1 = new SseParser();
        var sb1 = new StringBuilder();
        for (int i = 0; i < raw.Length; i++)
        {
            var chunks = parser1.Feed(raw, i, 1);
            foreach (var c in chunks)
            {
                Assert(String.IsNullOrEmpty(c.ErrorMessage), "T24 no error on valid stream");
                if (!String.IsNullOrEmpty(c.Delta)) sb1.Append(c.Delta);
            }
        }
        foreach (var c in parser1.Complete())
            if (!String.IsNullOrEmpty(c.Delta)) sb1.Append(c.Delta);

        string rebuilt = sb1.ToString();
        Assert(rebuilt == targetText && rebuilt.IndexOf('\uFFFD') < 0, "T24 1-byte split UTF-8 Chinese reconstructed with zero U+FFFD");
        Assert(!rebuilt.Contains("内部思考"), "T24 reasoning_content strictly excluded");
        Assert(parser1.IsCleanlyCompleted && parser1.SawDone && parser1.LastFinishReason == "stop", "T24 SawDone & finish_reason captured");
        Assert(parser1.PromptTokens == 123 && parser1.CompletionTokens == 45 && parser1.PredictedN == 45 && parser1.PredictedPerSecond > 19.0,
            "T24 empty choices usage & timings captured");

        // Error frame detection
        var errParser = new SseParser();
        byte[] errBytes = Encoding.UTF8.GetBytes("data: {\"error\":{\"message\":\"rate limit exceeded\"}}\n\n");
        var errChunks = errParser.Feed(errBytes, 0, errBytes.Length);
        Assert(errChunks.Any(c => !String.IsNullOrEmpty(c.ErrorMessage) && c.ErrorMessage.Contains("rate limit")), "T24 error frame surfaces ErrorMessage");

        // Premature EOF without [DONE] and without finish_reason -> IsCleanlyCompleted == false!
        var eofParser = new SseParser();
        byte[] partialBytes = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"半截输出\"}}]}\n\n");
        eofParser.Feed(partialBytes, 0, partialBytes.Length);
        eofParser.Complete();
        Assert(!eofParser.IsCleanlyCompleted && !eofParser.SawDone && String.IsNullOrEmpty(eofParser.LastFinishReason),
            "T24 premature EOF marked incomplete (IsCleanlyCompleted == false)");
    }

    // T25: Auto-continue cap (max 2), empty/duplicate stop, budget <128 stop, cancel stop, premature EOF non-commit
    static void TestAutoContinueT25()
    {
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-t25"));
        var snap = catalog.CaptureSnapshot(true);

        RunAsync(async () =>
        {
            // Case 1: max 2 rounds cap & whitespace preservation (Quirk 4)
            var s1 = new DirectorSession();
            s1.SetMode(DirectorMode.FreeChat); // EffectiveAutoContinue == true
            var fake1 = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            int turn = 0;
            fake1.Handler = (plan, onDelta, onStage, ct) =>
            {
                turn++;
                string piece = turn == 1 ? "Alpha" : (turn == 2 ? " Beta" : " Gamma");
                if (onDelta != null) onDelta(piece);
                return Task.FromResult(new CompletionResult { Text = piece, FinishReason = "length", PromptTokens = 40, CompletionTokens = 20 });
            };
            var r1 = await s1.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "写长文", false, fake1, false, 1, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(r1.Committed && r1.AutoContinueRounds == 2 && r1.StillCutAfterAutoContinue, "T25 auto-continue caps at max 2 rounds");
            Assert(r1.AssistantText == "Alpha Beta Gamma", "T25 Quirk 4 preserves leading space across continuation");
            Assert(s1.LastRequests.Count == 3 && s1.State.History.Count == 1, "T25 records all 3 sub-requests and commits 1 combined turn");

            // Case 2: duplicate/empty continuation stops early
            var s2 = new DirectorSession();
            s2.SetMode(DirectorMode.FreeChat);
            var fake2 = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            int t2 = 0;
            fake2.Handler = (plan, onDelta, onStage, ct) =>
            {
                t2++;
                string piece = t2 == 1 ? "重复结尾文本" : "重复结尾文本";
                return Task.FromResult(new CompletionResult { Text = piece, FinishReason = "length", PromptTokens = 40, CompletionTokens = 10 });
            };
            var r2 = await s2.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "测试重复", false, fake2, false, 1, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(r2.Committed && t2 == 2 && r2.AutoContinueRounds <= 1, "T25 duplicate continuation stops loop immediately");

            // Case 3: budget < 128 prevents auto-continue
            var s3 = new DirectorSession();
            s3.SetMode(DirectorMode.FreeChat);
            s3.SetContext(4096);
            var fake3 = new MockTextClient(DirectorProviderKind.Local, true, true, 4096);
            int t3 = 0;
            fake3.Handler = (plan, onDelta, onStage, ct) =>
            {
                t3++;
                return Task.FromResult(new CompletionResult { Text = new string('文', 3300), FinishReason = "length", PromptTokens = 300, CompletionTokens = 3300 });
            };
            var r3 = await s3.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "满上下文测试", false, fake3, false, 1, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(r3.Committed && t3 == 1 && r3.AutoContinueRounds == 0, "T25 remaining budget < 128 stops auto-continue");

            // Case 4: user cancel during auto-continue does NOT commit
            using (var cts = new CancellationTokenSource())
            {
                var s4 = new DirectorSession();
                s4.SetMode(DirectorMode.FreeChat);
                var fake4 = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
                int t4 = 0;
                fake4.Handler = (plan, onDelta, onStage, ct) =>
                {
                    t4++;
                    if (t4 == 2) cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(new CompletionResult { Text = "第一段", FinishReason = "length", PromptTokens = 20, CompletionTokens = 10 });
                };
                var r4 = await s4.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "取消测试", false, fake4, false, 1, 0, null, null, cts.Token).ConfigureAwait(false);
                Assert(!r4.Committed && s4.State.History.Count == 0, "T25 cancel during auto-continue never pollutes History");
            }

            // Case 5: premature EOF marked incomplete and NOT committed
            var s5 = new DirectorSession();
            var fake5 = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            fake5.Handler = (plan, onDelta, onStage, ct) =>
                Task.FromResult(new CompletionResult { Text = "半截回答", FinishReason = "", IsIncomplete = true });
            var r5 = await s5.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "断流测试", false, fake5, false, 1, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(!r5.Committed && r5.Incomplete && s5.State.History.Count == 0, "T25 premature EOF is never auto-committed");
        });
    }

    // T26 & T27: Preview vs actual RequestPlan parity + sanitized export strips tokens/URLs/paths
    static void TestPreviewAndSanitizedExportT26T27()
    {
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-t26"));
        var snap = catalog.CaptureSnapshot(true);
        var js = new JavaScriptSerializer();

        RunAsync(async () =>
        {
            var session = new DirectorSession();
            session.SetMode(DirectorMode.TextToImage);
            session.SetCreativity(3);
            session.SetIntensity(2, IntensitySourceKind.Manual);
            var fake = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);

            var preview = await session.PreviewTurnAsync(snap, DirectorActionKind.Normal, "雪夜灯塔", false, fake, false, false, 5, 0, null, CancellationToken.None).ConfigureAwait(false);
            var exec = await session.ExecuteTurnAsync(snap, DirectorActionKind.Normal, "雪夜灯塔", false, fake, false, 5, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            Assert(exec.Committed && exec.Records.Count == 1, "T26 execution succeeded");

            string previewJson = js.Serialize(preview.BuildRequestBody());
            string actualJson = js.Serialize(exec.Records[0].Body);
            Assert(previewJson == actualJson, "T26 PreviewTurnAsync body matches actual RequestRecord body verbatim");
            Assert(!previewJson.Contains("Bearer") && !previewJson.Contains("Authorization"), "T26 request body contains zero auth headers");

            // Quirk 8: TokenBreakdown reads record.EffectiveContext even after live State.Runtime.Context changes
            session.SetContext(65536);
            var breakdown = await session.ComputeTokenBreakdownAsync(exec.Records[0], fake, false, null, CancellationToken.None).ConfigureAwait(false);
            Assert(breakdown.EffectiveContext == 16384 && breakdown.TotalInputTokens > 0, "T26 TokenBreakdown preserves captured record.EffectiveContext");

            // T27 Sanitized export strips tokens, URLs, filesystem paths
            var rec = exec.Records[0];
            rec.Plan.SettingsSnapshot["OnlineBaseUrl"] = "https://secret-gateway.example.com/v1";
            rec.Plan.SettingsSnapshot["ModelsRoot"] = @"C:\Users\Alice\PrivateModels";
            rec.Plan.SettingsSnapshot["Authorization"] = "Bearer sk-secret-99999";

            string dir = NewTempDir("t27");
            try
            {
                string outFile = Path.Combine(dir, "export.json");
                DirectorSnapshot.WriteExportJson(outFile, session.LastRequests);
                string exported = File.ReadAllText(outFile, Encoding.UTF8);
                Assert(exported.Contains("\"version\":\"3.2.0\"") || exported.Contains("3.2.0"), "T27 export includes version 3.2.0");
                Assert(!exported.Contains("secret-gateway.example.com"), "T27 export strips OnlineBaseUrl");
                Assert(!exported.Contains("sk-secret-99999") && !exported.Contains("Authorization") && !exported.Contains("Bearer"),
                    "T27 export strips tokens and auth headers");
                Assert(!exported.Contains("PrivateModels") && !exported.Contains(@"C:\\Users\\Alice"), "T27 export strips local filesystem paths");
            }
            finally { SafeDeleteDir(dir); }
        });
    }

    // T06, T07, T08, T09, T10: Assets manifest, corrupt SHA256 non-deletion, split-dir pairing, Repair LoRA, launch failure classification, port contention
    static void TestAssetsAndBackendT06ToT10()
    {
        var manifest = TextAssets.LoadManifest();
        Assert(manifest != null && manifest.Weights.Length == 3 && manifest.RuntimePacks.Length == 4, "T06 assets-qwen4.json manifest loaded (3 weights, 4 runtime packs)");
        Assert(TextAssets.FindWeightByRole(manifest, "shard1") != null && TextAssets.FindWeightByRole(manifest, "shard2") != null && TextAssets.FindWeightByRole(manifest, "repair") != null,
            "T06 manifest exposes shard1/shard2/repair roles");
        foreach (var rp in manifest.RuntimePacks)
        {
            Assert(rp.Sha256 != null && rp.Sha256.Length == 64 && !rp.Sha256.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase),
                "T06 runtime digest strips sha256: prefix for " + rp.Name);
            Assert(!String.IsNullOrEmpty(rp.Backend), "T06 runtime backend derived for " + rp.Name);
        }

        string dir = NewTempDir("t06");
        try
        {
            // T06: same-size wrong SHA-256 rejected WITHOUT deleting file
            string fakeFile = Path.Combine(dir, "corrupt.gguf");
            byte[] data = Encoding.UTF8.GetBytes("0123456789abcdef");
            File.WriteAllBytes(fakeFile, data);
            string goodHash = Sha256Hex(data);
            string badHash = new string('0', 64);
            TextAssets.ClearHashCache();
            string err;
            Assert(!TextAssets.VerifySingleFileSha256(fakeFile, data.Length, badHash, false, null, CancellationToken.None, out err),
                "T06 corrupt SHA256 same-size file rejected");
            Assert(!String.IsNullOrEmpty(err) && File.Exists(fakeFile), "T06 corrupt file error reported and original file NOT deleted");
            Assert(TextAssets.VerifySingleFileSha256(fakeFile, data.Length, goodHash, true, null, CancellationToken.None, out err),
                "T06 valid SHA256 accepted");

            // T07: single shard / split-dir pairing rejected with PairingWarning
            var s1Spec = TextAssets.FindWeightByRole(manifest, "shard1");
            var s2Spec = TextAssets.FindWeightByRole(manifest, "shard2");
            string dirA = Path.Combine(dir, "A", "Qwen4");
            string dirB = Path.Combine(dir, "B", "Qwen4");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            File.WriteAllBytes(Path.Combine(dirA, s1Spec.Name), new byte[] { 1, 2, 3 });
            var scanSingle = TextAssets.ProbeQuick(Path.Combine(dir, "home"), Path.Combine(dir, "dl"), dirA, "");
            Assert(!scanSingle.WeightsReady && !String.IsNullOrEmpty(scanSingle.PairingWarning), "T07 single shard rejected with PairingWarning");

            File.WriteAllBytes(Path.Combine(dirB, s2Spec.Name), new byte[] { 4, 5, 6 });
            var scanSplit = TextAssets.ProbeQuick(Path.Combine(dir, "home"), dirB, dirA, "");
            Assert(!scanSplit.WeightsReady && !String.IsNullOrEmpty(scanSplit.PairingWarning), "T07 shards in different directories rejected with PairingWarning");

            // T08: Repair LoRA on vs off when RepairLoraPath is missing
            string dataDir = Path.Combine(dir, "Studio");
            Directory.CreateDirectory(dataDir);
            using (var tb = new TextBackend(dataDir, 0))
            {
                var fakeScan = new TextEnvironmentScan
                {
                    WeightsReady = true,
                    Shard1Path = fakeFile,
                    Shard2Path = fakeFile,
                    RepairLoraPath = "",
                    RepairReady = false,
                    AnyRuntimeReady = false
                };
                var fakeSettings = new DirectorSettings { RepairLora = true };
                using (var llama = new LlamaClient(tb, () => fakeScan, () => fakeSettings))
                {
                    RunAsync(async () =>
                    {
                        bool missingRepair = false;
                        try
                        {
                            await llama.EnsureReadyAsync(new RuntimeOptions { RepairLora = true }, null, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (DirectorTextException ex)
                        {
                            missingRepair = ex.Kind == TextBackendErrorKind.MissingFile;
                        }
                        Assert(missingRepair, "T08 RepairLora=true rejects missing Repair LoRA with MissingFile");

                        // With RepairLora=false, should NOT fail on missing Repair LoRA (fails later on missing runtime exe)
                        string offMsg = "";
                        try
                        {
                            await llama.EnsureReadyAsync(new RuntimeOptions { RepairLora = false }, null, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (DirectorTextException ex)
                        {
                            offMsg = ex.Message;
                        }
                        Assert(!offMsg.Contains("LoRA") && !offMsg.Contains("Repair"), "T08 RepairLora=false skips LoRA requirement");
                    });
                }
            }

            // T09: ClassifyLaunchFailure non-OOM vs OOM
            Assert(TextBackend.ClassifyLaunchFailure(-1073741515, "") == TextBackendErrorKind.MissingDll, "T09 0xC0000135 classified as MissingDll");
            Assert(TextBackend.ClassifyLaunchFailure(1, "error: cudart64_12.dll was not found") == TextBackendErrorKind.MissingDll, "T09 missing dll log classified as MissingDll");
            Assert(TextBackend.ClassifyLaunchFailure(1, "ggml_cuda_op_mul_mat: cudaMalloc failed: out of memory") == TextBackendErrorKind.OutOfMemory, "T09 CUDA OOM classified as OutOfMemory");
            Assert(TextBackend.ClassifyLaunchFailure(1, "illegal instruction (AVX2 unsupported)") == TextBackendErrorKind.UnsupportedArch, "T09 illegal instruction classified as UnsupportedArch");
            Assert(TextBackend.ClassifyLaunchFailure(1, "failed to load model: invalid gguf header corrupt") == TextBackendErrorKind.CorruptFile, "T09 corrupt gguf classified as CorruptFile");
            Assert(TextBackend.ClassifyLaunchFailure(1, "couldn't bind HTTP server socket: address already in use") == TextBackendErrorKind.PortConflict, "T09 port conflict classified as PortConflict");
            Assert(TextBackend.ResolveThreadCount(0) >= 2 && TextBackend.ResolveThreadCount(0) <= 8, "T09 auto thread count clamped to [2,8]");
            Assert(TextBackend.ResolveThreadCount(5) == 5, "T09 explicit thread count honored");

            // T10: PickFreeLoopbackPort avoids occupied listener + SweepOrphanSessions respects .qwenllm-owner
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int busyPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                int freePort = TextBackend.PickFreeLoopbackPort();
                Assert(freePort > 1024 && freePort != busyPort, "T10 PickFreeLoopbackPort returns free port distinct from busy listener");
            }
            finally { listener.Stop(); }

            string llmSessions = Path.Combine(dataDir, "runtime", "llm-sessions");
            string ownedId = Guid.NewGuid().ToString("N");
            string ownedDir = Path.Combine(llmSessions, ownedId);
            string foreignDir = Path.Combine(llmSessions, "foreign-keep");
            Directory.CreateDirectory(ownedDir);
            Directory.CreateDirectory(foreignDir);
            File.WriteAllText(Path.Combine(ownedDir, TextBackend.SessionMarkerFile), TextBackend.SessionOwnerPrefix + ownedId, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(foreignDir, "user.txt"), "keep", new UTF8Encoding(false));
            TextBackend.SweepOrphanSessions(dataDir);
            Assert(!Directory.Exists(ownedDir) && Directory.Exists(foreignDir), "T10 SweepOrphanSessions removes only .qwenllm-owner sessions");
        }
        finally { SafeDeleteDir(dir); }
    }

    // O01-O06: Online API parity, forbidden llama-only param stripping, DPAPI SecretStore, URL validation, live loopback SSE server
    static void TestOnlineApiParityAndSecurityO01ToO06()
    {
        var catalog = new PromptCatalog(Path.Combine(StudioSetup.AppDir, "nonexistent-o01"));
        var snap = catalog.CaptureSnapshot(true);
        var js = new JavaScriptSerializer();

        // O01 & O02: Local vs Remote messages byte-for-byte identical across all 5 modes & both sysLangs; forbidden keys stripped
        RunAsync(async () =>
        {
            var localFake = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            var remoteFake = new MockTextClient(DirectorProviderKind.RemoteOpenAi, false, true, 16384);

            foreach (DirectorMode mode in new[] { DirectorMode.FreeChat, DirectorMode.TextToImage, DirectorMode.ImageToImage, DirectorMode.Proposal, DirectorMode.Studio })
            foreach (string sysLang in new[] { "中", "英" })
            {
                var st = new DirectorState
                {
                    Mode = mode,
                    Preset = sysLang == "英" ? 4 : 9,
                    SystemLanguage = sysLang,
                    OutputLanguage = "混",
                    Creativity = 3,
                    Intensity = 0,
                    LockedText = "保留红色灯笼"
                };
                var lp = await PromptComposer.BuildRequestPlanAsync(snap, st, new List<HistoryTurn>(), DirectorActionKind.Normal, "测试画面", "混", sysLang, localFake, false, 1, 0, "local", CancellationToken.None).ConfigureAwait(false);
                var rp = await PromptComposer.BuildRequestPlanAsync(snap, st, new List<HistoryTurn>(), DirectorActionKind.Normal, "测试画面", "混", sysLang, remoteFake, false, 1, 0, "remote", CancellationToken.None).ConfigureAwait(false);

                string localMsgs = js.Serialize(lp.Messages);
                string remoteMsgs = js.Serialize(rp.Messages);
                if (localMsgs != remoteMsgs)
                    throw new InvalidOperationException("O01 Local vs Remote messages differ for mode=" + mode + " sys=" + sysLang);

                var remoteBody = rp.BuildRequestBody();
                foreach (string forbidden in new[] { "top_k", "min_p", "repeat_penalty", "chat_template_kwargs", "stream_options" })
                {
                    if (remoteBody.ContainsKey(forbidden))
                        throw new InvalidOperationException("O02 Remote body leaked forbidden llama param: " + forbidden);
                }
                if (remoteBody.ContainsKey("seed"))
                    throw new InvalidOperationException("O02 Remote body leaked seed when IncludeSeedOnRemote==false");
                if (!remoteBody.ContainsKey("model") || !remoteBody.ContainsKey("messages") || !remoteBody.ContainsKey("stream"))
                    throw new InvalidOperationException("O02 Remote body missing required OpenAI fields");

                var localBody = lp.BuildRequestBody();
                if (!localBody.ContainsKey("top_k") || !localBody.ContainsKey("chat_template_kwargs"))
                    throw new InvalidOperationException("O02 Local body missing expected llama params");
            }

            // Seed included on remote ONLY when IncludeSeedOnRemote == true
            var stSeed = new DirectorState { Mode = DirectorMode.TextToImage };
            var rpSeed = await PromptComposer.BuildRequestPlanAsync(snap, stSeed, new List<HistoryTurn>(), DirectorActionKind.Normal, "test", "中", "中", remoteFake, true, 1, 0, "remote", CancellationToken.None).ConfigureAwait(false);
            Assert(rpSeed.BuildRequestBody().ContainsKey("seed"), "O02 Remote body includes seed when IncludeSeedOnRemote==true");
            Assert(true, "O01 & O02 Local vs Remote 11-preset messages identical and forbidden llama params stripped");
        });

        // O03: URL validation (HTTPS default, loopback HTTP allowed, non-loopback HTTP & userinfo & file:// blocked)
        string chatUrl, modelsUrl;
        Assert(String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("https://api.example.com", out chatUrl, out modelsUrl))
            && chatUrl == "https://api.example.com/v1/chat/completions" && modelsUrl == "https://api.example.com/v1/models", "O03 https root normalized");
        Assert(String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("https://api.example.com/v1", out chatUrl, out modelsUrl))
            && chatUrl == "https://api.example.com/v1/chat/completions" && modelsUrl == "https://api.example.com/v1/models", "O03 https /v1 normalized");
        Assert(String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("https://api.example.com/v2/chat/completions", out chatUrl, out modelsUrl))
            && chatUrl == "https://api.example.com/v2/chat/completions" && modelsUrl == "https://api.example.com/v2/models", "O03 full /chat/completions preserved");
        Assert(String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("http://127.0.0.1:11434/v1", out chatUrl, out modelsUrl)), "O03 loopback 127.0.0.1 http allowed");
        Assert(String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("http://localhost:1234", out chatUrl, out modelsUrl)), "O03 loopback localhost http allowed");
        Assert(!String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("http://api.example.com/v1", out chatUrl, out modelsUrl)), "O03 non-loopback http rejected");
        Assert(!String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("https://user:pass@api.example.com/v1", out chatUrl, out modelsUrl)), "O03 URL with UserInfo rejected");
        Assert(!String.IsNullOrEmpty(RemoteOpenAiClient.NormalizeAndValidateEndpoint("file:///C:/Windows/win.ini", out chatUrl, out modelsUrl)), "O03 file:// scheme rejected");

        // O04: SecretStore DPAPI protect/unprotect, session-only, DeletePersistedKeyOnly, ClearAllKeys, Mask
        string cfgDir = NewTempDir("o04");
        try
        {
            var store = new SecretStore(cfgDir);
            string secretPath = Path.Combine(cfgDir, SecretStore.SecretFileName);
            Assert(!store.HasPersistedKey && !store.HasEffectiveKey, "O04 fresh SecretStore empty");

            store.SetSessionKey("sk-session-only-abc");
            Assert(store.HasEffectiveKey && !store.HasPersistedKey && !File.Exists(secretPath), "O04 session key stays in RAM only");
            Assert(store.GetEffectiveKey() == "sk-session-only-abc", "O04 GetEffectiveKey returns session key");

            store.SavePersistedKey("sk-dpapi-persisted-xyz");
            Assert(store.HasPersistedKey && File.Exists(secretPath), "O04 SavePersistedKey creates director.secret");
            string rawDiskText = Encoding.UTF8.GetString(File.ReadAllBytes(secretPath));
            Assert(!rawDiskText.Contains("sk-dpapi-persisted-xyz"), "O04 director.secret is DPAPI-encrypted (no plaintext key on disk)");

            var store2 = new SecretStore(cfgDir);
            Assert(store2.HasPersistedKey && store2.GetEffectiveKey() == "sk-dpapi-persisted-xyz", "O04 DPAPI roundtrip decrypts exact key");

            store2.DeletePersistedKeyOnly();
            Assert(!store2.HasPersistedKey && !File.Exists(secretPath) && store2.HasEffectiveKey && store2.GetEffectiveKey() == "sk-dpapi-persisted-xyz",
                "O04 DeletePersistedKeyOnly deletes disk file while retaining RAM session key");

            store2.ClearAllKeys();
            Assert(!store2.HasEffectiveKey && !store2.HasPersistedKey, "O04 ClearAllKeys wipes both RAM and disk");

            string masked = SecretStore.Mask("HTTP 401 Authorization: Bearer sk-dpapi-persisted-xyz failed", "sk-dpapi-persisted-xyz");
            Assert(!masked.Contains("sk-dpapi-persisted-xyz"), "O04 SecretStore.Mask redacts secret token");

            // O05 + Live Mock Loopback OpenAI SSE Server end-to-end!
            RunAsync(async () =>
            {
                var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
                int port = ((IPEndPoint)server.LocalEndpoint).Port;
                string capturedRequest = "";
                int reqCount = 0;

                var serverTask = Task.Run(async () =>
                {
                    while (reqCount < 3)
                    {
                        using (var clientSock = await server.AcceptTcpClientAsync().ConfigureAwait(false))
                        using (var ns = clientSock.GetStream())
                        {
                            reqCount++;
                            var reqBuf = new MemoryStream();
                            var tmp = new byte[4096];
                            int headerEnd = -1;
                            int contentLen = 0;
                            while (true)
                            {
                                int n = await ns.ReadAsync(tmp, 0, tmp.Length).ConfigureAwait(false);
                                if (n <= 0) break;
                                reqBuf.Write(tmp, 0, n);
                                string soFar = Encoding.UTF8.GetString(reqBuf.ToArray());
                                if (headerEnd < 0)
                                {
                                    headerEnd = soFar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                    if (headerEnd >= 0)
                                    {
                                        foreach (string line in soFar.Substring(0, headerEnd).Split(new[] { "\r\n" }, StringSplitOptions.None))
                                        {
                                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                                int.TryParse(line.Substring(15).Trim(), out contentLen);
                                        }
                                    }
                                }
                                if (headerEnd >= 0)
                                {
                                    int bodyBytes = (int)reqBuf.Length - Encoding.UTF8.GetByteCount(soFar.Substring(0, headerEnd + 4));
                                    if (bodyBytes >= contentLen) break;
                                }
                            }
                            string fullReq = Encoding.UTF8.GetString(reqBuf.ToArray());
                            if (fullReq.StartsWith("GET /v1/models", StringComparison.Ordinal))
                            {
                                byte[] body = Encoding.UTF8.GetBytes("{\"data\":[{\"id\":\"mock-gpt\"}]}");
                                byte[] hdr = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                                await ns.WriteAsync(hdr, 0, hdr.Length).ConfigureAwait(false);
                                await ns.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                            }
                            else if (reqCount == 2)
                            {
                                capturedRequest = fullReq;
                                byte[] hdr = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nConnection: close\r\n\r\n");
                                await ns.WriteAsync(hdr, 0, hdr.Length).ConfigureAwait(false);
                                string sse =
                                    "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"hidden\",\"content\":\"在线视觉导演\"}}]}\n\n" +
                                    "data: {\"choices\":[{\"delta\":{\"content\":\"流式成功\"},\"finish_reason\":\"stop\"}]}\n\n" +
                                    "data: [DONE]\n\n";
                                byte[] sseBytes = Encoding.UTF8.GetBytes(sse);
                                // Deliberately split inside a 3-byte UTF-8 Chinese character!
                                int cjkCharPos = sse.IndexOf("在线", StringComparison.Ordinal);
                                int split = Encoding.UTF8.GetByteCount(sse.Substring(0, cjkCharPos)) + 1;
                                await ns.WriteAsync(sseBytes, 0, split).ConfigureAwait(false);
                                await ns.FlushAsync().ConfigureAwait(false);
                                await Task.Delay(15).ConfigureAwait(false);
                                await ns.WriteAsync(sseBytes, split, sseBytes.Length - split).ConfigureAwait(false);
                                await ns.FlushAsync().ConfigureAwait(false);
                            }
                            else
                            {
                                byte[] body = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"Invalid key sk-loopback-9876\"}}");
                                byte[] hdr = Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                                await ns.WriteAsync(hdr, 0, hdr.Length).ConfigureAwait(false);
                                await ns.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                            }
                        }
                    }
                });

                try
                {
                    var settings = new DirectorSettings
                    {
                        Provider = "remote",
                        OnlineBaseUrl = "http://127.0.0.1:" + port + "/v1",
                        OnlineModel = "mock-gpt",
                        OnlineTimeoutSeconds = 15,
                        OnlineSendSeed = false,
                        OnlineContextLimit = 16384
                    };
                    var liveStore = new SecretStore(cfgDir);
                    settings.OnlineDataScopeAccepted = true;
                    settings.ApprovedEndpoint = RemoteOpenAiClient.Endpoint(settings.OnlineBaseUrl);
                    liveStore.Bind(settings.ApprovedEndpoint);
                    liveStore.SetSessionKey("sk-loopback-9876");

                    using (var remote = new RemoteOpenAiClient(() => settings, liveStore))
                    {
                        var testRes = await remote.TestConnectionAsync(CancellationToken.None).ConfigureAwait(false);
                        Assert(testRes.Success, "O05 mock loopback OpenAI TestConnectionAsync succeeds");

                        var st = new DirectorState { Mode = DirectorMode.TextToImage, OutputLanguage = "中", SystemLanguage = "中", Preset = 9 };
                        var plan = await PromptComposer.BuildRequestPlanAsync(snap, st, new List<HistoryTurn>(), DirectorActionKind.Normal, "测试远端SSE", "中", "中", remote, false, 1, 0, "online", CancellationToken.None).ConfigureAwait(false);
                        var streamed = new StringBuilder();
                        var comp = await remote.StreamCompletionAsync(plan, d => streamed.Append(d), null, CancellationToken.None).ConfigureAwait(false);

                        Assert(!comp.IsIncomplete && comp.Text == "在线视觉导演流式成功" && streamed.ToString() == "在线视觉导演流式成功",
                            "O05 mock loopback OpenAI SSE split-UTF8 streaming succeeds & excludes reasoning_content");
                        Assert(capturedRequest.Contains("Authorization: Bearer sk-loopback-9876"), "O05 sends Bearer auth header");
                        Assert(!capturedRequest.Contains("top_k") && !capturedRequest.Contains("min_p") && !capturedRequest.Contains("repeat_penalty") && !capturedRequest.Contains("chat_template_kwargs"),
                            "O05 wire HTTP body contains zero llama-only parameters");

                        // 3rd request triggers 401 -> AuthError with secret masked!
                        bool authErrMasked = false;
                        try
                        {
                            await remote.StreamCompletionAsync(plan, null, null, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (DirectorTextException ex)
                        {
                            authErrMasked = ex.Kind == TextBackendErrorKind.AuthError && !ex.Message.Contains("sk-loopback-9876");
                        }
                        Assert(authErrMasked, "O05 401 maps to AuthError and masks API key");
                    }
                    await serverTask.ConfigureAwait(false);
                }
                finally { server.Stop(); }
            });
        }
        finally { SafeDeleteDir(cfgDir); }
    }

    // T30, T32, T33: Coordinator concurrency, deadlock-free AcquireForImageAsync, online text during ImageActive
    static void TestCoordinatorConcurrencyT30T32T33()
    {
        RunAsync(async () =>
        {
            bool imageBusy = true;
            var localClient = new MockTextClient(DirectorProviderKind.Local, true, true, 16384);
            var remoteClient = new MockTextClient(DirectorProviderKind.RemoteOpenAi, false, true, 16384);
            ITextInferenceClient currentClient = localClient;
            var settings = new DirectorSettings { IdleUnloadSeconds = 0 };

            using (var coord = new InferenceCoordinator(
                () => imageBusy,
                () => false,
                ct => Task.FromResult(0),
                () => currentClient,
                () => settings))
            {
                // T32: Local text refused cleanly while ComfyUI image batch is active
                bool refused = false;
                try
                {
                    await coord.RunTextOperationAsync(true, (serial, client, ct) => Task.FromResult("nope"), CancellationToken.None).ConfigureAwait(false);
                }
                catch (DirectorTextException ex)
                {
                    refused = ex.Kind == TextBackendErrorKind.Cancelled;
                }
                Assert(refused, "T32 local GPU text run refused while image generation is active");

                // Online text runs freely even while local imageBusy == true!
                currentClient = remoteClient;
                string remoteOut = await coord.RunTextOperationAsync(true, (serial, client, ct) => Task.FromResult("online-ok-" + serial), CancellationToken.None).ConfigureAwait(false);
                Assert(remoteOut.StartsWith("online-ok-"), "T32 Online API text succeeds concurrently during ImageActive");

                // T30 & T33: Deadlock-free AcquireForImageAsync(cancelActiveText: true) while local text is streaming
                imageBusy = false;
                currentClient = localClient;
                var started = new ManualResetEventSlim(false);
                int serial1 = 0;

                var textTask = Task.Run(async () =>
                {
                    try
                    {
                        await coord.RunTextOperationAsync(true, async (serial, client, ct) =>
                        {
                            serial1 = serial;
                            started.Set();
                            await Task.Delay(10000, ct).ConfigureAwait(false);
                            return "should-cancel";
                        }, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                    catch (DirectorTextException) { }
                });

                Assert(started.Wait(3000), "T30 local text operation entered active state");
                using (var handoffCts = new CancellationTokenSource(5000))
                {
                    bool acquired = await coord.AcquireForImageAsync(true, handoffCts.Token).ConfigureAwait(false);
                    Assert(acquired, "T30/T33 AcquireForImageAsync(cancelActiveText:true) completes deadlock-free");
                    Assert(coord.OwnerState == GpuOwnerState.ImageActive, "T33 OwnerState transitioned to ImageActive");
                    Assert(localClient.UnloadCalls >= 1, "T33 local client unloaded before image handoff");
                }
                await textTask.ConfigureAwait(false);
                Assert(serial1 > 0, "T30 ActiveTextSerial assigned");

                coord.ReleaseImage();
                Assert(coord.OwnerState == GpuOwnerState.Idle, "T33 ReleaseImage returns OwnerState to Idle");

                // Verify ActiveTextSerial increments monotonically on subsequent runs
                int serial2 = await coord.RunTextOperationAsync(true, (serial, client, ct) => Task.FromResult(serial), CancellationToken.None).ConfigureAwait(false);
                Assert(serial2 > serial1, "T30 ActiveTextSerial increments monotonically across runs");
            }
        });
    }

    // Deploy.CheckHome V3.2.0 paths, DirectorSettings defaults/roundtrip, QWENSTUDIO_TEST_HOME isolation
    static void TestDeploySettingsAndTestHomeIsolation()
    {
        string dir = NewTempDir("infra");
        string prevEnv = Environment.GetEnvironmentVariable("QWENSTUDIO_TEST_HOME");
        try
        {
            // DirectorSettings missing/corrupt/roundtrip
            string cfgDir = Path.Combine(dir, "Config");
            var def = DirectorSettings.Load(cfgDir);
            Assert(def != null && def.Provider == "local" && def.IdleUnloadSeconds == 120 && def.DefaultMode == 2 && def.DefaultPreset == 9,
                "DirectorSettings.Load missing returns clean local defaults");

            Directory.CreateDirectory(cfgDir);
            File.WriteAllText(DirectorSettings.FilePath(cfgDir), "{corrupt json!!!", Encoding.UTF8);
            var fallback = DirectorSettings.Load(cfgDir);
            Assert(fallback != null && fallback.Provider == "local", "DirectorSettings.Load corrupt JSON returns defaults without throwing");

            def.OnlineBaseUrl = "https://api.example.com/v1";
            def.OnlineModel = "demo-model";
            def.IdleUnloadSeconds = 300;
            DirectorSettings.Save(cfgDir, def);
            var loaded = DirectorSettings.Load(cfgDir);
            Assert(loaded.OnlineBaseUrl == "https://api.example.com/v1" && loaded.IdleUnloadSeconds == 300, "DirectorSettings Save/Load roundtrip");

            // Deploy.CheckHome allows V3.2.0 TextEngine (.qwen-data-v3), llama-server.log, llm-sessions, director.json/secret, DirectorPresets
            string home = Path.Combine(dir, "home");
            Directory.CreateDirectory(Path.Combine(home, "Studio", "runtime", "llm-sessions"));
            Directory.CreateDirectory(Path.Combine(home, "Config", "DirectorPresets"));
            Directory.CreateDirectory(Path.Combine(home, "TextEngine", "runtime", "cuda"));
            File.WriteAllText(Path.Combine(home, "Studio", ".qwen-data-v3"), "QwenDesk portable engine 3", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(home, "Config", ".qwen-data-v3"), "QwenDesk portable engine 3", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(home, "TextEngine", ".qwen-data-v3"), "QwenDesk portable engine 3", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(home, "Studio", "runtime", "llama-server.log"), "ok", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(home, "Config", "director.json"), "{}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(home, "Config", "director.secret"), "enc", new UTF8Encoding(false));

            var plan = new Plan { Home = home };
            Assert(Deploy.CheckHome(plan) == "", "Deploy.CheckHome accepts owned V3.2.0 Studio/Config/TextEngine layout");

            // Unowned non-empty TextEngine must be rejected
            File.Delete(Path.Combine(home, "TextEngine", ".qwen-data-v3"));
            Assert(Deploy.CheckHome(plan) != "", "Deploy.CheckHome rejects unowned non-empty TextEngine");

            // Pre-setup Studio\Studio.notice (<128 B) under QWENSTUDIO_TEST_HOME allowed before markers exist
            string preHome = Path.Combine(dir, "pre-notice-home");
            string preStudio = Path.Combine(preHome, "Studio");
            Directory.CreateDirectory(preStudio);
            string preNotice = Path.Combine(preStudio, "Studio.notice");
            File.WriteAllText(preNotice, new string('A', 64), new UTF8Encoding(false));
            var prePlan = new Plan { Home = preHome };
            Assert(Deploy.CheckHome(prePlan) == "", "Deploy.CheckHome allows pre-setup Studio\\Studio.notice (<128 B)");

            File.WriteAllText(preNotice, new string('A', 200), new UTF8Encoding(false));
            Assert(Deploy.CheckHome(prePlan) != "", "Deploy.CheckHome rejects oversized Studio\\Studio.notice (>=128 B)");

            File.WriteAllText(preNotice, new string('A', 64), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(preStudio, "foreign.txt"), "x", new UTF8Encoding(false));
            Assert(Deploy.CheckHome(prePlan) != "", "Deploy.CheckHome rejects foreign file alongside pre-setup Studio.notice");

            // QWENSTUDIO_TEST_HOME isolation
            Environment.SetEnvironmentVariable("QWENSTUDIO_TEST_HOME", null);
            Assert(StudioSetup.TestHomeOverride == null && StudioSetup.MutexName == @"Local\QwenStudio3.UI",
                "QWENSTUDIO_TEST_HOME unset preserves production mutex");

            string testHome = Path.Combine(dir, "isolated-home");
            Environment.SetEnvironmentVariable("QWENSTUDIO_TEST_HOME", testHome);
            Assert(String.Equals(StudioSetup.TestHomeOverride, Path.GetFullPath(testHome), StringComparison.OrdinalIgnoreCase),
                "QWENSTUDIO_TEST_HOME sets TestHomeOverride");
            Assert(String.Equals(StudioSetup.KnownHome(), Path.GetFullPath(testHome), StringComparison.OrdinalIgnoreCase),
                "QWENSTUDIO_TEST_HOME scopes KnownHome()");
            Assert(StudioSetup.MutexName.StartsWith(@"Local\QwenStudio3.UI.Test.", StringComparison.Ordinal) && StudioSetup.MutexName.Length == @"Local\QwenStudio3.UI.Test.".Length + 8,
                "QWENSTUDIO_TEST_HOME isolates mutex to Local\\QwenStudio3.UI.Test.<sha8>");

            // V3.2.0 beta2 upgrade onboarding persistence tests
            string onbDir = Path.Combine(dir, "onb-cfg");
            Directory.CreateDirectory(onbDir);
            DirectorSettings freshUpgrade = DirectorSettings.Load(onbDir);
            Assert(!freshUpgrade.OnboardingCompleted, "Overwrite upgrade without director.json has OnboardingCompleted=false");

            freshUpgrade.OnboardingCompleted = true;
            DirectorSettings.Save(onbDir, freshUpgrade);
            DirectorSettings afterDismiss = DirectorSettings.Load(onbDir);
            Assert(afterDismiss.OnboardingCompleted, "OnboardingCompleted=true persists across DirectorSettings Save/Load");

            string legacyDir = Path.Combine(dir, "onb-legacy");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "director.json"), "{\"Schema\":1,\"Provider\":\"local\",\"ModelsOrigin\":\"external\",\"ModelsRoot\":\"J:\\\\models\"}", new UTF8Encoding(false));
            DirectorSettings legacyConfigured = DirectorSettings.Load(legacyDir);
            Assert(legacyConfigured.OnboardingCompleted, "Existing pre-configured director.json without OnboardingCompleted key auto-marks completed");

            string legacyEmptyDir = Path.Combine(dir, "onb-legacy-empty");
            Directory.CreateDirectory(legacyEmptyDir);
            File.WriteAllText(Path.Combine(legacyEmptyDir, "director.json"), "{\"Schema\":1,\"Provider\":\"local\",\"ModelsOrigin\":\"none\",\"ModelsRoot\":\"\"}", new UTF8Encoding(false));
            DirectorSettings legacyUnconfigured = DirectorSettings.Load(legacyEmptyDir);
            Assert(!legacyUnconfigured.OnboardingCompleted, "Unconfigured legacy director.json without OnboardingCompleted key still shows upgrade guide");
        }
        finally
        {
            Environment.SetEnvironmentVariable("QWENSTUDIO_TEST_HOME", prevEnv);
            SafeDeleteDir(dir);
        }
    }
}
