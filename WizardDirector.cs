using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

internal static partial class Wizard
{
    sealed partial class Guide
    {
        CancellationTokenSource directorScanCts;
        TextEnvironmentScan directorScan;
        bool legacyHome;

        bool directorScanning;
        int directorScanAttempt;

        void SetupDirectorStep()
        {
            var chk = UI<CheckBox>("enableDirectorSetup");
            if (chk == null) return;

            chk.Checked += delegate {

                Visible("directorSetupPanel", true);
                if (directorScan == null && !directorScanning) RunDirectorScan(false);
            };
            chk.Unchecked += delegate {

                DisposeDirectorStep();
                Visible("directorSetupPanel", false);
            };

            B("browseDirectorFolder").Click += delegate { ChooseDirectorFolder(); };
            B("scanDirectorAssets").Click += delegate { RunDirectorScan(true); };
            B("copyAllDirectorLinks").Click += delegate { CopyAllDirectorLinks(); };
            Box("directorFolder").KeyDown += (s, e) => {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    RunDirectorScan(false);
                }
            };
        }

        void OnEnterDirectorStep()
        {
            var chk = UI<CheckBox>("enableDirectorSetup");
            if (chk == null) return;

            try
            {
                string cfgDir = string.IsNullOrWhiteSpace(plan.Home) ? "" : Path.Combine(plan.Home, "Config");
                DirectorSettings existing = DirectorSettings.Load(cfgDir);
                legacyHome = File.Exists(Path.Combine(cfgDir,"recommended.json")) && !File.Exists(DirectorSettings.FilePath(cfgDir));
                if (File.Exists(DirectorSettings.FilePath(cfgDir))) chk.IsChecked = existing.Enabled;
                if (string.IsNullOrWhiteSpace(Box("directorFolder").Text))
                {
                    if (!string.IsNullOrWhiteSpace(existing.ModelsRoot))
                        Box("directorFolder").Text = existing.ModelsRoot;
                    else if (!string.IsNullOrWhiteSpace(existing.RuntimeRoot))
                        Box("directorFolder").Text = existing.RuntimeRoot;
                }
            }
            catch (Exception) { }

            if (chk.IsChecked == true) RunDirectorScan(false);
        }

        void RefreshDirectorQuickProbeIfIdle()
        {
            if (closed || step != 1 || directorScanning) return;
            if (UI<CheckBox>("enableDirectorSetup").IsChecked != true) return;
            RunDirectorScan(false);
        }

        void DisposeDirectorStep()
        {
            var cts = directorScanCts;
            directorScanCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch (Exception) { }
                try { cts.Dispose(); } catch (Exception) { }
            }
        }

        void ChooseDirectorFolder()
        {
            try
            {
                string current = (Box("directorFolder").Text ?? "").Trim();
                using (var picker = new Forms.FolderBrowserDialog
                {
                    Description = "选择包含 Qwen4 权重或 llama.cpp 运行包的目录（原位复用，不复制 24 GB 权重）",
                    ShowNewFolderButton = false
                })
                {
                    if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                        picker.SelectedPath = current;
                    if (picker.ShowDialog(new Owner(new WindowInteropHelper(win).Handle)) != Forms.DialogResult.OK)
                        return;
                    Box("directorFolder").Text = picker.SelectedPath;
                }
                RunDirectorScan(false);
            }
            catch (Exception ex)
            {
                L("directorWarning").Text = "目录选择失败：" + ex.Message;
                Visible("directorWarning", true);
            }
        }

        void CopyAllDirectorLinks()
        {
            try
            {
                TextAssetManifest manifest = TextAssets.LoadManifest();
                var lines = new List<string>();
                lines.Add("# Qwen4-35B-A3B-Uncensored-GGUF (" + manifest.ModelRepo + ")");
                for (int i = 0; i < manifest.Weights.Length; i++)
                {
                    var w = manifest.Weights[i];
                    lines.Add(w.Name + " (" + Size(w.Bytes) + "):");
                    lines.Add(w.Url);
                }
                lines.Add("");
                lines.Add("# llama.cpp " + manifest.RuntimeBuild);
                for (int i = 0; i < manifest.RuntimePacks.Length; i++)
                {
                    var r = manifest.RuntimePacks[i];
                    lines.Add(r.Name + " [" + r.Backend + "]:");
                    lines.Add(r.Url);
                }
                Copy(string.Join(Environment.NewLine, lines));
            }
            catch (Exception ex)
            {
                L("directorWarning").Text = "读取下载清单失败：" + ex.Message;
                Visible("directorWarning", true);
            }
        }

        async void RunDirectorScan(bool fullVerify)
        {
            if (closed || UI<CheckBox>("enableDirectorSetup") == null) return;

            DisposeDirectorStep();
            var cts = new CancellationTokenSource();
            directorScanCts = cts;
            int myAttempt = ++directorScanAttempt;
            directorScanning = true;

            string homePath = plan.Home ?? "";
            string downloadsPath = (Box("downloads").Text ?? "").Trim();
            string customFolder = (Box("directorFolder").Text ?? "").Trim();
            string modelsHint = customFolder;
            string runtimeHint = directorScan != null && customFolder == directorScan.ModelsRoot ? directorScan.RuntimeRoot : "";
            try
            {
                if (!string.IsNullOrWhiteSpace(homePath))
                {
                    var saved = DirectorSettings.Load(Path.Combine(homePath, "Config"));
                    if (string.IsNullOrWhiteSpace(customFolder)) modelsHint = saved.ModelsRoot ?? "";
                    if (string.IsNullOrWhiteSpace(runtimeHint)) runtimeHint = saved.RuntimeRoot ?? "";
                    if (!String.IsNullOrWhiteSpace(customFolder) && (Directory.Exists(Path.Combine(customFolder,"cuda")) || Directory.Exists(Path.Combine(customFolder,"runtime"))))
                        runtimeHint = customFolder;
                }
            }
            catch (Exception) { }

            L("directorQuickBadge").Text = fullVerify ? "正在校验文本模型 SHA-256…" : "正在扫描可选文本模型…";
            B("scanDirectorAssets").IsEnabled = false;
            B("browseDirectorFolder").IsEnabled = false;

            try
            {
                var token = cts.Token;
                Action<string, int> progress = (msg, pct) => {
                    if (win.Dispatcher.HasShutdownStarted) return;
                    win.Dispatcher.BeginInvoke(new Action(() => {
                        if (closed || myAttempt != directorScanAttempt || token.IsCancellationRequested) return;
                        L("directorEstimate").Text = pct >= 0 ? (msg + "  " + pct + "%") : msg;
                    }));
                };

                TextEnvironmentScan scan = await Task.Run(() =>
                    fullVerify
                        ? TextAssets.VerifyFull(homePath, downloadsPath, modelsHint, runtimeHint, progress, token)
                        : TextAssets.ProbeQuick(homePath, downloadsPath, modelsHint, runtimeHint), token);

                if (closed || myAttempt != directorScanAttempt || token.IsCancellationRequested) return;
                directorScan = scan;
                RenderDirectorScan(scan, fullVerify);
            }
            catch (OperationCanceledException)
            {
                // Independent scan cancelled cleanly without touching Wizard.Guide.operation.
            }
            catch (Exception ex)
            {
                if (!closed && myAttempt == directorScanAttempt)
                {
                    L("directorQuickBadge").Text = "可选 · 扫描未完成（不影响生图）";
                    L("directorWarning").Text = "AI 导演扫描提示：" + ex.Message;
                    Visible("directorWarning", true);
                }
            }
            finally
            {
                if (!closed && myAttempt == directorScanAttempt)
                {
                    directorScanning = false;
                    B("scanDirectorAssets").IsEnabled = true;
                    B("browseDirectorFolder").IsEnabled = true;
                }
            }
        }

        void RenderDirectorScan(TextEnvironmentScan scan, bool fullVerify)
        {
            if (scan == null) return;

            bool allReady = scan.WeightsReady && scan.AnyRuntimeReady && scan.RepairReady;
            string originLabel = scan.Origin == AssetOriginKind.External
                ? "External · 原位复用 0 B 复制"
                : scan.Origin == AssetOriginKind.AppOwned ? "AppOwned" : "待配置";

            if (allReady)
            {
                L("directorQuickBadge").Text = "✓ 已复用本地模型 (" + originLabel + ")";
                L("directorQuickBadge").Foreground = Color("accent");
            }
            else if (scan.WeightsReady || scan.AnyRuntimeReady)
            {
                L("directorQuickBadge").Text = "可选 · 部分文件已找到（不阻断安装）";
                L("directorQuickBadge").Foreground = Color("warn");
            }
            else
            {
                L("directorQuickBadge").Text = "可选 · 未配置不影响生图";
                L("directorQuickBadge").Foreground = Color("quiet");
            }

            if (string.IsNullOrWhiteSpace(Box("directorFolder").Text))
            {
                if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
                    Box("directorFolder").Text = scan.ModelsRoot;
                else if (!string.IsNullOrWhiteSpace(scan.RuntimeRoot))
                    Box("directorFolder").Text = scan.RuntimeRoot;
            }

            L("directorEstimate").Text =
                "已复用 " + Size(scan.ReusedBytes) +
                "   ·   需下载 " + Size(scan.NeedDownloadBytes) +
                "   ·   预计新增磁盘 " + Size(scan.EstimatedNewDiskBytes) +
                (fullVerify ? "   ·   已完成 SHA-256 校验" : "   ·   快速检测（点击「校验文件」核验 SHA-256）");

            if (!string.IsNullOrWhiteSpace(scan.PairingWarning))
            {
                L("directorWarning").Text = scan.PairingWarning;
                Visible("directorWarning", true);
            }
            else
            {
                Visible("directorWarning", false);
            }

            var list = UI<StackPanel>("directorAssetList");
            list.Children.Clear();
            if (scan.Items == null) return;

            for (int i = 0; i < scan.Items.Length; i++)
            {
                var item = scan.Items[i];
                var rowCard = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 34)),
                    BorderBrush = Color("line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                var dock = new DockPanel();
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                bool isLocalZip = string.Equals(item.Status, "local", StringComparison.OrdinalIgnoreCase);
                bool ok = isLocalZip
                    || string.Equals(item.Status, "verified", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Status, "reusable", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Status, "installed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Status, "found", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Status, "ready", StringComparison.OrdinalIgnoreCase);

                if (ok)
                {
                    string originTag = isLocalZip
                        ? "压缩包就绪（安装时自动解压）"
                        : (item.Origin == AssetOriginKind.External ? "已复用 (External)" : "已就绪");
                    right.Children.Add(new TextBlock
                    {
                        Text = "✓  " + originTag,
                        Foreground = Color("accent"),
                        FontSize = 12,
                        Margin = new Thickness(8, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                else
                {
                    bool invalid = string.Equals(item.Status, "invalid", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Status, "corrupt", StringComparison.OrdinalIgnoreCase);
                    if (invalid)
                    {
                        right.Children.Add(new TextBlock
                        {
                            Text = "校验失败",
                            Foreground = Color("warn"),
                            FontSize = 11,
                            Margin = new Thickness(0, 0, 6, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        });
                    }
                    if (!string.IsNullOrWhiteSpace(item.Url))
                    {
                        string url = item.Url;
                        var copyBtn = new Button
                        {
                            Content = "复制链接",
                            Style = (Style)win.FindResource("link"),
                            FontSize = 12,
                            ToolTip = url
                        };
                        copyBtn.Click += delegate { Copy(url); };
                        var openBtn = new Button
                        {
                            Content = "下载 ↗",
                            Padding = new Thickness(9, 4, 9, 4),
                            FontSize = 12,
                            Margin = new Thickness(4, 0, 0, 0),
                            ToolTip = url
                        };
                        openBtn.Click += delegate { OpenLink(url); };
                        right.Children.Add(copyBtn);
                        right.Children.Add(openBtn);
                    }
                }

                DockPanel.SetDock(right, Dock.Right);
                dock.Children.Add(right);

                var info = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
                string sizePart = item.ExpectedBytes > 0 ? "   ·   " + Size(item.ExpectedBytes) : "";
                string reqPart = item.Required ? "" : "（可选）";
                info.Children.Add(new TextBlock
                {
                    Text = (string.IsNullOrWhiteSpace(item.Label) ? item.FileName : item.Label) + reqPart + sizePart,
                    FontSize = 12,
                    FontWeight = FontWeights.DemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                string subText = !string.IsNullOrWhiteSpace(item.FoundPath) ? item.FoundPath : item.FileName;
                if (!string.IsNullOrWhiteSpace(item.Detail)) subText = subText + "  ·  " + item.Detail;
                info.Children.Add(new TextBlock
                {
                    Text = subText,
                    Foreground = Color("quiet"),
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                dock.Children.Add(info);
                rowCard.Child = dock;
                list.Children.Add(rowCard);
            }
        }

        static bool IsPathInside(string candidate, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(rootDir)) return false;
            try
            {
                string fullCandidate = Path.GetFullPath(candidate).TrimEnd('\\', '/') + "\\";
                string fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/') + "\\";
                return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        async Task<string> ApplyOptionalDirectorSetupAsync(CancellationToken token)
        {
            try
            {
                var chk = UI<CheckBox>("enableDirectorSetup");
                bool enabled = chk != null && chk.IsChecked == true;
                string homePath = plan.Home;
                if (!enabled)
                {
                    await Task.Run(() => {
                        try
                        {
                            string configDir = Path.Combine(homePath, "Config");
                            Directory.CreateDirectory(configDir);
                            DirectorSettings cfg = DirectorSettings.Load(configDir);
                            cfg.Enabled = legacyHome;
                            cfg.OnboardingCompleted = !legacyHome;
                            DirectorSettings.Save(configDir, cfg);
                        }
                        catch (Exception) { }
                    }, token);
                    return "\nAI 视觉导演：暂未启用（可随时在画室内配置本地模型或在线 API）。";
                }

                string downloadsPath = plan.Downloads ?? "";
                string customFolder = (Box("directorFolder").Text ?? "").Trim();
                TextEnvironmentScan snapshot = directorScan;

                return await Task.Run(() => {
                    try
                    {
                        string configDir = Path.Combine(homePath, "Config");
                        Directory.CreateDirectory(configDir);
                        DirectorSettings cfg = DirectorSettings.Load(configDir);
                        cfg.Enabled = true;
                        cfg.OnboardingCompleted = true;

                        TextEnvironmentScan scan = snapshot ?? TextAssets.ProbeQuick(homePath, downloadsPath, customFolder, customFolder);
                        string appTextEngine = Path.Combine(homePath, "TextEngine");

                        // NEVER copy 24 GB GGUF weights; always reference in place as External or AppOwned.
                        if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
                        {
                            cfg.ModelsRoot = scan.ModelsRoot;
                            cfg.ModelsOrigin = IsPathInside(scan.ModelsRoot, appTextEngine) ? "app_owned" : "external";
                        }

                        if (scan.AnyRuntimeReady && !string.IsNullOrWhiteSpace(scan.RuntimeRoot))
                        {
                            cfg.RuntimeRoot = scan.RuntimeRoot;
                            cfg.RuntimeOrigin = IsPathInside(scan.RuntimeRoot, appTextEngine) ? "app_owned" : "external";
                        }
                        else
                        {
                            // Extract ONLY runtime ZIPs into <Home>\TextEngine\runtime when >= 4 GB free.
                            bool extractedAny = TryExtractFoundRuntimeZips(homePath, downloadsPath, customFolder, token);
                            scan = TextAssets.ProbeQuick(homePath, downloadsPath, cfg.ModelsRoot, Path.Combine(appTextEngine,"runtime"));
                            if (extractedAny && scan.AnyRuntimeReady)
                            {
                                cfg.RuntimeRoot = Path.Combine(appTextEngine, "runtime");
                                cfg.RuntimeOrigin = "app_owned";
                            }
                        }

                        DirectorSettings.Save(configDir, cfg);

                        if (scan.WeightsReady && scan.AnyRuntimeReady && (!cfg.RepairLora || scan.RepairReady))
                        {
                            string originNote = cfg.ModelsOrigin == "external" ? "External · 原位复用 0 B 复制" : "AppOwned";
                            return "\nAI 视觉导演：已就绪（" + originNote + "）。";
                        }
                        return "\nAI 视觉导演：已保存配置（缺少的本地文件可稍后在画室高级设置中补齐或改用在线 API）。";
                    }
                    catch (Exception ex)
                    {
                        return "\nAI 视觉导演：配置跳过（" + ex.Message + "，不影响生图使用）。";
                    }
                }, token);
            }
            catch (Exception ex)
            {
                return "\nAI 视觉导演：配置跳过（" + ex.Message + "，不影响生图使用）。";
            }
        }

        static bool TryExtractFoundRuntimeZips(string homePath, string downloadsPath, string customFolder, CancellationToken token)
        {
            try
            {
                string drive = Path.GetPathRoot(Path.GetFullPath(homePath));
                var volume = new DriveInfo(drive);
                if (volume.AvailableFreeSpace < 4L * 1024L * 1024L * 1024L)
                    return false;

                TextAssetManifest manifest = TextAssets.LoadManifest();
                var searchDirs = new List<string>();
                if (!string.IsNullOrWhiteSpace(customFolder) && Directory.Exists(customFolder)) searchDirs.Add(customFolder);
                if (!string.IsNullOrWhiteSpace(downloadsPath) && Directory.Exists(downloadsPath)) searchDirs.Add(downloadsPath);

                string textEngineRoot = Path.Combine(homePath, "TextEngine");
                string runtimeDir = Path.Combine(textEngineRoot, "runtime");
                bool extractedAny = false;

                for (int i = 0; i < manifest.RuntimePacks.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var spec = manifest.RuntimePacks[i];
                    string zipPath = null;
                    for (int d = 0; d < searchDirs.Count; d++)
                    {
                        string candidate = Path.Combine(searchDirs[d], spec.Name);
                        if (File.Exists(candidate))
                        {
                            zipPath = candidate;
                            break;
                        }
                    }
                    if (zipPath == null) continue;

                    if (Deploy.CheckHome(new Plan { Home = homePath }) != "") return false;

                    TextAssets.ExtractRuntimePackIfNeeded(zipPath, spec, runtimeDir, null, token);
                    extractedAny = true;
                }
                return extractedAny;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception) { return false; }
        }
    }
}
