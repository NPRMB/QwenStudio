using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

internal sealed partial class Desk
{
    sealed class DiscreteSlider
    {
        readonly Desk owner;
        readonly Grid host;
        readonly string[] labels;
        readonly int minValue;
        readonly Action<int> onChanged;
        readonly Border track;
        readonly Border thumb;
        readonly TranslateTransform thumbShift;
        readonly TextBlock[] stopLabels;
        int currentIndex;
        bool dragging;
        double originX;

        public DiscreteSlider(Desk owner, Grid host, string[] labels, int minValue, Action<int> onChanged)
        {
            this.owner = owner;
            this.host = host;
            this.labels = labels;
            this.minValue = minValue;
            this.onChanged = onChanged;

            host.Children.Clear();
            host.Background = Brushes.Transparent;

            track = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(2)
            };
            track.SetResourceReference(Border.BackgroundProperty, "field");
            track.SetResourceReference(Border.BorderBrushProperty, "stroke");

            var inner = new Grid();
            thumbShift = new TranslateTransform();
            thumb = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                RenderTransform = thumbShift
            };
            thumb.SetResourceReference(Border.BackgroundProperty, "accentFill");
            thumb.SetResourceReference(Border.BorderBrushProperty, "mint");
            inner.Children.Add(thumb);

            var grid = new UniformGrid { Rows = 1 };
            stopLabels = new TextBlock[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                var tb = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                stopLabels[i] = tb;
                grid.Children.Add(tb);
            }
            inner.Children.Add(grid);
            track.Child = inner;
            host.Children.Add(track);

            host.SizeChanged += delegate { UpdateVisual(false); };
            host.PreviewMouseLeftButtonDown += (s, e) => {
                originX = e.GetPosition(host).X;
                host.Focus();
                if (host.CaptureMouse()) dragging = true;
                int idx = IndexFromX(originX);
                SetIndex(idx, true, true);
                e.Handled = true;
            };
            host.PreviewMouseMove += (s, e) => {
                if (!dragging || !host.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                double x = e.GetPosition(host).X;
                if (Math.Abs(x - originX) < 3) return;
                double stepW = StepWidth();
                int idx = IndexFromX(x);
                if (idx != currentIndex) SetIndex(idx, false, true);
                double maxLeft = stepW * (labels.Length - 1);
                double pos = Math.Max(0, Math.Min(maxLeft, x - stepW * 0.5));
                thumbShift.BeginAnimation(TranslateTransform.XProperty, null);
                thumbShift.X = pos;
            };
            host.PreviewMouseLeftButtonUp += (s, e) => {
                if (!dragging) return;
                int idx = IndexFromX(e.GetPosition(host).X);
                dragging = false;
                host.ReleaseMouseCapture();
                SetIndex(idx, true, true);
                e.Handled = true;
            };
            host.LostMouseCapture += delegate {
                if (!dragging) return;
                dragging = false;
                UpdateVisual(false);
            };
            host.PreviewKeyDown += (s, e) => {
                int v = currentIndex;
                switch (e.Key)
                {
                    case Key.Left: case Key.Down: v--; break;
                    case Key.Right: case Key.Up: v++; break;
                    case Key.Home: v = 0; break;
                    case Key.End: v = labels.Length - 1; break;
                    default: return;
                }
                v = Math.Max(0, Math.Min(labels.Length - 1, v));
                SetIndex(v, true, true);
                e.Handled = true;
            };
            host.MouseWheel += (s, e) => {
                int v = Math.Max(0, Math.Min(labels.Length - 1, currentIndex + Math.Sign(e.Delta)));
                SetIndex(v, true, true);
                e.Handled = true;
            };
        }

        double StepWidth()
        {
            double w = host.ActualWidth - 6;
            if (w <= 0) w = 280;
            return w / labels.Length;
        }

        int IndexFromX(double x)
        {
            double stepW = StepWidth();
            int idx = (int)((x - 3) / Math.Max(1, stepW));
            return Math.Max(0, Math.Min(labels.Length - 1, idx));
        }

        public void SetValue(int value, bool animate)
        {
            int idx = Math.Max(0, Math.Min(labels.Length - 1, value - minValue));
            currentIndex = idx;
            UpdateVisual(animate);
        }

        void SetIndex(int idx, bool animate, bool notify)
        {
            bool changed = idx != currentIndex;
            currentIndex = idx;
            UpdateVisual(animate);
            if (notify && changed && onChanged != null)
                onChanged(minValue + currentIndex);
        }

        public void UpdateVisual(bool animate)
        {
            double stepW = StepWidth();
            thumb.Width = Math.Max(12, stepW);
            double target = currentIndex * stepW;
            double prior = thumbShift.X;
            thumbShift.BeginAnimation(TranslateTransform.XProperty, null);
            thumbShift.X = target;
            if (animate && owner.Animate && !dragging && Math.Abs(prior - target) > 0.5)
                Tween(thumbShift, TranslateTransform.XProperty, prior, target, owner.motion == 2 ? 190 : 120);

            for (int i = 0; i < stopLabels.Length; i++)
            {
                bool active = i == currentIndex;
                stopLabels[i].SetResourceReference(TextBlock.ForegroundProperty, active ? "mint" : "dim");
                stopLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    static readonly string[] CreativityLabels = { "忠实", "丰富", "大胆", "自由" };
    static readonly string[] IntensityLabels = { "自动", "温和", "中等", "强烈", "极端" };
    static readonly string[] LengthLabels = { "精简", "标准", "深度", "极致" };
    static readonly string[] StylePresets = { "自动", "写实", "电影", "动漫", "艺术", "商业", "自由", "自定义…" };
    static readonly string[] OutputLangKeys = { "混", "中", "英", "自动" };
    static readonly string[] OutputLangLabels = { "混 · 中英混合", "中 · 中文", "英 · 英文", "自动" };
    static readonly int[] ContextChoices = { 4096, 8192, 16384, 32768, 65536 };
    static readonly string[] KvChoices = { "默认", "Q8", "CPU" };
    static readonly string[] BackendChoices = { "auto", "cuda", "vulkan", "cpu" };
    static readonly int[] IdleChoices = { 0, 60, 120, 300, 600 };
    static readonly string[] IdleLabels = { "关闭（不自动卸载）", "60 秒", "120 秒（默认）", "300 秒", "600 秒" };

    Grid directorHost;
    Grid onboardingOverlay;
    Grid featureGuideOverlay;
    FrameworkElement dirView;
    Grid dirModalOverlay;
    TextBox dirInput;
    DirectorSettings directorSettings;
    PromptCatalog promptCatalog;
    SecretStore secretStore;
    DirectorSession directorSession;
    TextBackend textBackend;
    LlamaClient llamaClient;
    RemoteOpenAiClient remoteClient;
    InferenceCoordinator coordinator;
    TextEnvironmentScan cachedTextScan;

    DiscreteSlider creativitySlider, intensitySlider, lengthSlider;
    readonly DispatcherTimer streamFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
    readonly object streamBufferLock = new object();
    readonly StringBuilder streamDeltaBuffer = new StringBuilder();
    readonly List<StringBuilder> compareDeltaBuffers = new List<StringBuilder>();

    int promptRevision, referenceRevision;
    bool applyingProgrammaticPrompt;
    bool directorDiskInitialized;
    bool syncingDirectorUi;
    bool narrowDirectorControlsOpen;
    bool userPinnedFeedBottom = true;
    bool inlinePolishActive;
    bool directorOpActive;

    // L1 Inline Polish state
    CancellationTokenSource activeTextUiCts;
    string polishOriginalPrompt = "";
    string lastPreApplyPrompt = "";
    string polishCandidateText = "";
    int polishStartPromptRev;
    int polishStartRefRev;
    bool polishStartEditMode;
    bool polishIsStale;

    // Active streaming UI targets
    TextBox activeDirStreamBox;
    CompareExecutionResult activeCompareResult;
    List<TextBox> activeCompareBoxes = new List<TextBox>();
    string activeModalCopyText = "";
    Action modalPrimaryAction;
    Action modalSecondaryAction;

    bool DirectorOpen { get { return directorHost != null && directorHost.Visibility == Visibility.Visible; } }
    bool OnboardingOpen { get { return onboardingOverlay != null && onboardingOverlay.Visibility == Visibility.Visible; } }
    bool FeatureGuideOpen { get { return featureGuideOverlay != null && featureGuideOverlay.Visibility == Visibility.Visible; } }
    bool DirectorModalOpen { get { return dirModalOverlay != null && dirModalOverlay.Visibility == Visibility.Visible; } }

    bool TextWorking
    {
        get
        {
            if (inlinePolishActive || directorOpActive || installingRuntime) return true;
            if (coordinator == null) return false;
            var ts = coordinator.TextState;
            return ts == TextEngineState.Loading || ts == TextEngineState.Generating
                || ts == TextEngineState.Cancelling || ts == TextEngineState.Stopping;
        }
    }

    bool LocalTextBusy
    {
        get
        {
            if (coordinator == null) return false;
            var o = coordinator.OwnerState;
            return o == GpuOwnerState.TextLoading || o == GpuOwnerState.TextGenerating || o == GpuOwnerState.HandingOffToText;
        }
    }

    T D<T>(string name) where T : class { return dirView == null ? null : (T)dirView.FindName(name); }
    Button DB(string name) { return D<Button>(name); }
    TextBlock DL(string name) { return D<TextBlock>(name); }
    TextBox DBox(string name) { return D<TextBox>(name); }
    ComboBox DC(string name) { return D<ComboBox>(name); }

    DirectorSettings GetDirectorSettings()
    {
        return directorSettings ?? new DirectorSettings();
    }

    ITextInferenceClient GetActiveTextClient()
    {
        if (directorSettings != null && string.Equals(directorSettings.Provider, "remote", StringComparison.OrdinalIgnoreCase))
            return remoteClient;
        return llamaClient;
    }

    TextEnvironmentScan GetCachedOrQuickAssets()
    {
        if (!directorSettings.Enabled) return null;
        if (cachedTextScan != null) return cachedTextScan;
        string homePath = StudioSetup.Active != null ? StudioSetup.Home : "";
        string dl = StudioSetup.Active != null ? (StudioSetup.Active.Downloads ?? "") : "";
        string mRoot = directorSettings != null ? directorSettings.ModelsRoot : "";
        string rRoot = directorSettings != null ? directorSettings.RuntimeRoot : "";
        cachedTextScan = TextAssets.ProbeQuick(homePath, dl, mRoot, rRoot);
        return cachedTextScan;
    }

    // Smoke-safe initialization: zero disk writes, zero process launches, zero dialogs.
    void SetupDirector()
    {
        directorHost = At<Grid>("directorHost");
        onboardingOverlay = At<Grid>("onboardingOverlay");
        featureGuideOverlay = At<Grid>("featureGuideOverlay");
        string configDir = StudioSetup.Active != null ? StudioSetup.Config : "";
        string dataDir = StudioSetup.Active != null ? StudioSetup.Data : "";
        int gpuIdx = (StudioSetup.Active != null && StudioSetup.Active.Hardware != null) ? StudioSetup.Active.Hardware.GpuIndex : 0;

        directorSettings = DirectorSettings.Load(configDir);
        promptCatalog = new PromptCatalog(string.IsNullOrEmpty(configDir) ? "" : Path.Combine(configDir, "DirectorPresets"));
        secretStore = new SecretStore(configDir);
        secretStore.Bind(RemoteOpenAiClient.Endpoint(directorSettings.OnlineBaseUrl));
        directorSession = new DirectorSession();
        directorSession.ApplyDefaultsFromSettings(directorSettings);

        textBackend = new TextBackend(dataDir, gpuIdx);
        llamaClient = new LlamaClient(textBackend, GetCachedOrQuickAssets, GetDirectorSettings);
        remoteClient = new RemoteOpenAiClient(GetDirectorSettings, secretStore);
        coordinator = new InferenceCoordinator(
            () => ImageBusyForCoordinator,
            () => IsComfyOwnedAndIdle,
            TryFreeComfyVramAsync,
            GetActiveTextClient,
            GetDirectorSettings);
        coordinator.StateChanged += OnCoordinatorStateChanged;

        streamFlushTimer.Tick += delegate { FlushStreamBuffer(); };

        // Wire L1 Main Studio buttons
        if (B("aiPolish") != null) B("aiPolish").Click += delegate { RunInlinePolish(false); };
        if (B("openDirector") != null) B("openDirector").Click += delegate { OpenDirector(false); };
        if (B("aiProviderPill") != null) B("aiProviderPill").Click += delegate { OpenDirector(true); };
        B("polishContinue").Click += delegate { if (CanContinuePolish) RunInlinePolish(true,true); };
        if (B("polishStop") != null) B("polishStop").Click += delegate { CancelActiveTextUi(); };
        if (B("polishDismiss") != null) B("polishDismiss").Click += delegate { DismissPolishCard(); };
        if (B("polishRestore") != null) B("polishRestore").Click += delegate { RestorePreApplyPrompt(); };
        if (B("polishRetry") != null) B("polishRetry").Click += delegate { RunInlinePolish(true); };
        if (B("polishCopy") != null) B("polishCopy").Click += delegate { CopyToClipboard(polishCandidateText, "已复制润色候选"); };
        if (B("polishToDirector") != null) B("polishToDirector").Click += delegate { SendPolishToDirector(); };
        if (B("polishApply") != null) B("polishApply").Click += delegate { ApplyPolishCandidate(); };

        // Wire V3.2.0 beta3 upgrade first-run optional onboarding overlay
        B("onboardTeach").Click += delegate { ShowFeatureGuide(); };
        if (B("onboardCloseBtn") != null) B("onboardCloseBtn").Click += delegate { DismissOnboarding(true); };
        if (B("onboardSkipBtn") != null) B("onboardSkipBtn").Click += delegate { DismissOnboarding(true); };
        if (B("onboardLocalBtn") != null) B("onboardLocalBtn").Click += delegate { CompleteOnboardingLocal(); };
        if (B("onboardOnlineBtn") != null) B("onboardOnlineBtn").Click += delegate { CompleteOnboardingOnline(); };
        if (B("onboardCopyLinksBtn") != null) B("onboardCopyLinksBtn").Click += delegate { CopyLocalDownloadLinks(); };
        if (B("onboardBrowseBtn") != null) B("onboardBrowseBtn").Click += delegate { BrowseOnboardingFolder(); };
        if (B("onboardRescanBtn") != null) B("onboardRescanBtn").Click += delegate { BackgroundQuickProbeTextAssets(); };

        // Wire V3.2.0 beta3 feature guide overlay (Theme menu + Director top bar)
        if (B("featureGuideBtn") != null) B("featureGuideBtn").Click += delegate { HideMenus(); ShowFeatureGuide(); };
        if (B("guideCloseBtn") != null) B("guideCloseBtn").Click += delegate { CloseFeatureGuide(); };
        if (B("guideOkBtn") != null) B("guideOkBtn").Click += delegate { CloseFeatureGuide(); };
        if (B("guideOpenDirectorBtn") != null) B("guideOpenDirectorBtn").Click += delegate {
            CloseFeatureGuide();
            if (!DirectorOpen && !OnboardingOpen) OpenDirector(false);
        };
        if (featureGuideOverlay != null)
        {
            featureGuideOverlay.MouseDown += (s, e) => {
                if (e.OriginalSource == s) { CloseFeatureGuide(); e.Handled = true; }
            };
        }

        // Load Director.xaml embedded resource cleanly (zero disk access)
        Stream xamlStream = Resource("Director.xaml");
        if (xamlStream != null && directorHost != null)
        {
            using (xamlStream)
                dirView = (FrameworkElement)XamlReader.Load(xamlStream);
            directorHost.Children.Clear();
            directorHost.Children.Add(dirView);
            dirModalOverlay = D<Grid>("dirModalOverlay");
            dirInput = DBox("dirInput");
            WireDirectorControls();
        }

        // Key routing after Themes.cs (scrim) and before App.cs (Generate Ctrl+Enter)
        win.PreviewKeyDown += (s, e) => {
            if (e.Handled) return;
            if (FeatureGuideOpen)
            {
                if (e.Key == Key.Escape)
                {
                    CloseFeatureGuide();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                }
                return;
            }
            if (OnboardingOpen)
            {
                if (e.Key == Key.Escape)
                {
                    DismissOnboarding(true);
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                }
                return;
            }
            if (!DirectorOpen) return;
            if (e.Key == Key.Escape)
            {
                if (DirectorModalOpen) CloseDirectorModal();
                else CloseDirector();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                // Always swallow Ctrl+Enter inside Director so main Studio NEVER submits image gen!
                e.Handled = true;
                if (!DirectorModalOpen && !TextWorking && Keyboard.FocusedElement == dirInput)
                    SendDirectorTurn(DirectorActionKind.Normal, false);
            }
        };

        SyncDirectorControlsFromSession();
        UpdateDirectorStatusUI();
    }

    // Called from win.Loaded ONLY when StudioSetup.Home exists on disk (safe in Smoke.exe).
    void EnsureDirectorLoaded()
    {
        if (StudioSetup.Active == null || string.IsNullOrWhiteSpace(StudioSetup.Home) || !Directory.Exists(StudioSetup.Home))
            return;
        EnsureDirectorInitializedOnDisk();
        if (directorSettings != null && !directorSettings.OnboardingCompleted)
            ShowDirectorOnboarding();
        if (directorSettings.Enabled && !IsRemoteProvider()) BackgroundQuickProbeTextAssets();
        if (directorSettings.OnboardingCompleted && !directorSettings.TutorialSeen && directorSettings.Enabled) ShowFeatureGuide();
    }

    void ShowDirectorOnboarding()
    {
        if (closing || onboardingOverlay == null) return;
        HideMenus();
        if (At<Grid>("zoom").Visibility == Visibility.Visible) Expand(false);
        onboardingOverlay.Visibility = Visibility.Visible;
        if (!directorSettings.Enabled) BackgroundQuickProbeTextAssets();
        UpdateOnboardingScanUI();
        if (Animate) Reveal(onboardingOverlay);
        SetAmbient();
    }

    void ShowFeatureGuide()
    {
        if (closing || featureGuideOverlay == null) return;
        HideMenus();
        if (At<Grid>("zoom").Visibility == Visibility.Visible) Expand(false);
        var openDirBtn = B("guideOpenDirectorBtn");
        if (openDirBtn != null) openDirBtn.Visibility = DirectorOpen || OnboardingOpen ? Visibility.Collapsed : Visibility.Visible;
        directorSettings.TutorialSeen = true;
        SaveDirectorSettingsQuietly();
        var scroll = At<ScrollViewer>("guideScroll");
        if (scroll != null) scroll.ScrollToHome();
        featureGuideOverlay.Visibility = Visibility.Visible;
        if (Animate) Reveal(featureGuideOverlay);
        SetAmbient();
    }

    void CloseFeatureGuide()
    {
        if (featureGuideOverlay != null) featureGuideOverlay.Visibility = Visibility.Collapsed;
        SetAmbient();
    }

    void UpdateOnboardingScanUI()
    {
        if (onboardingOverlay == null) return;
        TextBlock title = L("onboardScanTitle");
        TextBlock detail = L("onboardScanDetail");
        Button localBtn = B("onboardLocalBtn");
        if (title == null || detail == null || localBtn == null) return;

        TextEnvironmentScan scan = cachedTextScan;
        if (scan == null)
        {
            title.Text = "正在快速检测本机已有的 Qwen4 模型与 llama.cpp 运行库…";
            title.SetResourceReference(TextBlock.ForegroundProperty, "text");
            detail.Text = "仅只读探测，绝不重复下载，也不向低空间盘符复制 24 GB 模型。";
            localBtn.Content = "进入本地配置";
            return;
        }

        bool ready = LocalReady(scan);
        if (ready)
        {
            string originLabel = scan.Origin == AssetOriginKind.AppOwned ? "画室目录" : "外部原位复用 · 0 B 复制";
            title.Text = "✓ 已检测到本机 Qwen4 权重与 llama.cpp 运行库（" + originLabel + "）";
            title.SetResourceReference(TextBlock.ForegroundProperty, "mint");
            var sb = new StringBuilder();
            sb.Append("模型目录：").Append(string.IsNullOrWhiteSpace(scan.ModelsRoot) ? "已就绪" : scan.ModelsRoot);
            sb.Append("\n运行库：").Append(string.IsNullOrWhiteSpace(scan.RuntimeRoot) ? "已就绪" : scan.RuntimeRoot);
            sb.Append("   ·   已复用 ").Append(FormatHumanBytes(scan.ReusedBytes)).Append("，需下载 0 B");
            if (!scan.RepairReady) sb.Append("\nRepair LoRA 已关闭。");
            detail.Text = sb.ToString();
            localBtn.Content = "一键复用并启用";
        }
        else
        {
            title.Text = "未检测到完整的本地 Qwen4 模型与运行库";
            title.SetResourceReference(TextBlock.ForegroundProperty, "warning");
            var sb = new StringBuilder();
            sb.Append("已复用：").Append(FormatHumanBytes(scan.ReusedBytes));
            sb.Append("  ·  还需下载：").Append(FormatHumanBytes(scan.NeedDownloadBytes));
            if (scan.WeightsReady && !scan.RepairReady && directorSettings.RepairLora)
                sb.Append("\n默认启用 Repair LoRA。请补齐文件或在高级设置关闭修复。");
            else if (!string.IsNullOrWhiteSpace(scan.PairingWarning))
                sb.Append("\n提示：").Append(scan.PairingWarning);
            else
                sb.Append("\n下载后在高级设置选择运行库目录。ZIP 可在高级设置中校验部署。");
            detail.Text = sb.ToString();
            localBtn.Content = "进入本地配置";
        }
    }

    static string FormatHumanBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes >= 1000L * 1000L * 1000L)
            return (bytes / (1000.0 * 1000.0 * 1000.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        if (bytes >= 1000L * 1000L)
            return (bytes / (1000.0 * 1000.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (bytes / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
    }

    void DismissOnboarding(bool persist)
    {
        if (onboardingOverlay != null) onboardingOverlay.Visibility = Visibility.Collapsed;
        if (persist && directorSettings != null)
        {
            ++scanTicket;
            cachedTextScan = null;
            directorSettings.Enabled = false;
            directorSettings.TutorialSeen = true;
            directorSettings.OnboardingCompleted = true;
            SaveDirectorSettingsQuietly();
            Say("已跳过文字助手引导 · 随时可点击提示词框底部的「AI 润色」或「视觉导演」开启");
        }
        UpdateDirectorStatusUI();
        SetAmbient();
    }

    void CompleteOnboardingLocal()
    {
        if (directorSettings == null) return;
        ++scanTicket;
        string homePath = StudioSetup.Active != null ? StudioSetup.Home : "";
        string appTextEngine = string.IsNullOrWhiteSpace(homePath) ? "" : Path.Combine(homePath, "TextEngine");
        TextEnvironmentScan scan = cachedTextScan;
        if (scan != null)
        {
            if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
            {
                directorSettings.ModelsRoot = scan.ModelsRoot;
                directorSettings.ModelsOrigin = IsUnderDirectory(scan.ModelsRoot, appTextEngine) ? "app_owned" : "external";
            }
            if (!string.IsNullOrWhiteSpace(scan.RuntimeRoot))
            {
                directorSettings.RuntimeRoot = scan.RuntimeRoot;
                directorSettings.RuntimeOrigin = IsUnderDirectory(scan.RuntimeRoot, appTextEngine) ? "app_owned" : "external";
            }
        }
        bool teach = !directorSettings.Enabled || !directorSettings.TutorialSeen;
        directorSettings.Provider = "local";
        directorSettings.Enabled = true;
        directorSettings.OnboardingCompleted = true;
        SaveDirectorSettingsQuietly();
        if (onboardingOverlay != null) onboardingOverlay.Visibility = Visibility.Collapsed;
        UpdateLocalSummaryText();
        UpdateDirectorStatusUI();
        SetAmbient();

        if (LocalReady(scan))
        {
            Say("AI 视觉导演已就绪（本地 Qwen4 原位复用 · 0 B 复制）");
        }
        else
        {
            OpenDirector(true);
            ShowDirectorBanner("请定位或下载 Qwen4 权重与 llama.cpp 运行包，或切换到在线兼容 API。", false);
        }
    if (teach) ShowFeatureGuide();
    }

    void CompleteOnboardingOnline()
    {
        if (directorSettings != null)
        {
            if (!directorSettings.Enabled) directorSettings.TutorialSeen = false;
            directorSettings.Enabled = true;
            directorSettings.OnboardingCompleted = true;
            SaveDirectorSettingsQuietly();
        }
        if (onboardingOverlay != null) onboardingOverlay.Visibility = Visibility.Collapsed;
        SetAmbient();
        OpenDirector(true);
        SwitchProvider(true);
        if (!directorSettings.TutorialSeen) ShowFeatureGuide();
    }

    async void BrowseOnboardingFolder()
    {
        try
        {
            string picked = null;
            using (var dlg = new Forms.FolderBrowserDialog
            {
                Description = "选择包含 Qwen4 权重（双分片）或 llama.cpp 运行包的目录（原位复用，不复制权重）",
                ShowNewFolderButton = false
            })
            {
                if (dlg.ShowDialog(new Win32Owner(new WindowInteropHelper(win).Handle)) != Forms.DialogResult.OK)
                    return;
                picked = dlg.SelectedPath;
            }
            if (L("onboardScanTitle") != null) L("onboardScanTitle").Text = "正在扫描所选目录…";
            string homePath = StudioSetup.Home;
            string dl = StudioSetup.Active.Downloads ?? "";
            int ticket = ++scanTicket;
            var scan = await ScanPickedAsync(picked, homePath, dl);
            if (closing || ticket != scanTicket || !OnboardingOpen) return;
            cachedTextScan = scan;
            UpdateOnboardingScanUI();
            UpdateDirectorStatusUI();
        }
        catch (Exception ex)
        {
            if (L("onboardScanDetail") != null) L("onboardScanDetail").Text = "扫描目录失败：" + ex.Message;
        }
    }

    void EnsureDirectorInitializedOnDisk()
    {
        if (directorDiskInitialized) return;
        if (StudioSetup.Active == null || string.IsNullOrWhiteSpace(StudioSetup.Home) || !Directory.Exists(StudioSetup.Home))
            return;
        directorDiskInitialized = true;
        try { TextBackend.SweepOrphanSessions(StudioSetup.Data); } catch (Exception) { }
        try { promptCatalog.EnsureUserCopiesProvisioned(); } catch (Exception) { }
        RefreshPresetFileCombo();
    }

    async void BackgroundQuickProbeTextAssets()
    {
        try
        {
            string homePath = StudioSetup.Home;
            string dl = StudioSetup.Active.Downloads ?? "";
            string mRoot = directorSettings.ModelsRoot ?? "";
            string rRoot = directorSettings.RuntimeRoot ?? "";
            int ticket = ++scanTicket;
            var scan = await Task.Run(() => TextAssets.ProbeQuick(homePath, dl, mRoot, rRoot));
            if (closing || ticket != scanTicket || (!directorSettings.Enabled && !OnboardingOpen)) return;
            cachedTextScan = scan;

            // Auto-adopt External ready models only when onboarding is already completed;
            // during first-run upgrade onboarding, display detected paths in the card for explicit 1-click confirmation.
            if (directorSettings.Enabled && directorSettings.OnboardingCompleted)
            {
                if (scan != null && scan.WeightsReady && string.IsNullOrWhiteSpace(directorSettings.ModelsRoot) && !string.IsNullOrWhiteSpace(scan.ModelsRoot))
                {
                    directorSettings.ModelsRoot = scan.ModelsRoot;
                    directorSettings.ModelsOrigin = scan.Origin == AssetOriginKind.AppOwned ? "app_owned" : "external";
                }
                if (scan != null && scan.AnyRuntimeReady && string.IsNullOrWhiteSpace(directorSettings.RuntimeRoot) && !string.IsNullOrWhiteSpace(scan.RuntimeRoot))
                {
                    directorSettings.RuntimeRoot = scan.RuntimeRoot;
                    directorSettings.RuntimeOrigin = scan.Origin == AssetOriginKind.AppOwned ? "app_owned" : "external";
                }
            }
            UpdateOnboardingScanUI();
            UpdateLocalSummaryText();
            UpdateDirectorStatusUI();
        }
        catch (Exception) { }
    }

    void WireDirectorControls()
    {
        // Header
        DB("dirBack").Click += delegate { CloseDirector(); };
        if (DB("dirGuideBtn") != null) DB("dirGuideBtn").Click += delegate { ShowFeatureGuide(); };
        DB("dirUnloadBtn").Click += delegate { ManualUnloadLocalModel(); };
        DB("dirNewBtn").Click += delegate { NewDirectorSession(); };
        DB("dirAdvancedToggle").Click += delegate { ToggleDirectorAdvanced(); };
        DB("dirControlsToggle").Click += delegate {
            narrowDirectorControlsOpen = !narrowDirectorControlsOpen;
            UpdateDirectorLayout();
        };

        // 5 Mode buttons
        DB("dirMode1").Click += delegate { SwitchDirectorMode(DirectorMode.FreeChat); };
        DB("dirMode2").Click += delegate { SwitchDirectorMode(DirectorMode.TextToImage); };
        DB("dirMode3").Click += delegate { SwitchDirectorMode(DirectorMode.ImageToImage); };
        DB("dirMode4").Click += delegate { SwitchDirectorMode(DirectorMode.Proposal); };
        DB("dirMode5").Click += delegate { SwitchDirectorMode(DirectorMode.Studio); };

        // 3 Independent Discrete Liquid Glass Sliders
        creativitySlider = new DiscreteSlider(this, D<Grid>("dirCreativitySlider"), CreativityLabels, 1, val => {
            if (syncingDirectorUi) return;
            directorSession.SetCreativity(val);
            directorSettings.DefaultCreativity = val;
            SaveDirectorSettingsQuietly();
            UpdateSliderReadouts();
        });
        intensitySlider = new DiscreteSlider(this, D<Grid>("dirIntensitySlider"), IntensityLabels, 0, val => {
            if (syncingDirectorUi) return;
            directorSession.SetIntensity(val, val == 0 ? IntensitySourceKind.Auto : IntensitySourceKind.Manual);
            directorSettings.DefaultIntensity = val;
            SaveDirectorSettingsQuietly();
            UpdateSliderReadouts();
        });
        lengthSlider = new DiscreteSlider(this, D<Grid>("dirLengthSlider"), LengthLabels, 1, val => {
            if (syncingDirectorUi) return;
            directorSession.SetLengthLevel(val);
            directorSettings.DefaultLengthLevel = val;
            SaveDirectorSettingsQuietly();
            syncingDirectorUi = true;
            try { DBox("dirCustomLength").Text = ""; } finally { syncingDirectorUi = false; }
            UpdateSliderReadouts();
        });

        DBox("dirCustomLength").TextChanged += delegate {
            if (syncingDirectorUi) return;
            string raw = (DBox("dirCustomLength").Text ?? "").Trim();
            if (raw.Length == 0)
            {
                directorSession.SetCustomLength(0);
                UpdateSliderReadouts();
                return;
            }
            int parsed;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 1 && parsed <= 2000)
            {
                directorSession.SetCustomLength(parsed);
                UpdateSliderReadouts();
                ShowDirectorBanner("",false);
            }
            else ShowDirectorBanner("自定义长度必须为 1–2000。",true);
        };
        DB("dirCustomLengthClear").Click += delegate {
            directorSession.SetCustomLength(0);
            syncingDirectorUi = true;
            try { DBox("dirCustomLength").Text = ""; } finally { syncingDirectorUi = false; }
            UpdateSliderReadouts();
        };

        // Style, Output Language, System Preset dropdowns
        DC("dirStyleCombo").ItemsSource = StylePresets;
        DC("dirStyleCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirStyleCombo").SelectedIndex;
            bool custom = idx == StylePresets.Length - 1;
            D<Border>("dirCustomStyleBox").Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            if (!custom && idx >= 0)
            {
                directorSession.SetStyle(StylePresets[idx]);
                directorSettings.DefaultStyle = StylePresets[idx];
                SaveDirectorSettingsQuietly();
            }
            else if (custom)
            {
                string customVal = (DBox("dirCustomStyle").Text ?? "").Trim();
                if (customVal.Length > 0) directorSession.SetStyle(customVal);
                DBox("dirCustomStyle").Focus();
            }
        };
        DBox("dirCustomStyle").TextChanged += delegate {
            if (syncingDirectorUi) return;
            string v = (DBox("dirCustomStyle").Text ?? "").Trim();
            directorSession.SetStyle(v.Length > 0 ? v : "自动");
        };

        DC("dirLangCombo").ItemsSource = OutputLangLabels;
        DC("dirLangCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirLangCombo").SelectedIndex;
            if (idx >= 0 && idx < OutputLangKeys.Length)
            {
                directorSession.SetOutputLanguage(OutputLangKeys[idx]);
                directorSettings.DefaultOutputLanguage = OutputLangKeys[idx];
                SaveDirectorSettingsQuietly();
                UpdateSliderReadouts();
            }
        };

        DC("dirPresetCombo").ItemsSource = new[] { "09 · 中文主预设", "04 · 英文主预设", "0 · 关闭预设" };
        DC("dirPresetCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirPresetCombo").SelectedIndex;
            int preset = idx == 1 ? 4 : idx == 2 ? 0 : 9;
            directorSession.SetPreset(preset);
            directorSettings.DefaultPreset = preset;
            directorSettings.DefaultSystemLanguage = directorSession.State.SystemLanguage;
            SaveDirectorSettingsQuietly();
            UpdateDirectorHeaderSummary();
            UpdateDirectorActionStates();
        };

        // L3 Provider Switch
        DB("dirProvLocal").Click += delegate { SwitchProvider(false); };
        DB("dirProvRemote").Click += delegate { SwitchProvider(true); };
        DB("dirDisable").Click += delegate {
            if (TextWorking) return;
            DismissPolishCard();
            Array.Clear(polishCards,0,polishCards.Length);
            directorSettings.Enabled = false;
            directorSettings.TutorialSeen = true;
            directorSettings.OnboardingCompleted = true;
            SaveDirectorSettingsQuietly();
            ++scanTicket;
            cachedTextScan = null;
            CloseDirector();
            coordinator.UnloadLocalTextAsync("禁用助手").ContinueWith(t => { var ignored = t.Exception; },TaskContinuationOptions.OnlyOnFaulted);
            UpdateDirectorStatusUI();
            Say("文字助手已关闭，点击视觉导演可重新启用");
        };
        DB("dirApprove").Click += delegate { CommitRemoteSettingsFromUi(); ApproveEndpoint(); };
        DB("dirInstallZip").Click += delegate { InstallRuntimeZips(); };
        DB("dirRuntimeFolder").Click += delegate { BrowseAndScanLocalModels(true); };

        // L3 Local Assets & Runtime
        DB("dirConfigureLocalBtn").Click += delegate { BrowseAndScanLocalModels(); };
        DB("dirVerifyLocalBtn").Click += delegate { VerifyLocalAssetsFullAsync(); };
        DB("dirCopyLinksBtn").Click += delegate { CopyLocalDownloadLinks(); };

        DC("dirCtxCombo").ItemsSource = ContextChoices.Select(c => c.ToString(CultureInfo.InvariantCulture)).ToArray();
        DC("dirCtxCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirCtxCombo").SelectedIndex;
            if (idx < 0 || idx >= ContextChoices.Length) return;
            int ctx = ContextChoices[idx];
            bool needReload = directorSession.SetContext(ctx);
            directorSettings.Context = ctx;
            directorSettings.ChatLimit = directorSession.State.ChatLimit;
            syncingDirectorUi = true;
            try { DBox("dirChatLimitBox").Text = directorSession.State.ChatLimit.ToString(CultureInfo.InvariantCulture); }
            finally { syncingDirectorUi = false; }
            SaveDirectorSettingsQuietly();
            if (needReload && llamaClient.IsReady) ShowDirectorBanner("上下文已改为 " + ctx + "，下次发送将自动重载本地模型。", false);
        };

        DBox("dirChatLimitBox").LostFocus += delegate { CommitRuntimeFromUi(); };
        DC("dirAutoContCombo").ItemsSource = new[] { "按模式默认（仅自由聊天开）", "强制开启（最多 2 轮）", "强制关闭" };
        DC("dirAutoContCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirAutoContCombo").SelectedIndex;
            directorSession.SetAutoContinue(idx == 1 ? (bool?)true : idx == 2 ? (bool?)false : null);
        };

        DC("dirKvCombo").ItemsSource = KvChoices;
        DC("dirKvCombo").SelectionChanged += delegate { if (!syncingDirectorUi) CommitRuntimeFromUi(); };
        DC("dirBackendCombo").ItemsSource = BackendChoices;
        DC("dirBackendCombo").SelectionChanged += delegate { if (!syncingDirectorUi) CommitRuntimeFromUi(); };
        DBox("dirLayersBox").LostFocus += delegate { if (!syncingDirectorUi) CommitRuntimeFromUi(); };
        D<CheckBox>("dirRepairCheck").Click += delegate { if (!syncingDirectorUi) CommitRuntimeFromUi(); };

        DC("dirIdleCombo").ItemsSource = IdleLabels;
        DC("dirIdleCombo").SelectionChanged += delegate {
            if (syncingDirectorUi) return;
            int idx = DC("dirIdleCombo").SelectedIndex;
            if (idx < 0 || idx >= IdleChoices.Length) return;
            int secs = IdleChoices[idx];
            directorSettings.IdleUnloadSeconds = secs;
            coordinator.UpdateIdleTimeout(secs);
            SaveDirectorSettingsQuietly();
        };

        // L3 Remote OpenAI Settings
        DC("dirOnlineCtxCombo").ItemsSource = ContextChoices.Select(c => c.ToString(CultureInfo.InvariantCulture)).ToArray();
        DBox("dirOnlineUrlBox").LostFocus += delegate { CommitRemoteSettingsFromUi(); };
        DBox("dirOnlineModelBox").LostFocus += delegate { CommitRemoteSettingsFromUi(); };
        DBox("dirOnlineTimeoutBox").LostFocus += delegate { CommitRemoteSettingsFromUi(); };
        DC("dirOnlineCtxCombo").SelectionChanged += delegate { if (!syncingDirectorUi) CommitRemoteSettingsFromUi(); };
        D<CheckBox>("dirOnlineSendSeedCheck").Click += delegate { if (!syncingDirectorUi) CommitRemoteSettingsFromUi(); };

        var keyBox = D<PasswordBox>("dirOnlineKeyBox");
        keyBox.PasswordChanged += delegate {
            if (syncingDirectorUi) return;
            string k = keyBox.Password ?? "";
            secretStore.SetSessionKey(k);
            if (D<CheckBox>("dirOnlineRememberCheck").IsChecked == true)
            {
                try
                {
                    if (String.IsNullOrWhiteSpace(k)) secretStore.ClearAllKeys();
                    else secretStore.SavePersistedKey(k);
                }
                catch (Exception) { DL("dirOnlineStatusText").Text = "保存密钥失败，请检查本机配置目录。"; }
            }
            UpdateDirectorStatusUI();
        };
        D<CheckBox>("dirOnlineRememberCheck").Click += delegate {
            if (syncingDirectorUi) return;
            bool remember = D<CheckBox>("dirOnlineRememberCheck").IsChecked == true;
            directorSettings.OnlineRememberKey = remember;
            if (remember)
            {
                string key = secretStore.GetEffectiveKey();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    try { secretStore.SavePersistedKey(key); DL("dirOnlineStatusText").Text = "密钥已通过本机 DPAPI 加密保存。"; }
                    catch (Exception ex) { DL("dirOnlineStatusText").Text = "加密保存失败：" + ex.Message; }
                }
                else
                {
                    DL("dirOnlineStatusText").Text = "输入 API 密钥后将自动通过 DPAPI 本机加密保存。";
                }
            }
            else
            {
                // Unchecking deletes persisted file while keeping RAM session key!
                secretStore.DeletePersistedKeyOnly();
                DL("dirOnlineStatusText").Text = "已删除磁盘加密文件，当前密钥仅保留在本次会话内存中。";
            }
            SaveDirectorSettingsQuietly();
        };
        DB("dirOnlineClearKeyBtn").Click += delegate {
            secretStore.ClearAllKeys();
            syncingDirectorUi = true;
            try
            {
                D<PasswordBox>("dirOnlineKeyBox").Password = "";
                D<CheckBox>("dirOnlineRememberCheck").IsChecked = false;
            }
            finally { syncingDirectorUi = false; }
            directorSettings.OnlineRememberKey = false;
            SaveDirectorSettingsQuietly();
            DL("dirOnlineStatusText").Text = "已彻底清除内存与磁盘中的 API 密钥。";
            UpdateDirectorStatusUI();
        };
        DB("dirOnlineTestBtn").Click += delegate { TestRemoteConnectionAsync(); };

        // L3 Sampling (isolated from image Pro tuning)
        foreach (string id in new[] { "dirTempBox", "dirTopPBox", "dirTopKBox", "dirMinPBox", "dirRepeatBox", "dirSeedBox" })
            DBox(id).LostFocus += delegate { CommitSamplingFromUi(); };
        DB("dirResetSamplingBtn").Click += delegate {
            directorSession.SetSampling(new SamplingParams());
            SyncSamplingBoxes();
            ShowDirectorBanner("已恢复默认文字采样参数（Temp 0.85 · Top-P 0.95 · Top-K 40 · Seed 314）。", false);
        };

        // L3 Presets Manager
        DB("dirEditPresetBtn").Click += delegate { EditSelectedPresetFile(); };
        DB("dirReloadPresetsBtn").Click += delegate { ReloadPresetsWithReport(); };
        DB("dirDiffPresetBtn").Click += delegate { ShowSelectedPresetDiff(); };
        DB("dirRestorePresetBtn").Click += delegate { RestoreSelectedPresetFactory(); };
        DB("dirCheckConflictsBtn").Click += delegate { ShowPresetConflictsModal(); };

        // L3 Inspector & Export
        DB("dirViewComposedBtn").Click += delegate { ShowComposedRulesModal(); };
        DB("dirViewParamsBtn").Click += delegate { ShowCurrentParamsModal(); };
        DB("dirPreviewReqBtn").Click += delegate { TriggerPreviewRequest(); };
        DB("dirViewLastReqBtn").Click += delegate { ShowLastRequestsModal(); };
        DB("dirViewRouteBtn").Click += delegate { ShowArchitectureModal(); };
        DB("dirViewTokensBtn").Click += delegate { TriggerTokenBreakdown(); };
        DB("dirExportReqBtn").Click += delegate { TriggerSanitizedExport(); };

        // L4 Lock Bar
        DBox("dirLockInput").TextChanged += delegate {
            if (syncingDirectorUi) return;
            string t = DBox("dirLockInput").Text ?? "";
            directorSession.SetLockedText(t);
            D<Border>("dirLockBadge").Visibility = string.IsNullOrWhiteSpace(t) ? Visibility.Collapsed : Visibility.Visible;
        };
        DB("dirLockClear").Click += delegate {
            DBox("dirLockInput").Text = "";
            directorSession.SetLockedText("");
            D<Border>("dirLockBadge").Visibility = Visibility.Collapsed;
        };

        // L4 Branches, Proposals, Compares, Chips
        DB("dirSaveBranch").Click += delegate { PromptSaveBranch(); };
        DB("dirRestoreBranch").Click += delegate { RestoreSelectedBranch(); };
        DB("dirProposalBtn").Click += delegate { SendDirectorTurn(DirectorActionKind.Proposal, false); };
        DB("dirCompareOutBtn").Click += delegate { RunDirectorCompare("输出"); };
        DB("dirCompareSysBtn").Click += delegate { RunDirectorCompare("系统"); };
        DB("dirClearProposalBtn").Click += delegate {
            directorSession.ClearSelectedProposal();
            SyncDirectorControlsFromSession();
            RebuildDirectorFeed();
        };
        DB("dirUnconfirmBtn").Click += delegate {
            directorSession.Unconfirm();
            RebuildDirectorFeed();
            SyncStateChips();
            UpdateDirectorActionStates();
        };

        // Chat Feed scroll tracking
        var scroll = D<ScrollViewer>("dirFeedScroll");
        scroll.ScrollChanged += (s, e) => {
            double gap = scroll.ExtentHeight - scroll.ViewportHeight - scroll.VerticalOffset;
            if (e.ExtentHeightChange == 0)
                userPinnedFeedBottom = gap <= 28;
            else if (userPinnedFeedBottom)
                scroll.ScrollToEnd();
            DB("dirScrollBottom").Visibility = (!userPinnedFeedBottom && scroll.ScrollableHeight > 40) ? Visibility.Visible : Visibility.Collapsed;
        };
        DB("dirScrollBottom").Click += delegate {
            userPinnedFeedBottom = true;
            scroll.ScrollToEnd();
            DB("dirScrollBottom").Visibility = Visibility.Collapsed;
        };

        // Multiline IME-safe input
        dirInput.TextChanged += delegate {
            DL("dirInputHint").Visibility = string.IsNullOrEmpty(dirInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        };
        DB("dirSend").Click += delegate { SendDirectorTurn(DirectorActionKind.Normal, false); };
        DB("dirStop").Click += delegate { CancelActiveTextUi(); };

        // Bottom action bar
        DB("dirRetryBtn").Click += delegate { RetryLastDirectorTurn(); };
        DB("dirUndoBtn").Click += delegate { UndoLastDirectorTurn(); };
        DB("dirContinueBtn").Click += delegate { SendDirectorTurn(DirectorActionKind.ManualContinue, false); };
        DB("dirConfirmBtn").Click += delegate { ToggleConfirmLatestDraft(); };
        DB("dirFinalDraftBtn").Click += delegate { SendDirectorTurn(DirectorActionKind.FinalDraft, false); };
        DB("dirCopyBtn").Click += delegate {
            var st = directorSession.State;
            var last = st.History.LastOrDefault();
            CopyToClipboard(last != null && last.WasProposalTurn && st.SelectedProposalTurnId == last.DraftId
                ? st.SelectedProposal : directorSession.LatestDraftText, "已复制");
        };
        DB("dirApplyBtn").Click += delegate { ApplyDirectorDraftToStudio(false); };
        DB("dirApplyGenBtn").Click += delegate { ApplyDirectorDraftToStudio(true); };

        // Inner Modal buttons
        DB("dirModalClose").Click += delegate { CloseDirectorModal(); };
        DB("dirModalCopy").Click += delegate { CopyToClipboard(activeModalCopyText, "已复制弹窗内容"); };
        DB("dirModalPrimary").Click += delegate {
            Action act = modalPrimaryAction;
            if (act != null) act();
            else CloseDirectorModal();
        };
        DB("dirModalSecondary").Click += delegate {
            Action act = modalSecondaryAction;
            if (act != null) act();
            else CloseDirectorModal();
        };
        dirModalOverlay.MouseDown += (s, e) => {
            if (e.OriginalSource == dirModalOverlay)
            {
                CloseDirectorModal();
                e.Handled = true;
            }
        };
    }

    // ---- Open / Close / Responsive Layout / Theme & Motion Sync ----

    void OpenDirector(bool expandAdvanced)
    {
        if (closing || directorHost == null || dirView == null) return;
        if (!directorSettings.Enabled) { ShowDirectorOnboarding(); return; }
        EnsureDirectorInitializedOnDisk();
        if (At<Grid>("zoom").Visibility == Visibility.Visible) Expand(false);
        HideMenus();

        directorHost.Visibility = Visibility.Visible;
        At<Grid>("workspace").Visibility = Visibility.Collapsed;
        At<Grid>("workspace").IsEnabled = false;
        if (At<Border>("statusBar") != null) At<Border>("statusBar").Visibility = Visibility.Collapsed;
        At<StackPanel>("modes").IsEnabled = false;

        if (!expandAdvanced && !directorOpActive) narrowDirectorControlsOpen = false;
        if (expandAdvanced)
        {
            D<StackPanel>("dirAdvancedPanel").Visibility = Visibility.Visible;
            DB("dirAdvancedToggle").Content = "高级设置 ▴";
            if (!narrowDirectorControlsOpen) narrowDirectorControlsOpen = true;
        }

        SyncDirectorControlsFromSession();
        RefreshPresetFileCombo();
        UpdateLocalSummaryText();
        if (!directorOpActive) RebuildDirectorFeed();
        UpdateDirectorLayout();
        UpdateDirectorStatusUI();
        if (Animate) Reveal(dirView);
        SetAmbient();
        if (dirInput != null && dirInput.IsEnabled) dirInput.Focus();
    }

    void CloseDirector()
    {
        if (!DirectorOpen) return;
        CloseDirectorModal();
        directorHost.Visibility = Visibility.Collapsed;
        At<Grid>("workspace").Visibility = Visibility.Visible;
        At<Grid>("workspace").IsEnabled = At<Grid>("zoom").Visibility != Visibility.Visible;
        if (At<Border>("statusBar") != null) At<Border>("statusBar").Visibility = Visibility.Visible;
        Refresh();
        SetAmbient();
        Box("prompt").Focus();
    }

    void ToggleDirectorAdvanced()
    {
        var panel = D<StackPanel>("dirAdvancedPanel");
        bool next = panel.Visibility != Visibility.Visible;
        panel.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
        DB("dirAdvancedToggle").Content = next ? "高级设置 ▴" : "高级设置 ▾";
        if (next)
        {
            narrowDirectorControlsOpen = true;
            UpdateDirectorLayout();
            RefreshPresetFileCombo();
            UpdateLocalSummaryText();
        }
    }

    void UpdateDirectorLayout()
    {
        if (dirView == null) return;
        double width = win.ActualWidth > 0 ? win.ActualWidth : win.Width;
        bool narrow = width < 1060;

        var leftCol = D<ColumnDefinition>("dirLeftCol");
        var gapCol = D<ColumnDefinition>("dirGapCol");
        var ctrlScroll = D<ScrollViewer>("dirControlScroll");
        var stage = D<Border>("dirStagePane");
        var toggle = DB("dirControlsToggle");

        DL("dirModeSummary").Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ((Border)DL("dirBranchChip").Parent).Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        DL("dirTextEnginePill").MaxWidth = narrow ? 138 : 210;
        DL("dirTextEnginePill").TextTrimming = TextTrimming.CharacterEllipsis;
        ctrlScroll.SetResourceReference(Control.BackgroundProperty, "pop");
        Panel.SetZIndex(ctrlScroll, 5);
        if (narrow)
        {
            leftCol.Width = new GridLength(0);
            gapCol.Width = new GridLength(0);
            Grid.SetColumn(ctrlScroll, 2);
            Grid.SetRow(ctrlScroll, 1);
            ctrlScroll.MaxHeight = double.PositiveInfinity;
            ctrlScroll.Margin = new Thickness(0);
            ctrlScroll.Visibility = narrowDirectorControlsOpen ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(stage, 2);
            Grid.SetRow(stage, 1);
            stage.IsEnabled = !narrowDirectorControlsOpen;
            toggle.Visibility = Visibility.Visible;
            toggle.Content = narrowDirectorControlsOpen ? "参数面板 ▴" : "参数面板 ▾";
        }
        else
        {
            leftCol.Width = new GridLength(width < 1200 ? 324 : 348);
            gapCol.Width = new GridLength(12);
            Grid.SetColumn(ctrlScroll, 0);
            Grid.SetRow(ctrlScroll, 1);
            ctrlScroll.MaxHeight = double.PositiveInfinity;
            ctrlScroll.Margin = new Thickness(0);
            ctrlScroll.Visibility = Visibility.Visible;
            stage.IsEnabled = true;
            Grid.SetColumn(stage, 2);
            Grid.SetRow(stage, 1);
            toggle.Visibility = Visibility.Collapsed;
        }
    }

    void RefreshDirectorTheme()
    {
        if (dirView == null) return;
        UpdateModeButtonStyles();
        UpdateProviderButtonStyles();
        if (creativitySlider != null) creativitySlider.UpdateVisual(false);
        if (intensitySlider != null) intensitySlider.UpdateVisual(false);
        if (lengthSlider != null) lengthSlider.UpdateVisual(false);
    }

    void RefreshDirectorMotion()
    {
        if (creativitySlider != null) creativitySlider.UpdateVisual(false);
        if (intensitySlider != null) intensitySlider.UpdateVisual(false);
        if (lengthSlider != null) lengthSlider.UpdateVisual(false);
    }

    void RefreshDirectorImageStatus()
    {
        if (dirView == null) return;
        UpdateDirectorActionStates();
        var pill = DL("dirImageEnginePill");
        if (pill == null) return;
        if (sending || job != null)
        {
            pill.Text = "画室引擎 · 生图中";
            pill.SetResourceReference(TextBlock.ForegroundProperty, "warning");
        }
        else if (online)
        {
            pill.Text = "画室引擎 · 就绪";
            pill.SetResourceReference(TextBlock.ForegroundProperty, "dim");
        }
        else if (failed)
        {
            pill.Text = "画室引擎 · 未连接";
            pill.SetResourceReference(TextBlock.ForegroundProperty, "warning");
        }
        else
        {
            pill.Text = "画室引擎 · 启动中";
            pill.SetResourceReference(TextBlock.ForegroundProperty, "dim");
        }
    }

    void OnCoordinatorStateChanged()
    {
        if (closing || win.Dispatcher.HasShutdownStarted) return;
        win.Dispatcher.BeginInvoke(new Action(() => {
            if (closing) return;
            UpdateDirectorStatusUI();
            SetAmbient();
            if (B("manage") != null)
                B("manage").IsEnabled = !(sending || job != null || imageHandoffPending) && !TextWorking;
        }));
    }

    bool IsRemoteProvider()
    {
        return directorSettings != null && string.Equals(directorSettings.Provider, "remote", StringComparison.OrdinalIgnoreCase);
    }

    bool IsActiveProviderUnconfigured()
    {
        if (!directorSettings.Enabled) return true;
        if (IsRemoteProvider())
            return remoteClient == null || !remoteClient.IsReady;
        var scan = GetCachedOrQuickAssets();
        return !LocalReady(scan);
    }

    void UpdateDirectorStatusUI()
    {
        bool remote = IsRemoteProvider();
        bool unconfigured = IsActiveProviderUnconfigured();
        var ts = coordinator != null ? coordinator.TextState : TextEngineState.Stopped;
        int idleRem = coordinator != null ? coordinator.IdleRemainingSeconds : 0;

        string shortLabel;
        string longLabel;
        string toneKey = "dim";

        if (!directorSettings.Enabled)
        {
            shortLabel = longLabel = "文字助手已关闭";
        }
        else if (unconfigured && !TextWorking)
        {
            shortLabel = remote ? "在线 API · 待配置" : "文字 · 待配置";
            longLabel = remote ? "在线 API · 未完成配置" : "文字引擎 · 未配置";
            toneKey = "warning";
        }
        else if (ts == TextEngineState.Loading)
        {
            shortLabel = "文字 · 加载中";
            longLabel = "文字引擎 · 加载模型中…";
            toneKey = "warning";
        }
        else if (ts == TextEngineState.Generating || inlinePolishActive || directorOpActive)
        {
            shortLabel = remote ? "在线 · 生成中" : "文字 · 生成中";
            longLabel = remote ? "在线 API · 生成中…" : "文字引擎 · 生成中…";
            toneKey = "mint";
        }
        else if (ts == TextEngineState.Cancelling || ts == TextEngineState.Stopping)
        {
            shortLabel = "文字 · 停止中";
            longLabel = "文字引擎 · 正在停止…";
            toneKey = "warning";
        }
        else if (remote)
        {
            shortLabel = "在线 API · 就绪";
            longLabel = "在线 API · " + (remoteClient != null ? remoteClient.DisplayModelName : "已配置");
            toneKey = "mint";
        }
        else if (llamaClient != null && llamaClient.IsReady)
        {
            shortLabel = idleRem > 0 ? ("Qwen4 · " + idleRem + "s") : "Qwen4 · 已加载";
            longLabel = idleRem > 0
                ? ("本地 Qwen4 · 就绪（空闲 " + idleRem + "s 后卸载）")
                : "本地 Qwen4 · 已加载";
            toneKey = "mint";
        }
        else
        {
            shortLabel = "本地 Qwen4 · 待机";
            longLabel = "本地 Qwen4 · 待机（按需加载）";
            toneKey = "dim";
        }

        string pillLabel;
        if (!directorSettings.Enabled) pillLabel = "已关闭";
        else if (unconfigured && !TextWorking) pillLabel = "待配置";
        else if (ts == TextEngineState.Loading) pillLabel = "加载中";
        else if (ts == TextEngineState.Generating || inlinePolishActive || directorOpActive) pillLabel = "生成中";
        else if (ts == TextEngineState.Cancelling || ts == TextEngineState.Stopping) pillLabel = "停止中";
        else if (remote) pillLabel = "在线";
        else if (llamaClient != null && llamaClient.IsReady) pillLabel = idleRem > 0 ? ("Qwen4 · " + idleRem + "s") : "Qwen4";
        else pillLabel = "Qwen4";

        var dot = At<System.Windows.Shapes.Ellipse>("aiStatusDot");
        if (dot != null) dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, toneKey);

        if (B("aiProviderPill") != null)
        {
            B("aiProviderPill").Content = pillLabel;
            B("aiProviderPill").ToolTip = longLabel + " · 点击进入导演设置";
            B("aiProviderPill").SetResourceReference(Control.ForegroundProperty, toneKey);
        }
        if (L("llmStatus") != null)
        {
            L("llmStatus").Text = shortLabel;
            L("llmStatus").ToolTip = longLabel;
            L("llmStatus").SetResourceReference(TextBlock.ForegroundProperty, toneKey);
        }
        if (dirView != null)
        {
            D<StackPanel>("dirRemoteSettings").IsEnabled = !TextWorking;
            DB("dirDisable").IsEnabled = !TextWorking;
            DB("dirApprove").Visibility = Approved() ? Visibility.Collapsed : Visibility.Visible;
            DL("dirTextEnginePill").Text = longLabel;
            D<PasswordBox>("dirOnlineKeyBox").IsEnabled = Approved();
            D<CheckBox>("dirOnlineRememberCheck").IsEnabled = Approved();
            DL("dirTextEnginePill").SetResourceReference(TextBlock.ForegroundProperty, toneKey);
            DB("dirUnloadBtn").Visibility = remote ? Visibility.Collapsed : Visibility.Visible;
            DB("dirUnloadBtn").IsEnabled = !remote && !TextWorking && llamaClient != null && llamaClient.IsReady;
            DL("dirEffectiveRuntime").Text = "实际运行配置：" + (llamaClient != null ? llamaClient.EffectiveBackendSummary : "未加载");
            UpdateDirectorActionStates();
        }
    }

    // ---- Sync Director UI <-> DirectorSession & DirectorSettings ----

    void SyncDirectorControlsFromSession()
    {
        if (dirView == null || directorSession == null) return;
        syncingDirectorUi = true;
        try
        {
            var st = directorSession.State;
            UpdateModeButtonStyles();
            UpdateModeNoticeBanner();
            UpdateDirectorHeaderSummary();

            if (creativitySlider != null) creativitySlider.SetValue(st.Creativity, false);
            if (intensitySlider != null) intensitySlider.SetValue(st.Intensity, false);
            if (lengthSlider != null) lengthSlider.SetValue(st.LengthLevel, false);
            DBox("dirCustomLength").Text = st.CustomLength > 0 ? st.CustomLength.ToString(CultureInfo.InvariantCulture) : "";
            UpdateSliderReadouts();

            // Style
            int styleIdx = Array.IndexOf(StylePresets, st.Style);
            if (styleIdx >= 0 && styleIdx < StylePresets.Length - 1)
            {
                DC("dirStyleCombo").SelectedIndex = styleIdx;
                D<Border>("dirCustomStyleBox").Visibility = Visibility.Collapsed;
            }
            else
            {
                DC("dirStyleCombo").SelectedIndex = StylePresets.Length - 1;
                D<Border>("dirCustomStyleBox").Visibility = Visibility.Visible;
                DBox("dirCustomStyle").Text = st.Style ?? "";
            }

            // Output language
            int langIdx = Array.IndexOf(OutputLangKeys, st.OutputLanguage);
            DC("dirLangCombo").SelectedIndex = langIdx >= 0 ? langIdx : 0;

            // Preset
            DC("dirPresetCombo").SelectedIndex = st.Preset == 4 ? 1 : st.Preset == 0 ? 2 : 0;

            // Runtime
            int ctxIdx = Array.IndexOf(ContextChoices, st.Runtime.Context);
            DC("dirCtxCombo").SelectedIndex = ctxIdx >= 0 ? ctxIdx : 2;
            DBox("dirChatLimitBox").Text = st.ChatLimit.ToString(CultureInfo.InvariantCulture);
            DC("dirAutoContCombo").SelectedIndex = !st.AutoContinue.HasValue ? 0 : (st.AutoContinue.Value ? 1 : 2);
            int kvIdx = Array.IndexOf(KvChoices, st.Runtime.KvMode);
            DC("dirKvCombo").SelectedIndex = kvIdx >= 0 ? kvIdx : 0;
            int bkIdx = Array.IndexOf(BackendChoices, (st.Runtime.Backend ?? "auto").ToLowerInvariant());
            DC("dirBackendCombo").SelectedIndex = bkIdx >= 0 ? bkIdx : 0;
            DBox("dirLayersBox").Text = st.Runtime.GpuLayers < 0 ? "自动" : st.Runtime.GpuLayers.ToString(CultureInfo.InvariantCulture);
            D<CheckBox>("dirRepairCheck").IsChecked = st.Runtime.RepairLora;

            int idleIdx = Array.IndexOf(IdleChoices, directorSettings.IdleUnloadSeconds);
            DC("dirIdleCombo").SelectedIndex = idleIdx >= 0 ? idleIdx : 2;

            // Remote settings
            DBox("dirOnlineUrlBox").Text = directorSettings.OnlineBaseUrl ?? "";
            DBox("dirOnlineModelBox").Text = directorSettings.OnlineModel ?? "";
            DBox("dirOnlineTimeoutBox").Text = directorSettings.OnlineTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            int oCtxIdx = Array.IndexOf(ContextChoices, directorSettings.OnlineContextLimit);
            DC("dirOnlineCtxCombo").SelectedIndex = oCtxIdx >= 0 ? oCtxIdx : 2;
            D<CheckBox>("dirOnlineSendSeedCheck").IsChecked = directorSettings.OnlineSendSeed;
            D<CheckBox>("dirOnlineRememberCheck").IsChecked = directorSettings.OnlineRememberKey && secretStore.HasPersistedKey;
            string effKey = secretStore.GetEffectiveKey();
            if (D<PasswordBox>("dirOnlineKeyBox").Password != effKey)
                D<PasswordBox>("dirOnlineKeyBox").Password = effKey;

            UpdateProviderButtonStyles();
            SyncSamplingBoxes();

            // Lock bar & branches & state chips
            DBox("dirLockInput").Text = st.LockedText ?? "";
            D<Border>("dirLockBadge").Visibility = string.IsNullOrWhiteSpace(st.LockedText) ? Visibility.Collapsed : Visibility.Visible;
            SyncBranchCombo();
            SyncStateChips();
            UpdateDirectorActionStates();
        }
        finally { syncingDirectorUi = false; }
    }

    void SyncSamplingBoxes()
    {
        if (dirView == null || directorSession == null) return;
        bool prev = syncingDirectorUi;
        syncingDirectorUi = true;
        try
        {
            var p = directorSession.State.Params;
            var inv = CultureInfo.InvariantCulture;
            DBox("dirTempBox").Text = p.Temperature.ToString("R", inv);
            DBox("dirTopPBox").Text = p.TopP.ToString("R", inv);
            DBox("dirTopKBox").Text = p.TopK.ToString(inv);
            DBox("dirMinPBox").Text = p.MinP.ToString("R", inv);
            DBox("dirRepeatBox").Text = p.RepeatPenalty.ToString("R", inv);
            DBox("dirSeedBox").Text = p.Seed.ToString(inv);
        }
        finally { syncingDirectorUi = prev; }
    }

    void UpdateSliderReadouts()
    {
        if (dirView == null || directorSession == null) return;
        var st = directorSession.State;
        int cIdx = Math.Max(0, Math.Min(CreativityLabels.Length - 1, st.Creativity - 1));
        DL("dirCreativityValue").Text = st.Creativity + " · " + CreativityLabels[cIdx];

        int iIdx = Math.Max(0, Math.Min(IntensityLabels.Length - 1, st.Intensity));
        DL("dirIntensityValue").Text = st.Intensity + " · " + IntensityLabels[iIdx];
        DL("dirIntensitySource").Text =
            st.IntensitySource == IntensitySourceKind.Manual ? "手动锁定" :
            st.IntensitySource == IntensitySourceKind.ProposalInherited ? "继承自提案" : "自动判断";

        string unit = string.Equals(st.OutputLanguage, "英", StringComparison.Ordinal) ? "词" : "字";
        DL("dirLengthUnit").Text = unit;
        if (st.CustomLength > 0)
        {
            DL("dirLengthValue").Text = "自定义 · " + st.CustomLength + " " + unit;
        }
        else
        {
            int lIdx = Math.Max(0, Math.Min(LengthLabels.Length - 1, st.LengthLevel - 1));
            DL("dirLengthValue").Text = st.LengthLevel + " · " + LengthLabels[lIdx];
        }
    }

    void UpdateModeButtonStyles()
    {
        if (dirView == null || directorSession == null) return;
        var mode = directorSession.State.Mode;
        ApplyPillActive(DB("dirMode1"), mode == DirectorMode.FreeChat);
        ApplyPillActive(DB("dirMode2"), mode == DirectorMode.TextToImage);
        ApplyPillActive(DB("dirMode3"), mode == DirectorMode.ImageToImage);
        ApplyPillActive(DB("dirMode4"), mode == DirectorMode.Proposal);
        ApplyPillActive(DB("dirMode5"), mode == DirectorMode.Studio);
    }

    void UpdateModeNoticeBanner()
    {
        if (dirView == null || directorSession == null) return;
        var mode = directorSession.State.Mode;
        var border = D<Border>("dirModeNoticeBorder");
        var text = DL("dirModeNotice");
        if (mode == DirectorMode.ImageToImage)
        {
            text.Text = "提示：文字助手未读取图片，参考图仍由画室处理。";
            border.Visibility = Visibility.Visible;
        }
        else if (mode == DirectorMode.FreeChat)
        {
            text.Text = "自由聊天模式：不注入视觉导演创作预设（仅保留固定要求）。";
            border.Visibility = Visibility.Visible;
        }
        else
        {
            border.Visibility = Visibility.Collapsed;
        }
    }

    void UpdateProviderButtonStyles()
    {
        if (dirView == null) return;
        bool remote = IsRemoteProvider();
        ApplyPillActive(DB("dirProvLocal"), !remote);
        ApplyPillActive(DB("dirProvRemote"), remote);
        D<StackPanel>("dirLocalSettings").Visibility = remote ? Visibility.Collapsed : Visibility.Visible;
        D<StackPanel>("dirRemoteSettings").Visibility = remote ? Visibility.Visible : Visibility.Collapsed;
        DL("dirSamplingRemoteNote").Visibility = remote ? Visibility.Visible : Visibility.Collapsed;
        DBox("dirTopKBox").IsEnabled = !remote;
        DBox("dirMinPBox").IsEnabled = !remote;
        DBox("dirRepeatBox").IsEnabled = !remote;
    }

    void ApplyPillActive(Button b, bool active)
    {
        if (b == null) return;
        b.SetResourceReference(Control.BackgroundProperty, active ? "accentFill" : "field");
        b.SetResourceReference(Control.ForegroundProperty, active ? "mint" : "dim");
        b.SetResourceReference(Control.BorderBrushProperty, active ? "mint" : "stroke");
        b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    void UpdateDirectorHeaderSummary()
    {
        if (dirView == null || directorSession == null) return;
        var st = directorSession.State;
        string pLabel = st.Preset == 0 ? "预设关闭" : (st.Preset == 4 ? "04英文" : "09中文");
        DL("dirModeSummary").Text = "视觉导演 · " + PromptComposer.ModeDisplayName(st.Mode) + " · " + pLabel;
        DL("dirBranchChip").Text = "分支：" + (string.IsNullOrEmpty(st.BranchName) ? "主线" : st.BranchName);
    }

    void SyncBranchCombo()
    {
        if (dirView == null || directorSession == null) return;
        var names = directorSession.Branches.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        DC("dirBranchCombo").ItemsSource = names;
        if (names.Length > 0 && DC("dirBranchCombo").SelectedIndex < 0)
            DC("dirBranchCombo").SelectedIndex = 0;
        DB("dirRestoreBranch").IsEnabled = names.Length > 0 && !TextWorking;
    }

    void SyncStateChips()
    {
        if (dirView == null || directorSession == null) return;
        var st = directorSession.State;
        bool hasProp = !string.IsNullOrWhiteSpace(st.SelectedProposal);
        bool hasConf = !string.IsNullOrWhiteSpace(st.ConfirmedDraft);
        D<Border>("dirSelectedProposalChip").Visibility = hasProp ? Visibility.Visible : Visibility.Collapsed;
        D<Border>("dirConfirmedChip").Visibility = hasConf ? Visibility.Visible : Visibility.Collapsed;
        D<WrapPanel>("dirStateBadgesPanel").Visibility = (hasProp || hasConf) ? Visibility.Visible : Visibility.Collapsed;
        if (hasProp) DL("dirSelectedProposalLabel").Text = "已选方案：" + FirstLineSnippet(st.SelectedProposal, 42);
        if (hasConf) DL("dirConfirmedLabel").Text = "已确认稿件：" + FirstLineSnippet(st.ConfirmedDraft, 42);
    }

    void UpdateDirectorActionStates()
    {
        if (dirView == null || directorSession == null) return;
        bool busy = TextWorking;
        var st = directorSession.State;
        bool hasHistory = !busy && st.History.Count > 0;
        var latest = hasHistory ? st.History.LastOrDefault() : null;
        D<ScrollViewer>("dirControlScroll").IsEnabled = !busy;
        D<Border>("dirLockBar").IsEnabled = !busy;
        DB("dirClearProposalBtn").IsEnabled = !busy;
        DB("dirUnconfirmBtn").IsEnabled = !busy;
        if (busy && narrowDirectorControlsOpen)
        {
            narrowDirectorControlsOpen = false;
            UpdateDirectorLayout();
        }
        DB("dirControlsToggle").IsEnabled = !busy;
        DB("dirAdvancedToggle").IsEnabled = !busy;
        bool hasDraft = latest != null && latest.CanApply(st.Mode);
        bool canWrite = hasDraft && !busy && !Busy && !loadingRefs;
        bool canRuleOps = st.Mode != DirectorMode.FreeChat && st.Preset != 0;

        DB("dirSend").IsEnabled = !busy;
        DB("dirStop").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        DB("dirNewBtn").IsEnabled = !busy;
        DB("dirRetryBtn").IsEnabled = !busy && hasHistory;
        DB("dirUndoBtn").IsEnabled = !busy && hasHistory;
        DB("dirContinueBtn").IsEnabled = !busy && hasHistory;
        DB("dirConfirmBtn").IsEnabled = !busy && (hasDraft || (latest != null && latest.WasProposalTurn && latest.DraftId == st.SelectedProposalTurnId));
        DB("dirConfirmBtn").Content = String.IsNullOrWhiteSpace(st.ConfirmedDraft) ? "确认稿件" :
            (latest != null && latest.DraftId == st.ConfirmedDraftId ? "取消确认" : "更新确认");
        DB("dirFinalDraftBtn").IsEnabled = !busy && canRuleOps && hasHistory;
        DB("dirProposalBtn").IsEnabled = !busy && canRuleOps;
        DB("dirCompareOutBtn").IsEnabled = !busy && canRuleOps;
        DB("dirCompareSysBtn").IsEnabled = !busy && canRuleOps;
        DB("dirSaveBranch").IsEnabled = !busy;
        DB("dirRestoreBranch").IsEnabled = !busy && directorSession.Branches.Count > 0;
        DB("dirCopyBtn").IsEnabled = hasHistory;
        DB("dirApplyBtn").IsEnabled = canWrite;
        DB("dirApplyGenBtn").IsEnabled = canWrite && online;

        foreach (string id in new[] { "dirMode1", "dirMode2", "dirMode3", "dirMode4", "dirMode5" })
            DB(id).IsEnabled = !busy;
    }

    static string FirstLineSnippet(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= maxLen ? single : single.Substring(0, maxLen) + "…";
    }

    void ShowDirectorBanner(string message, bool warning)
    {
        if (dirView == null) return;
        var b = D<Border>("dirBanner");
        var t = DL("dirBannerText");
        if (string.IsNullOrWhiteSpace(message))
        {
            b.Visibility = Visibility.Collapsed;
            return;
        }
        t.Text = message;
        t.SetResourceReference(TextBlock.ForegroundProperty, warning ? "warning" : "text");
        b.SetResourceReference(Border.BorderBrushProperty, warning ? "warning" : "stroke");
        b.Visibility = Visibility.Visible;
    }

    void SaveDirectorSettingsQuietly()
    {
        if (StudioSetup.Active == null || string.IsNullOrWhiteSpace(StudioSetup.Home) || !Directory.Exists(StudioSetup.Home))
            return;
        try { DirectorSettings.Save(StudioSetup.Config, directorSettings); }
        catch (Exception) { }
    }

    // ---- L1 Main Studio Inline Polish ----

    void OnMainPromptMutated()
    {
        CheckPolishStaleState("原提示词已修改，当前润色候选已过期（不会自动覆盖）。");
    }

    void OnStudioModeSwitched(bool edit)
    {
        if (!inlinePolishActive) SwitchPolishCard(edit);
        else CheckPolishStaleState("已切换画室模式。");
    }

    void OnStudioReferencesChanged()
    {
        if (polishStartEditMode)
            CheckPolishStaleState("参考图已变更，图生图润色候选已过期（不会自动覆盖）。");
    }

    void CheckPolishStaleState(string reason)
    {
        var card = At<Border>("polishCard");
        if (card == null || card.Visibility != Visibility.Visible) return;
        if (promptRevision != polishStartPromptRev || referenceRevision != polishStartRefRev || editing != polishStartEditMode)
        {
            polishIsStale = true;
            var staleLabel = L("polishStale");
            staleLabel.Text = reason;
            staleLabel.Visibility = Visibility.Visible;
        }
    }

    void DismissPolishCard()
    {
        if (inlinePolishActive) CancelActiveTextUi();
        At<Border>("polishCard").Visibility = Visibility.Collapsed;
        L("polishStale").Visibility = Visibility.Collapsed;
        L("polishNotice").Visibility = Visibility.Collapsed;
        polishIsStale = false;
        polishCards[Mode] = null;
        if (!inlinePolishActive) polishSession = null;
    }

    void RestorePreApplyPrompt()
    {
        if (lastPreApplyPrompt == null || editing != restoreMode || promptRevision != restoreRevision) { Say("提示词已变化，无法直接恢复"); return; }
        string target = lastPreApplyPrompt;
        lastPreApplyPrompt = null;
        B("polishRestore").Visibility = Visibility.Collapsed;
        ApplyPromptFromDirector(target, null, false);
        Say("已恢复润色前原文");
    }

    void ApplyPolishCandidate()
    {
        if (Busy || loadingRefs || inlinePolishActive || !B("polishApply").IsEnabled) return;
        string text = (polishCandidateText ?? "").Trim();
        if (text.Length == 0) return;
        if (polishIsStale || promptRevision != polishStartPromptRev || (polishStartEditMode && referenceRevision != polishStartRefRev))
        {
            if (MessageBox.Show(win, "原提示词、模式或参考图已变更。仍要用这份已过期的候选稿件替换画室提示词吗？",
                "确认应用候选稿件", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        if (editing != polishStartEditMode) { Say("请先切回原润色模式"); return; }
        ApplyPromptFromDirector(text, null, true);
        restoreMode = editing;
        restoreRevision = promptRevision;
        B("polishRestore").Visibility = Visibility.Visible;
        Say("已应用 AI 润色稿件至画室（不会自动开始生图）");
    }

    void SendPolishToDirector()
    {
        string seedText = !string.IsNullOrWhiteSpace(polishCandidateText) ? polishCandidateText : Box("prompt").Text;
        DirectorMode targetMode = editing ? DirectorMode.ImageToImage : DirectorMode.TextToImage;
        if (directorSession.State.History.Count == 0 && directorSession.State.Mode != targetMode && directorSession.State.LockedText.Length == 0)
            directorSession.SetMode(targetMode);
        OpenDirector(false);
        if (dirInput != null && !string.IsNullOrWhiteSpace(seedText))
        {
            if (dirInput.Text.Length > 0 && dirInput.Text != seedText.Trim())
            {
                ShowDirectorModal("保留未发送的输入", "当前输入框已有文字，可将润色内容追加到末尾。", seedText, null, null, "追加内容",
                    () => { dirInput.AppendText(Environment.NewLine + seedText.Trim()); CloseDirectorModal(); }, "取消", CloseDirectorModal);
                return;
            }
            dirInput.Text = seedText.Trim();
            dirInput.CaretIndex = dirInput.Text.Length;
            dirInput.Focus();
        }
    }

    // Applies text to main Studio prompt box safely, preserving prompts[Mode] slot & undo snapshot. NEVER auto-submits!
    void ApplyPromptFromDirector(string text, bool? switchToEdit, bool recordUndo)
    {
        if (Busy || loadingRefs) return;
        if (switchToEdit.HasValue && !Busy && switchToEdit.Value != editing)
            SwitchMode(switchToEdit.Value);
        lastPreApplyPrompt = recordUndo ? Box("prompt").Text : null;
        B("polishRestore").Visibility = Visibility.Collapsed;
        applyingProgrammaticPrompt = true;
        try
        {
            Box("prompt").Text = text ?? "";
            prompts[Mode] = Box("prompt").Text;
            promptRevision++;
        }
        finally { applyingProgrammaticPrompt = false; }
        Box("prompt").Focus();
        Box("prompt").CaretIndex = Box("prompt").Text.Length;
    }

    async void RunInlinePolish(bool isRetry, bool continuing = false)
    {
        if (closing) return;
        if (!directorSettings.Enabled) { ShowDirectorOnboarding(); return; }
        if (!ValidateLength()) { OpenDirector(true); return; }
        if (isRetry && editing != polishStartEditMode) { Say("已切换模式，请重新润色当前输入"); return; }
        if (TextWorking)
        {
            Say("文字助手正在处理中，请稍候或先停止当前任务");
            return;
        }
        EnsureDirectorInitializedOnDisk();

        string source = isRetry && !string.IsNullOrWhiteSpace(polishOriginalPrompt)
            ? polishOriginalPrompt
            : Box("prompt").Text;
        if (string.IsNullOrWhiteSpace(source))
        {
            Say(editing ? "请先填写简要修改要求，再点击 AI 润色" : "请先填写简要画面想法，再点击 AI 润色");
            Box("prompt").Focus();
            return;
        }
        if (IsActiveProviderUnconfigured())
        {
            OpenDirector(true);
            ShowDirectorBanner("尚未配置可用的文字引擎。请扫描本机 Qwen4 权重与 llama.cpp 运行包，或切换到在线 OpenAI API。", true);
            return;
        }

        B("polishContinue").Visibility = Visibility.Collapsed;
        if (!isRetry)
        {
            polishCards[Mode] = null;
            polishOriginalPrompt = source;
            polishStartPromptRev = promptRevision;
            polishStartRefRev = referenceRevision;
            polishStartEditMode = editing;
            polishIsStale = false;
        }
        lastPreApplyPrompt = null;
        B("polishRestore").Visibility = Visibility.Collapsed;
        bool complete = false;
        polishCandidateText = "";

        var card = At<Border>("polishCard");
        card.Visibility = Visibility.Visible;
        L("polishTitle").Text = editing ? "AI 润色候选（图生图）" : "AI 润色候选（文生图）";
        L("polishStatus").Text = "准备中…";
        L("polishStale").Visibility = Visibility.Collapsed;
        L("polishNotice").Text = "提示：文字助手未读取图片，参考图仍由画室处理。";
        L("polishNotice").Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        Box("polishCandidate").Text = "";
        B("polishStop").Visibility = Visibility.Visible;
        B("polishApply").IsEnabled = false;
        B("polishRetry").IsEnabled = false;
        B("polishCopy").IsEnabled = false;
        B("polishToDirector").IsEnabled = false;

        PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid)
        {
            L("polishStatus").Text = "预设检查失败";
            Box("polishCandidate").Text = string.Join(Environment.NewLine, snap.Errors);
            B("polishStop").Visibility = Visibility.Collapsed;
            B("polishRetry").IsEnabled = true;
            return;
        }

        // Isolated cloned state so L1 polish never corrupts an open multi-turn Director conversation.
        DirectorState oneShot = directorSession.State.DeepClone();
        oneShot.Mode = editing ? DirectorMode.ImageToImage : DirectorMode.TextToImage;
        oneShot.History.Clear();
        oneShot.LockedText = "";
        oneShot.ConfirmedDraft = null;
        oneShot.ConfirmedDraftId = "";
        oneShot.SelectedProposal = "";
        oneShot.SelectedProposalTurnId = "";
        if (oneShot.IntensitySource == IntensitySourceKind.ProposalInherited)
        {
            oneShot.Intensity = 0;
            oneShot.IntensitySource = IntensitySourceKind.Auto;
        }
        if (!continuing || polishSession == null)
        {
            polishSession = new DirectorSession(oneShot);
            continuing = false;
        }
        else Box("polishCandidate").Text = polishSession.LatestDraftText;

        inlinePolishActive = true;
        var cts = new CancellationTokenSource();
        activeTextUiCts = cts;
        ClearStreamBuffer();
        streamFlushTimer.Start();
        UpdateDirectorStatusUI();
        SetAmbient();

        int myPromptRev = polishStartPromptRev;
        int myRefRev = polishStartRefRev;
        bool myEditMode = polishStartEditMode;

        try
        {
            var res = await coordinator.RunTextOperationAsync<TurnExecutionResult>(true, async (serial, client, token) => {
                Action<string> onStage = stageMsg => PostToUi(() => {
                    if (activeTextUiCts == cts) L("polishStatus").Text = stageMsg;
                });
                return await polishSession.ExecuteTurnAsync(snap,continuing ? DirectorActionKind.ManualContinue : DirectorActionKind.Normal,
                    source.Trim(),false,client,directorSettings.OnlineSendSeed,myPromptRev,myRefRev,
                    AppendStreamDelta,onStage,token).ConfigureAwait(false);
            }, cts.Token);

            FlushStreamBuffer();
            if (closing) return;
            directorSession.LastRequests.Clear();
            directorSession.LastRequests.AddRange(res.Records);
            if (cts.IsCancellationRequested) { L("polishStatus").Text = "已停止"; return; }
            if (!res.Committed && !res.Incomplete)
            {
                L("polishStatus").Text = "未生成";
                L("polishStale").Text = SecretStore.Mask(res.ErrorMessage,secretStore.GetEffectiveKey());
                L("polishStale").Visibility = Visibility.Visible;
                return;
            }
            polishCandidateText = (res.AssistantText ?? "").Trim();
            Box("polishCandidate").Text = polishCandidateText;
            complete = res.Committed && !res.StillCutAfterAutoContinue && polishSession.State.History.Last().CanApply(oneShot.Mode);
            if (!complete)
            {
                L("polishStatus").Text = res.StillCutAfterAutoContinue ? "已达长度上限" : "未成稿";
                L("polishStale").Text = "仅供预览。可复制、重写或进入精修补全。";
                L("polishStale").Visibility = Visibility.Visible;
            }
            else
            {
                L("polishStatus").Text = string.Format(CultureInfo.InvariantCulture,
                    "完成 · {0:0.0}s · {1:0.0} t/s", res.Records.Sum(r => r.TotalSeconds), res.Records.Last().TokensPerSecond);
            }
            CheckPolishStaleState(myEditMode != editing
                ? "画室模式已切换，当前润色候选已过期（不会自动覆盖）。"
                : myRefRev != referenceRevision
                    ? "参考图已变更，图生图润色候选已过期（不会自动覆盖）。"
                    : "原提示词已修改，当前润色候选已过期（不会自动覆盖）。");
        }
        catch (OperationCanceledException)
        {
            FlushStreamBuffer();
            if (!closing) L("polishStatus").Text = "已停止";
        }
        catch (Exception ex)
        {
            FlushStreamBuffer();
            if (!closing)
            {
                L("polishStatus").Text = "润色失败";
                Box("polishCandidate").Text = SecretStore.Mask(ex.Message, secretStore.GetEffectiveKey());
            }
        }
        finally
        {
            streamFlushTimer.Stop();
            FlushStreamBuffer();
            inlinePolishActive = false;
            if (activeTextUiCts == cts) activeTextUiCts = null;
            cts.Dispose();
            if (!closing)
            {
                B("polishStop").Visibility = Visibility.Collapsed;
                bool hasText = !string.IsNullOrWhiteSpace(polishCandidateText);
                B("polishApply").IsEnabled = hasText && complete;
                B("polishRetry").IsEnabled = true;
                B("polishCopy").IsEnabled = hasText;
                B("polishToDirector").IsEnabled = true;
                B("polishContinue").Visibility = CanContinuePolish ? Visibility.Visible : Visibility.Collapsed;
                if (editing != polishStartEditMode) SwitchPolishCard(editing);
                UpdateDirectorStatusUI();
                SetAmbient();
            }
        }
    }

    // ---- Stream Delta Coalescing (65ms UI Batching) ----

    void ClearStreamBuffer()
    {
        lock (streamBufferLock)
        {
            streamDeltaBuffer.Length = 0;
            for (int i = 0; i < compareDeltaBuffers.Count; i++)
                compareDeltaBuffers[i].Length = 0;
        }
    }

    void ResetCompareBuffers(int count)
    {
        lock (streamBufferLock)
        {
            compareDeltaBuffers.Clear();
            for (int i = 0; i < count; i++)
                compareDeltaBuffers.Add(new StringBuilder());
        }
    }

    void AppendStreamDelta(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        lock (streamBufferLock) { streamDeltaBuffer.Append(delta); }
    }

    void AppendCompareDelta(int idx, string delta)
    {
        if (string.IsNullOrEmpty(delta) || idx < 0) return;
        lock (streamBufferLock)
        {
            while (compareDeltaBuffers.Count <= idx)
                compareDeltaBuffers.Add(new StringBuilder());
            compareDeltaBuffers[idx].Append(delta);
        }
    }

    void FlushStreamBuffer()
    {
        string chunk = null;
        string[] compareChunks = null;
        lock (streamBufferLock)
        {
            if (streamDeltaBuffer.Length > 0)
            {
                chunk = streamDeltaBuffer.ToString();
                streamDeltaBuffer.Length = 0;
            }
            if (compareDeltaBuffers.Count > 0)
            {
                for (int i = 0; i < compareDeltaBuffers.Count; i++)
                {
                    if (compareDeltaBuffers[i].Length > 0)
                    {
                        if (compareChunks == null) compareChunks = new string[compareDeltaBuffers.Count];
                        compareChunks[i] = compareDeltaBuffers[i].ToString();
                        compareDeltaBuffers[i].Length = 0;
                    }
                }
            }
        }
        if (chunk != null)
        {
            if (inlinePolishActive)
            {
                var box = Box("polishCandidate");
                if (box != null)
                {
                    box.AppendText(chunk);
                    box.ScrollToEnd();
                }
            }
            else if (activeDirStreamBox != null)
            {
                activeDirStreamBox.AppendText(chunk);
                if (userPinnedFeedBottom && D<ScrollViewer>("dirFeedScroll") != null)
                    D<ScrollViewer>("dirFeedScroll").ScrollToEnd();
            }
        }
        if (compareChunks != null)
        {
            bool appendedAny = false;
            for (int i = 0; i < compareChunks.Length && i < activeCompareBoxes.Count; i++)
            {
                if (string.IsNullOrEmpty(compareChunks[i])) continue;
                var box = activeCompareBoxes[i];
                if (box != null)
                {
                    box.AppendText(compareChunks[i]);
                    box.ScrollToEnd();
                    appendedAny = true;
                }
            }
            if (appendedAny && userPinnedFeedBottom && D<ScrollViewer>("dirFeedScroll") != null)
                D<ScrollViewer>("dirFeedScroll").ScrollToEnd();
        }
    }

    void PostToUi(Action action)
    {
        if (closing || win.Dispatcher.HasShutdownStarted) return;
        win.Dispatcher.BeginInvoke(action);
    }

    void CancelActiveTextUi()
    {
        var cts = activeTextUiCts;
        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception) { }
        }
        if (coordinator != null) coordinator.CancelActiveText();
    }

    // ---- L2 / L4 Director Session Turn Execution ----

    void SwitchDirectorMode(DirectorMode mode)
    {
        if (TextWorking) return;
        if (directorSession.State.Mode == mode) return;
        if (directorSession.State.History.Count > 0)
        {
            string targetName = PromptComposer.ModeDisplayName(mode);
            ShowDirectorModal(
                "切换模式 · " + targetName,
                "当前对话已有 " + directorSession.State.History.Count + " 轮记录。",
                "切换到「" + targetName + "」将开启新对话并清空当前未保存分支的聊天记录、锁定要求与已确认稿件（已保存的命名分支与参数设置仍会保留）。\n\n您可以先保存为命名分支，或直接清空并切换（按 Esc / × 取消）。",
                null, null,
                "清空并切换",
                () => {
                    CloseDirectorModal();
                    CommitSwitchDirectorMode(mode, true);
                },
                "先保存分支",
                () => {
                    CloseDirectorModal();
                    PromptSaveBranch();
                });
            return;
        }
        CommitSwitchDirectorMode(mode, false);
    }

    void CommitSwitchDirectorMode(DirectorMode mode, bool hadHistory)
    {
        directorSession.SetMode(mode);
        directorSettings.DefaultMode = (int)mode;
        SaveDirectorSettingsQuietly();
        activeCompareResult = null;
        SyncDirectorControlsFromSession();
        RebuildDirectorFeed();
        ShowDirectorBanner(hadHistory
            ? ("已切换到「" + PromptComposer.ModeDisplayName(mode) + "」，已清空当前会话（命名分支与设置已保留）。")
            : "", false);
    }

    void NewDirectorSession()
    {
        if (TextWorking) return;
        directorSession.NewSession();
        activeCompareResult = null;
        SyncDirectorControlsFromSession();
        RebuildDirectorFeed();
        ShowDirectorBanner("已开启新对话，已清空历史与锁定（命名分支与设置已保留）。", false);
        if (dirInput != null) dirInput.Focus();
    }

    void RetryLastDirectorTurn()
    {
        if (TextWorking || directorSession.State.History.Count == 0) return;
        var last = directorSession.State.History[directorSession.State.History.Count - 1];
        SendDirectorTurn(last.OriginAction, true, "");
    }

    void UndoLastDirectorTurn()
    {
        if (TextWorking) return;
        bool clearedConfirm, clearedSelection;
        if (directorSession.UndoLastTurn(out clearedConfirm, out clearedSelection))
        {
            activeCompareResult = null;
            SyncDirectorControlsFromSession();
            RebuildDirectorFeed();
            string extra = "";
            if (clearedConfirm) extra += "，已同步取消对应稿件确认";
            if (clearedSelection) extra += "，已同步清除对应提案选择";
            ShowDirectorBanner("已撤销上一轮对话" + extra + "。", false);
        }
    }

    void ToggleConfirmLatestDraft()
    {
        if (TextWorking || directorSession.State.History.Count == 0) return;
        var last = directorSession.State.History[directorSession.State.History.Count - 1];
        if (!string.IsNullOrEmpty(directorSession.State.ConfirmedDraftId)
            && directorSession.State.ConfirmedDraftId == last.DraftId)
        {
            directorSession.Unconfirm();
            ShowDirectorBanner("已取消稿件确认。", false);
        }
        else
        {
            directorSession.ConfirmLatest();
            ShowDirectorBanner("已确认当前最新稿件为画面基准，后续修改将在此基础上微调。", false);
        }
        RebuildDirectorFeed();
        SyncStateChips();
        UpdateDirectorActionStates();
    }

    void ApplyDirectorDraftToStudio(bool triggerGenerate)
    {
        if (!ApplyTurn(directorSession.State.History.LastOrDefault(), triggerGenerate)) return;
        if (triggerGenerate)
        {
            Say("已应用导演稿件，正在提交生图…");
            Generate();
        }
        else
        {
            Say("已应用导演稿件至画室（不会自动提交生图）");
        }
    }

    async void SendDirectorTurn(DirectorActionKind action, bool isRetry, string explicitInput = null)
    {
        if (closing || TextWorking) return;
        if (!ValidateLength()) return;
        EnsureDirectorInitializedOnDisk();

        if (IsActiveProviderUnconfigured())
        {
            D<StackPanel>("dirAdvancedPanel").Visibility = Visibility.Visible;
            DB("dirAdvancedToggle").Content = "高级设置 ▴";
            ShowDirectorBanner("尚未配置可用的文字引擎。请在高级设置扫描本地 Qwen4 模型，或切换到在线 OpenAI API。", true);
            return;
        }

        string samplingErr = CommitSamplingFromUi();
        if (!string.IsNullOrEmpty(samplingErr))
        {
            ShowDirectorBanner(samplingErr, true);
            return;
        }
        if (IsRemoteProvider()) CommitRemoteSettingsFromUi();
        else CommitRuntimeFromUi();

        string inputText = explicitInput != null ? explicitInput : (dirInput != null ? (dirInput.Text ?? "").Trim() : "");
        if (action == DirectorActionKind.Normal && !isRetry && inputText.Length == 0)
        {
            ShowDirectorBanner("请输入画面构思或修改指令后再发送。", true);
            if (dirInput != null) dirInput.Focus();
            return;
        }
        if (action == DirectorActionKind.ManualContinue && directorSession.State.History.Count == 0)
        {
            ShowDirectorBanner("当前没有可续写的对话。", true);
            return;
        }
        if (action == DirectorActionKind.FinalDraft && directorSession.State.History.Count == 0)
        {
            ShowDirectorBanner("当前没有可整理为最终稿的对话记录，请先进行至少一轮对话。", true);
            return;
        }

        PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid)
        {
            ShowDirectorBanner("预设文件结构校验失败：" + string.Join("；", snap.Errors), true);
            return;
        }

        activeCompareResult = null;
        string displayUser = action == DirectorActionKind.ManualContinue
            ? "（手动续写）"
            : action == DirectorActionKind.FinalDraft
                ? (string.IsNullOrEmpty(inputText) ? "生成最终稿件" : inputText)
                : action == DirectorActionKind.Proposal
                    ? (string.IsNullOrEmpty(inputText) ? "生成三项创意提案" : "创意提案：" + inputText)
                    : inputText;

        int sourceRev = promptRevision, sourceRefs = referenceRevision;
        bool sourceEdit = editing;
        bool committed = false;
        string originalInput = dirInput.Text;
        bool consume = !isRetry && explicitInput == null && action != DirectorActionKind.ManualContinue;
        if (consume) dirInput.Clear();
        narrowDirectorControlsOpen = false;
        UpdateDirectorLayout();

        directorOpActive = true;
        var cts = new CancellationTokenSource();
        activeTextUiCts = cts;
        ClearStreamBuffer();
        ShowDirectorBanner("正在准备推理…", false);

        // Append streaming preview card in feed
        RebuildDirectorFeed();
        activeDirStreamBox = AppendStreamingCard(displayUser);
        userPinnedFeedBottom = true;
        D<ScrollViewer>("dirFeedScroll").ScrollToEnd();
        streamFlushTimer.Start();
        UpdateDirectorStatusUI();
        SetAmbient();

        try
        {
            TurnExecutionResult result = await coordinator.RunTextOperationAsync<TurnExecutionResult>(true, async (serial, client, token) => {
                Action<string> onStage = stageMsg => PostToUi(() => {
                    if (activeTextUiCts == cts) ShowDirectorBanner(stageMsg, false);
                });
                return await directorSession.ExecuteTurnAsync(
                    snap, action, inputText, isRetry, client,
                    directorSettings.OnlineSendSeed, sourceRev, sourceRefs,
                    delta => AppendStreamDelta(delta), onStage, token).ConfigureAwait(false);
            }, cts.Token);

            FlushStreamBuffer();
            if (closing) return;

            if (result.Committed)
            {
                committed = true;
                var last = directorSession.State.History.Last();
                if (action != DirectorActionKind.ManualContinue) last.SourceEdit = sourceEdit;
                string msg = "";
                if (result.AutoContinueRounds > 0)
                    msg = "已完成（自动续写 " + result.AutoContinueRounds + " 轮" + (result.StillCutAfterAutoContinue ? "，仍达上限，可点击「续写」继续" : "") + "）。";
                else if (result.StillCutAfterAutoContinue)
                    msg = "输出达到长度上限，可点击下方「续写」继续补全。";
                var plan = result.PrimaryPlan;
                if (plan != null && plan.HistoryCompressed)
                    msg += "  已压缩 " + plan.OmittedTurns + " 轮 · 输入 " + plan.InputTokens + "/" + plan.EffectiveContext;
                if (last.WasProposalTurn) msg += "  选定方案后，请点击最终稿。";
                ShowDirectorBanner(msg, result.StillCutAfterAutoContinue);
            }
            else if (result.Incomplete)
            {
                ShowDirectorBanner("流式输出未正常结束（连接提前中断），部分内容未写入历史，可复制或重试。", true);
            }
            else if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                ShowDirectorBanner(SecretStore.Mask(result.ErrorMessage, secretStore.GetEffectiveKey()), true);
            }
        }
        catch (OperationCanceledException)
        {
            FlushStreamBuffer();
            if (!closing) ShowDirectorBanner("已停止本次生成（未提交不完整内容）。", false);
        }
        catch (Exception ex)
        {
            FlushStreamBuffer();
            if (!closing) ShowDirectorBanner(SecretStore.Mask(ex.Message, secretStore.GetEffectiveKey()), true);
        }
        finally
        {
            streamFlushTimer.Stop();
            FlushStreamBuffer();
            string partialReply = activeDirStreamBox != null ? activeDirStreamBox.Text : "";
            activeDirStreamBox = null;
            directorOpActive = false;
            if (activeTextUiCts == cts) activeTextUiCts = null;
            cts.Dispose();
            if (!closing)
            {
                SyncDirectorControlsFromSession();
                if (committed) RebuildDirectorFeed();
                else
                {
                    if (consume && dirInput.Text.Length == 0) dirInput.Text = originalInput;
                    if (String.IsNullOrEmpty(partialReply)) RebuildDirectorFeed();
                    else if (string.IsNullOrEmpty(DL("dirBannerText").Text)) ShowDirectorBanner("本轮未完成，片段仅供复制。",true);
                }
                UpdateDirectorStatusUI();
                SetAmbient();
            }
        }
    }

    // ---- L4 Serial Multi-Column Compare ----

    async void RunDirectorCompare(string dimension)
    {
        if (closing || TextWorking) return;
        if (!ValidateLength()) return;
        string error = CommitSamplingFromUi();
        if (error != "") { ShowDirectorBanner(error,true); return; }
        var sourceEdit = editing;
        int sourceRev = promptRevision, sourceRefs = referenceRevision;
        string originalInput = dirInput.Text;
        narrowDirectorControlsOpen = false;
        UpdateDirectorLayout();
        EnsureDirectorInitializedOnDisk();
        if (directorSession.State.Mode == DirectorMode.FreeChat || directorSession.State.Preset == 0)
        {
            ShowDirectorBanner("自由聊天或预设关闭模式下不支持对比。", true);
            return;
        }
        if (IsActiveProviderUnconfigured())
        {
            OpenDirector(true);
            ShowDirectorBanner("请先配置可用的文字引擎后再运行对比。", true);
            return;
        }

        string rawInput = dirInput != null ? (dirInput.Text ?? "").Trim() : "";
        if (rawInput.Length == 0 && directorSession.State.History.Count == 0)
        {
            ShowDirectorBanner("请先在输入框输入画面想法（或在已有对话后留空对比重生成上一轮）。", true);
            if (dirInput != null) dirInput.Focus();
            return;
        }

        PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid)
        {
            ShowDirectorBanner("预设检查失败：" + string.Join("；", snap.Errors), true);
            return;
        }

        string[] keys = dimension == "系统" ? new[] { "中", "英" } : new[] { "中", "英", "混" };
        string[] labels = dimension == "系统" ? new[] { "09 中文系统预设", "04 英文系统预设" } : new[] { "中文输出", "英文输出", "中英混合输出" };

        directorOpActive = true;
        var cts = new CancellationTokenSource();
        activeTextUiCts = cts;
        activeCompareResult = null;
        ClearStreamBuffer();
        ShowDirectorBanner("正在顺序生成 " + labels.Length + " 组对比方案（同一输入与随机种子）…", false);

        RebuildDirectorFeed();
        AppendCompareSkeletonPanel(dimension, labels);
        userPinnedFeedBottom = true;
        D<ScrollViewer>("dirFeedScroll").ScrollToEnd();
        streamFlushTimer.Start();
        UpdateDirectorStatusUI();
        SetAmbient();

        try
        {
            CompareExecutionResult res = await coordinator.RunTextOperationAsync<CompareExecutionResult>(true, async (serial, client, token) => {
                Action<string> onStage = stageMsg => PostToUi(() => {
                    if (activeTextUiCts == cts) ShowDirectorBanner(stageMsg, false);
                });
                return await directorSession.ExecuteCompareAsync(
                    snap, dimension, rawInput, client,
                    directorSettings.OnlineSendSeed, sourceRev, sourceRefs,
                    (idx, label, delta) => AppendCompareDelta(idx, delta), onStage, token).ConfigureAwait(false);
            }, cts.Token);

            FlushStreamBuffer();
            if (closing) return;

            if (!res.Cancelled && res.Candidates.Count > 0)
            {
                res.SourceEdit = sourceEdit;
                activeCompareResult = res;
                if (rawInput.Length > 0 && dirInput.Text == originalInput && res.Candidates.Any(c => !c.Incomplete)) dirInput.Clear();
                ShowDirectorBanner("对比生成完成：点击「采纳此版本」提交 1 轮历史，或点击「取消对比」保持原历史不变。", false);
            }
            else
            {
                ShowDirectorBanner("已取消对比，原历史未变更。", false);
            }
        }
        catch (OperationCanceledException)
        {
            FlushStreamBuffer();
            if (!closing) ShowDirectorBanner("已停止对比，原历史未变更。", false);
        }
        catch (Exception ex)
        {
            FlushStreamBuffer();
            if (!closing) ShowDirectorBanner("对比失败：" + SecretStore.Mask(ex.Message, secretStore.GetEffectiveKey()), true);
        }
        finally
        {
            streamFlushTimer.Stop();
            FlushStreamBuffer();
            ResetCompareBuffers(0);
            activeCompareBoxes.Clear();
            directorOpActive = false;
            if (activeTextUiCts == cts) activeTextUiCts = null;
            cts.Dispose();
            if (!closing)
            {
                RebuildDirectorFeed();
                UpdateDirectorStatusUI();
                SetAmbient();
            }
        }
    }

    // ---- Chat Feed Rendering (Turns, Proposals, Compare Cards) ----

    void RebuildDirectorFeed()
    {
        if (dirView == null || directorSession == null) return;
        var feed = D<StackPanel>("dirFeed");
        feed.Children.Clear();

        var history = directorSession.State.History;
        if (history.Count == 0 && activeCompareResult == null)
        {
            var empty = new StackPanel { Margin = new Thickness(12, 32, 12, 16), HorizontalAlignment = HorizontalAlignment.Center };
            var title = new TextBlock
            {
                Text = "AI 视觉导演 · " + PromptComposer.ModeDisplayName(directorSession.State.Mode),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "text");
            var sub = new TextBlock
            {
                Text = directorSession.State.Mode == DirectorMode.ImageToImage
                    ? "输入修改要求（文字助手未读取图片，参考图仍由画室处理）。Enter 换行，Ctrl + Enter 发送。"
                    : "调节参数面板中的滑块与风格，输入画面构思开始多轮打磨。Enter 换行，Ctrl + Enter 发送。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 460,
                Margin = new Thickness(0, 8, 0, 0)
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "dim");
            empty.Children.Add(title);
            empty.Children.Add(sub);
            feed.Children.Add(empty);
            return;
        }

        for (int i = 0; i < history.Count; i++)
        {
            var turn = history[i];
            int turnNum = i + 1;
            bool isLast = i == history.Count - 1;
            bool isConfirmed = !string.IsNullOrEmpty(directorSession.State.ConfirmedDraftId)
                && directorSession.State.ConfirmedDraftId == turn.DraftId;

            // User bubble
            var userCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(40, 0, 0, 6)
            };
            userCard.SetResourceReference(Border.BackgroundProperty, "accentFill");
            userCard.SetResourceReference(Border.BorderBrushProperty, "stroke");
            var uStack = new StackPanel();
            var uHead = new TextBlock { Text = "我 · 第 " + turnNum + " 轮", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) };
            uHead.SetResourceReference(TextBlock.ForegroundProperty, "mint");
            var uBody = new TextBlock { Text = turn.UserText, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            uBody.SetResourceReference(TextBlock.ForegroundProperty, "text");
            uStack.Children.Add(uHead);
            uStack.Children.Add(uBody);
            userCard.Child = uStack;
            feed.Children.Add(userCard);

            // Assistant bubble
            var aiCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 18, 10)
            };
            aiCard.SetResourceReference(Border.BackgroundProperty, "panel");
            aiCard.SetResourceReference(Border.BorderBrushProperty, isConfirmed ? "mint" : "edge");

            var aStack = new StackPanel();
            var aHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var aBtns = new StackPanel { Orientation = Orientation.Horizontal };
            string turnDraft = turn.AssistantText;
            var btnCopyTurn = new Button { Content = "复制", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(0, 0, 4, 0) };
            btnCopyTurn.Click += delegate { CopyToClipboard(turnDraft, "已复制第 " + turnNum + " 轮稿件"); };
            var btnApplyTurn = new Button { Content = "应用", Padding = new Thickness(7, 2, 7, 2), FontSize = 11 };
            btnApplyTurn.Visibility = turn.CanApply(directorSession.State.Mode) ? Visibility.Visible : Visibility.Collapsed;
            btnApplyTurn.Click += delegate { ApplyTurn(turn,false); };
            aBtns.Children.Add(btnCopyTurn);
            aBtns.Children.Add(btnApplyTurn);
            DockPanel.SetDock(aBtns, Dock.Right);
            aHeader.Children.Add(aBtns);

            var aTitle = new TextBlock
            {
                Text = "视觉导演" + (isConfirmed ? "  ·  ✓ 已确认基准" : "") + (turn.WasProposalTurn ? "  ·  三项创意提案" : ""),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            aTitle.SetResourceReference(TextBlock.ForegroundProperty, isConfirmed ? "mint" : "dim");
            aHeader.Children.Add(aTitle);
            aStack.Children.Add(aHeader);

            var aBox = new TextBox
            {
                Text = turn.AssistantText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 13
            };
            aBox.SetResourceReference(TextBox.ForegroundProperty, "text");
            aStack.Children.Add(aBox);

            // L4 Clickable Proposal Cards (or manual pick on parse ambiguity)
            if (turn.WasProposalTurn && isLast && turn.FinishReason != "length")
                AppendProposalSelectionUi(aStack, turn);

            aiCard.Child = aStack;
            feed.Children.Add(aiCard);
        }

        // Render completed Compare selection panel if present
        if (activeCompareResult != null && activeCompareResult.Candidates.Count > 0)
            AppendCompletedComparePanel(feed, activeCompareResult);
    }

    void AppendProposalSelectionUi(StackPanel parent, HistoryTurn turn)
    {
        ProposalParseResult parsed = PromptComposer.ParseProposals(turn.AssistantText);
        if (parsed.Success)
        {
            var header = new TextBlock
            {
                Text = "点击下方卡片选择方案（强度为「自动」且方案仅含单一档位时将自动继承）：",
                FontSize = 11,
                Margin = new Thickness(0, 10, 0, 6)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "mint");
            parent.Children.Add(header);

            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 2) };
            foreach (string key in new[] { "1", "2", "3" })
            {
                string k = key;
                string body;
                if (!parsed.Items.TryGetValue(k, out body)) continue;
                bool selected = !string.IsNullOrEmpty(directorSession.State.SelectedProposal)
                    && directorSession.State.SelectedProposal == body;

                var cardBtn = new Button
                {
                    Margin = new Thickness(k == "1" ? 0 : 5, 0, 0, 0),
                    Padding = new Thickness(9, 8, 9, 8),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Top
                };
                ApplyPillActive(cardBtn, selected);
                var sp = new StackPanel();
                var lbl = new TextBlock
                {
                    Text = selected ? ("✓ 方案 " + k + "（已选）") : ("选择方案 " + k),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, selected ? "mint" : "text");
                var preview = new TextBlock
                {
                    Text = FirstLineSnippet(body, 92),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                };
                preview.SetResourceReference(TextBlock.ForegroundProperty, "dim");
                sp.Children.Add(lbl);
                sp.Children.Add(preview);
                cardBtn.Content = sp;
                cardBtn.Click += delegate {
                    if (TextWorking) return;
                    if (TextWorking) return;
                    var res = directorSession.ChooseProposal(k);
                    if (res.Success)
                    {
                        SyncDirectorControlsFromSession();
                        RebuildDirectorFeed();
                        ShowDirectorBanner("已选择方案 " + k + "，接下来可直接输入细化要求或点击「最终稿」。", false);
                    }
                    else
                    {
                        ShowDirectorBanner("选择方案失败：" + res.Reason, true);
                    }
                };
                grid.Children.Add(cardBtn);
            }
            parent.Children.Add(grid);
        }
        else
        {
            // Strict T19 ambiguity refusal: stop auto-pick, show raw text + manual pick input!
            var warnBox = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 10, 0, 2)
            };
            warnBox.SetResourceReference(Border.BackgroundProperty, "field");
            warnBox.SetResourceReference(Border.BorderBrushProperty, "warning");
            var ws = new StackPanel();
            var wt = new TextBlock
            {
                Text = "未能唯一解析 1/2/3 编号提案（" + parsed.Reason + "），已停止自动选案。请从上方原文复制所需方案手动确认：",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };
            wt.SetResourceReference(TextBlock.ForegroundProperty, "warning");
            ws.Children.Add(wt);
            var manualRow = new DockPanel();
            var confirmManual = new Button { Content = "手动确认方案", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(confirmManual, Dock.Right);
            var manualBorder = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            manualBorder.SetResourceReference(Border.BackgroundProperty, "panel");
            manualBorder.SetResourceReference(Border.BorderBrushProperty, "stroke");
            var manualBox = new TextBox { FontSize = 12, Padding = new Thickness(7, 4, 7, 4) };
            manualBorder.Child = manualBox;
            confirmManual.Click += delegate {
                if (TextWorking) return;
                string txt = (manualBox.Text ?? "").Trim();
                if (txt.Length == 0) return;
                directorSession.ChooseManualProposalText(txt);
                SyncDirectorControlsFromSession();
                RebuildDirectorFeed();
                ShowDirectorBanner("已手动记录所选提案内容。", false);
            };
            manualRow.Children.Add(confirmManual);
            manualRow.Children.Add(manualBorder);
            ws.Children.Add(manualRow);
            warnBox.Child = ws;
            parent.Children.Add(warnBox);
        }
    }

    TextBox AppendStreamingCard(string displayUser)
    {
        var feed = D<StackPanel>("dirFeed");

        var userCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(40, 0, 0, 6)
        };
        userCard.SetResourceReference(Border.BackgroundProperty, "accentFill");
        userCard.SetResourceReference(Border.BorderBrushProperty, "stroke");
        var uBody = new TextBlock { Text = displayUser, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        uBody.SetResourceReference(TextBlock.ForegroundProperty, "text");
        userCard.Child = uBody;
        feed.Children.Add(userCard);

        var aiCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 18, 10)
        };
        aiCard.SetResourceReference(Border.BackgroundProperty, "panel");
        aiCard.SetResourceReference(Border.BorderBrushProperty, "mint");

        var stack = new StackPanel();
        var title = new TextBlock { Text = "视觉导演 · 正在生成…", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "mint");
        var box = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            FontSize = 13
        };
        box.SetResourceReference(TextBox.ForegroundProperty, "text");
        stack.Children.Add(title);
        stack.Children.Add(box);
        aiCard.Child = stack;
        feed.Children.Add(aiCard);
        return box;
    }

    void AppendCompareSkeletonPanel(string dimension, string[] labels)
    {
        var feed = D<StackPanel>("dirFeed");
        activeCompareBoxes.Clear();
        ResetCompareBuffers(labels.Length);

        var wrap = new Border
        {
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 4, 0, 10)
        };
        wrap.SetResourceReference(Border.BackgroundProperty, "panel");
        wrap.SetResourceReference(Border.BorderBrushProperty, "mint");

        var stack = new StackPanel();
        var title = new TextBlock
        {
            Text = dimension == "系统" ? "中英系统预设顺序对比（进行中…）" : "中 / 英 / 混 输出语言顺序对比（进行中…）",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "mint");
        stack.Children.Add(title);

        var cols = new UniformGrid { Columns = labels.Length };
        for (int i = 0; i < labels.Length; i++)
        {
            var colCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 8, 7),
                Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0)
            };
            colCard.SetResourceReference(Border.BackgroundProperty, "field");
            colCard.SetResourceReference(Border.BorderBrushProperty, "stroke");
            var cs = new StackPanel();
            var lbl = new TextBlock { Text = labels[i], FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "mint");
            var tb = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MinHeight = 110,
                MaxHeight = 240,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 12
            };
            tb.SetResourceReference(TextBox.ForegroundProperty, "text");
            activeCompareBoxes.Add(tb);
            cs.Children.Add(lbl);
            cs.Children.Add(tb);
            colCard.Child = cs;
            cols.Children.Add(colCard);
        }
        stack.Children.Add(cols);
        wrap.Child = stack;
        feed.Children.Add(wrap);
    }

    void AppendCompletedComparePanel(StackPanel feed, CompareExecutionResult res)
    {
        var wrap = new Border
        {
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 10, 11, 10),
            Margin = new Thickness(0, 4, 0, 10)
        };
        wrap.SetResourceReference(Border.BackgroundProperty, "panel");
        wrap.SetResourceReference(Border.BorderBrushProperty, "mint");

        var stack = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var cancelBtn = new Button { Content = "取消对比（保留原历史）", Padding = new Thickness(9, 4, 9, 4), FontSize = 11 };
        cancelBtn.Click += delegate {
            activeCompareResult = null;
            RebuildDirectorFeed();
            ShowDirectorBanner("已取消对比，原历史未变更。", false);
        };
        DockPanel.SetDock(cancelBtn, Dock.Right);
        top.Children.Add(cancelBtn);
        var title = new TextBlock
        {
            Text = res.Dimension == "系统" ? "中英系统预设对比结果 · 请选择 1 项采纳" : "中 / 英 / 混 输出对比结果 · 请选择 1 项采纳",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "mint");
        top.Children.Add(title);
        stack.Children.Add(top);

        var cols = new UniformGrid { Columns = Math.Max(1, res.Candidates.Count) };
        for (int i = 0; i < res.Candidates.Count; i++)
        {
            int idx = i;
            var cand = res.Candidates[i];
            var colCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0)
            };
            colCard.SetResourceReference(Border.BackgroundProperty, "field");
            colCard.SetResourceReference(Border.BorderBrushProperty, "stroke");

            var cg = new Grid();
            cg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            cg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new TextBlock { Text = cand.Label + " (" + cand.Key + ")", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "mint");
            Grid.SetRow(head, 0);
            cg.Children.Add(head);

            string display = !string.IsNullOrEmpty(cand.ErrorMessage) ? ("错误：" + cand.ErrorMessage) : (cand.Text ?? "");
            var tb = new TextBox
            {
                Text = display,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MinHeight = 100,
                MaxHeight = 230,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 12
            };
            tb.SetResourceReference(TextBox.ForegroundProperty, "text");
            Grid.SetRow(tb, 1);
            cg.Children.Add(tb);

            var pick = new Button
            {
                Content = "采纳此版本",
                Margin = new Thickness(0, 7, 0, 0),
                Padding = new Thickness(8, 5, 8, 5),
                IsEnabled = !string.IsNullOrWhiteSpace(cand.Text) && !cand.Incomplete && string.IsNullOrEmpty(cand.ErrorMessage)
            };
            ApplyPillActive(pick, true);
            pick.Click += delegate {
                if (TextWorking) return;
                directorSession.CommitCompareSelection(res, idx);
                activeCompareResult = null;
                SyncDirectorControlsFromSession();
                RebuildDirectorFeed();
                ShowDirectorBanner("已采纳「" + cand.Label + "」并提交为 1 轮历史。", false);
            };
            Grid.SetRow(pick, 2);
            cg.Children.Add(pick);

            colCard.Child = cg;
            cols.Children.Add(colCard);
        }
        stack.Children.Add(cols);
        wrap.Child = stack;
        feed.Children.Add(wrap);
    }

    // ---- L4 Branches ----

    void PromptSaveBranch()
    {
        if (TextWorking) return;
        ShowDirectorModal(
            "保存命名分支",
            "分支会深拷贝当前对话历史、滑块、锁定要求与运行参数；禁止覆盖同名分支。",
            "",
            "请输入新分支名称（例如：红花瓶方案 / 胶片质感）",
            "",
            "保存分支",
            () => {
                string name = (DBox("dirModalInputBox").Text ?? "").Trim();
                if (name.Length == 0)
                {
                    DL("dirModalSubtitle").Text = "分支名称不能为空。";
                    return;
                }
                try
                {
                    PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
                    directorSession.SaveBranch(name, snap.Hashes);
                    CloseDirectorModal();
                    SyncBranchCombo();
                    DC("dirBranchCombo").SelectedItem = name;
                    UpdateDirectorHeaderSummary();
                    ShowDirectorBanner("已保存分支「" + name + "」。", false);
                }
                catch (Exception ex)
                {
                    DL("dirModalSubtitle").Text = ex.Message;
                }
            },
            "取消",
            CloseDirectorModal);
    }

    async void RestoreSelectedBranch()
    {
        if (TextWorking) return;
        string name = DC("dirBranchCombo").SelectedItem as string;
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
            BranchRestoreResult res = directorSession.RestoreBranch(name, snap.Hashes);
            if (!res.Restored)
            {
                ShowDirectorBanner(string.IsNullOrEmpty(res.Message) ? "未能恢复该分支。" : res.Message, true);
                return;
            }
            activeCompareResult = null;
            SyncDirectorControlsFromSession();
            RebuildDirectorFeed();

            var notes = new List<string>();
            notes.Add("已切换到分支「" + name + "」");
            if (res.PresetsChanged) notes.Add("注意：分支创建后预设文件已变更");
            if (res.RuntimeChanged && !IsRemoteProvider() && llamaClient.IsReady)
            {
                notes.Add("运行参数不同，已自动卸载旧模型待下次重载");
                await coordinator.UnloadLocalTextAsync("切换分支运行参数变更");
            }
            ShowDirectorBanner(string.Join(" · ", notes) + "。", res.PresetsChanged);
        }
        catch (Exception ex)
        {
            ShowDirectorBanner("切换分支失败：" + ex.Message, true);
        }
    }

    // ---- L3 Provider Switch, Local Assets, Runtime & Sampling ----

    void SwitchProvider(bool toRemote)
    {
        if (TextWorking) return;
        if (!toRemote)
        {
            directorSettings.Provider = "local";
            SaveDirectorSettingsQuietly();
            UpdateProviderButtonStyles();
            UpdateDirectorStatusUI();
            ShowDirectorBanner("已切换到本地 Qwen4 引擎（默认，绝不自动回退在线 API）。", false);
            return;
        }
        directorSettings.Provider = "remote";
        SaveDirectorSettingsQuietly();
        UpdateProviderButtonStyles();
        UpdateDirectorStatusUI();
        if (!Approved()) ShowDirectorBanner("填写接口地址，点击「确认服务地址」后再输入密钥。仅发送文字。",false);
    }

    void CommitRuntimeFromUi()
    {
        if (dirView == null || directorSession == null) return;
        var next = directorSession.State.Runtime.Clone();
        int ctxIdx = DC("dirCtxCombo").SelectedIndex;
        if (ctxIdx >= 0 && ctxIdx < ContextChoices.Length) next.Context = ContextChoices[ctxIdx];

        int kvIdx = DC("dirKvCombo").SelectedIndex;
        if (kvIdx >= 0 && kvIdx < KvChoices.Length) next.KvMode = KvChoices[kvIdx];

        int bkIdx = DC("dirBackendCombo").SelectedIndex;
        if (bkIdx >= 0 && bkIdx < BackendChoices.Length) next.Backend = BackendChoices[bkIdx];

        next.RepairLora = D<CheckBox>("dirRepairCheck").IsChecked == true;

        string layerText = (DBox("dirLayersBox").Text ?? "").Trim();
        int parsedLayer;
        if (layerText.Length == 0 || layerText == "自动" || layerText == "-1")
            next.GpuLayers = -1;
        else if (int.TryParse(layerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedLayer) && parsedLayer >= 0 && parsedLayer <= 256)
            next.GpuLayers = parsedLayer;
        else
            DBox("dirLayersBox").Text = next.GpuLayers < 0 ? "自动" : next.GpuLayers.ToString(CultureInfo.InvariantCulture);

        int chatLim;
        if (int.TryParse((DBox("dirChatLimitBox").Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out chatLim) && chatLim >= 32 && chatLim <= 32768)
        {
            directorSession.SetChatLimit(chatLim);
            directorSettings.ChatLimit = chatLim;
        }
        else
        {
            DBox("dirChatLimitBox").Text = directorSession.State.ChatLimit.ToString(CultureInfo.InvariantCulture);
        }

        bool reload = directorSession.SetRuntime(next);
        directorSettings.Context = next.Context;
        directorSettings.KvMode = next.KvMode;
        directorSettings.Backend = next.Backend;
        directorSettings.RepairLora = next.RepairLora;
        directorSettings.GpuLayers = next.GpuLayers;
        SaveDirectorSettingsQuietly();

        UpdateLocalSummaryText();
        UpdateDirectorStatusUI();
        if (reload && !IsRemoteProvider() && llamaClient.IsReady)
            ShowDirectorBanner("运行参数已变更，下次发送时将自动重载本地模型。", false);
    }

    void CommitRemoteSettingsFromUi()
    {
        if (dirView == null) return;
        if (syncingDirectorUi || TextWorking) return;
        string value = (DBox("dirOnlineUrlBox").Text ?? "").Trim();
        string url, models;
        string problem = RemoteOpenAiClient.NormalizeAndValidateEndpoint(value, out url, out models);
        if (problem.Length > 0)
        {
            if (value.Length > 0) DL("dirOnlineStatusText").Text = problem;
            value = "";
            url = "";
        }
        if (url != RemoteOpenAiClient.Endpoint(directorSettings.OnlineBaseUrl))
        {
            directorSettings.OnlineDataScopeAccepted = false;
            directorSettings.ApprovedEndpoint = "";
            directorSettings.OnlineRememberKey = false;
            secretStore.Bind(url);
            syncingDirectorUi = true;
            try {
                D<PasswordBox>("dirOnlineKeyBox").Password = "";
                D<CheckBox>("dirOnlineRememberCheck").IsChecked = false;
            } finally { syncingDirectorUi = false; }
            DL("dirOnlineStatusText").Text = value.Length > 0 ? "地址已更换。请确认新服务。" : problem;
        }
        directorSettings.OnlineBaseUrl = value;
        directorSettings.OnlineModel = (DBox("dirOnlineModelBox").Text ?? "").Trim();
        int timeout;
        if (int.TryParse((DBox("dirOnlineTimeoutBox").Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out timeout) && timeout >= 5 && timeout <= 600)
            directorSettings.OnlineTimeoutSeconds = timeout;
        else
            DBox("dirOnlineTimeoutBox").Text = directorSettings.OnlineTimeoutSeconds.ToString(CultureInfo.InvariantCulture);

        int cIdx = DC("dirOnlineCtxCombo").SelectedIndex;
        if (cIdx >= 0 && cIdx < ContextChoices.Length)
            directorSettings.OnlineContextLimit = ContextChoices[cIdx];

        directorSettings.OnlineSendSeed = D<CheckBox>("dirOnlineSendSeedCheck").IsChecked == true;
        SaveDirectorSettingsQuietly();
        UpdateDirectorStatusUI();
    }

    string CommitSamplingFromUi()
    {
        if (dirView == null || directorSession == null) return "";
        var inv = CultureInfo.InvariantCulture;
        double temp, topP, minP, repeat;
        int topK;
        long seed;

        if (!double.TryParse((DBox("dirTempBox").Text ?? "").Trim(), NumberStyles.Float, inv, out temp))
            return "温度（Temperature）格式无效。";
        if (!double.TryParse((DBox("dirTopPBox").Text ?? "").Trim(), NumberStyles.Float, inv, out topP))
            return "Top-P 格式无效。";
        if (!int.TryParse((DBox("dirTopKBox").Text ?? "").Trim(), NumberStyles.Integer, inv, out topK))
            return "Top-K 格式无效。";
        if (!double.TryParse((DBox("dirMinPBox").Text ?? "").Trim(), NumberStyles.Float, inv, out minP))
            return "Min-P 格式无效。";
        if (!double.TryParse((DBox("dirRepeatBox").Text ?? "").Trim(), NumberStyles.Float, inv, out repeat))
            return "RepeatPenalty 格式无效。";
        if (!long.TryParse((DBox("dirSeedBox").Text ?? "").Trim(), NumberStyles.Integer, inv, out seed))
            return "Seed 格式无效。";

        var candidate = new SamplingParams
        {
            Temperature = temp,
            TopP = topP,
            TopK = topK,
            MinP = minP,
            RepeatPenalty = repeat,
            Seed = seed
        };
        string err = candidate.Validate();
        if (!string.IsNullOrEmpty(err)) return err;
        directorSession.SetSampling(candidate);
        return "";
    }

    async void TestRemoteConnectionAsync()
    {
        CommitRemoteSettingsFromUi();
        if (!Approved()) { ApproveEndpoint(); return; }
        string chatUrl, modelsUrl;
        string urlErr = RemoteOpenAiClient.NormalizeAndValidateEndpoint(directorSettings.OnlineBaseUrl, out chatUrl, out modelsUrl);
        if (!string.IsNullOrEmpty(urlErr))
        {
            DL("dirOnlineStatusText").Text = urlErr;
            return;
        }

        DB("dirOnlineTestBtn").IsEnabled = false;
        DL("dirOnlineStatusText").Text = "正在测试连接…";
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, Math.Min(60, directorSettings.OnlineTimeoutSeconds)))))
            {
                ProviderTestResult res = await remoteClient.TestConnectionAsync(cts.Token);
                if (closing) return;
                string masked = SecretStore.Mask(res.Summary + (string.IsNullOrEmpty(res.Detail) ? "" : " · " + res.Detail), secretStore.GetEffectiveKey());
                DL("dirOnlineStatusText").Text = (res.Success ? "✓ " : "✕ ") + masked + " (" + res.LatencyMs + " ms)";
                UpdateDirectorStatusUI();
            }
        }
        catch (Exception ex)
        {
            if (!closing) DL("dirOnlineStatusText").Text = "✕ 测试失败：" + SecretStore.Mask(ex.Message, secretStore.GetEffectiveKey());
        }
        finally
        {
            if (!closing) DB("dirOnlineTestBtn").IsEnabled = true;
        }
    }

    async void ManualUnloadLocalModel()
    {
        if (TextWorking || IsRemoteProvider()) return;
        ShowDirectorBanner("正在卸载本地文字模型并释放显存…", false);
        try
        {
            await coordinator.UnloadLocalTextAsync("用户手动卸载");
            if (!closing) ShowDirectorBanner("已卸载本地文字模型并释放显存（当前对话与分支已保留）。", false);
        }
        catch (Exception ex)
        {
            if (!closing) ShowDirectorBanner("卸载失败：" + ex.Message, true);
        }
        finally
        {
            if (!closing) UpdateDirectorStatusUI();
        }
    }

    void UpdateLocalSummaryText()
    {
        if (dirView == null) return;
        var scan = cachedTextScan;
        if (scan == null)
        {
            DL("dirLocalSummary").Text = "尚未扫描本地 Qwen4 权重与 llama.cpp 运行包。";
            return;
        }
        string origin = scan.Origin == AssetOriginKind.External ? "External (原位复用)" :
                        scan.Origin == AssetOriginKind.AppOwned ? "AppOwned" : "未就绪";
        var sb = new StringBuilder();
        sb.Append("来源：").Append(origin);
        sb.Append("  ·  权重：").Append(scan.WeightsReady ? "✓ 已就绪" : "缺失");
        sb.Append("  ·  Repair LoRA：").Append(scan.RepairReady ? "✓" : "未找到");
        sb.Append("  ·  运行包：").Append(scan.AnyRuntimeReady ? string.Join("/", scan.BackendExePaths.Keys.ToArray()) : "缺失");
        if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
            sb.Append("\n权重目录：").Append(scan.ModelsRoot);
        if (!string.IsNullOrWhiteSpace(scan.RuntimeRoot))
            sb.Append("\n运行目录：").Append(scan.RuntimeRoot);
        if (scan.WeightsReady && !scan.RepairReady && directorSettings.RepairLora)
            sb.Append("\n缺少 Repair LoRA，请补齐或关闭下方修复选项。");
        if (!string.IsNullOrWhiteSpace(scan.PairingWarning))
            sb.Append("\n警告：").Append(scan.PairingWarning);
        DL("dirLocalSummary").Text = sb.ToString();
    }

    async void BrowseAndScanLocalModels(bool runtimeOnly = false)
    {
        try
        {
            string picked = null;
            using (var dlg = new Forms.FolderBrowserDialog
            {
                Description = "选择包含 Qwen4 权重（双分片）或 llama.cpp 运行包的目录（原位复用，不复制权重）",
                ShowNewFolderButton = false
            })
            {
                string preferred = runtimeOnly ? directorSettings.RuntimeRoot : directorSettings.ModelsRoot;
                if (!string.IsNullOrWhiteSpace(preferred) && Directory.Exists(preferred))
                    dlg.SelectedPath = preferred;
                if (dlg.ShowDialog(new Win32Owner(new WindowInteropHelper(win).Handle)) != Forms.DialogResult.OK)
                    return;
                picked = dlg.SelectedPath;
            }

            ShowDirectorBanner("正在扫描所选目录…", false);
            string homePath = StudioSetup.Home;
            string dl = StudioSetup.Active.Downloads ?? "";
            int ticket = ++scanTicket;
            var scan = await ScanPickedAsync(picked, homePath, dl, runtimeOnly);
            if (closing || ticket != scanTicket) return;
            cachedTextScan = scan;
            string appTextEngine = Path.Combine(homePath, "TextEngine");
            if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
            {
                directorSettings.ModelsRoot = scan.ModelsRoot;
                directorSettings.ModelsOrigin = IsUnderDirectory(scan.ModelsRoot, appTextEngine) ? "app_owned" : "external";
            }
            if (!string.IsNullOrWhiteSpace(scan.RuntimeRoot))
            {
                directorSettings.RuntimeRoot = scan.RuntimeRoot;
                directorSettings.RuntimeOrigin = IsUnderDirectory(scan.RuntimeRoot, appTextEngine) ? "app_owned" : "external";
            }
            SaveDirectorSettingsQuietly();
            UpdateLocalSummaryText();
            UpdateDirectorStatusUI();
            ShowDirectorBanner(LocalReady(scan)
                ? "已识别可用本地 Qwen4 权重与 llama.cpp 运行包（原位复用，0 B 复制）。"
                : (!string.IsNullOrWhiteSpace(scan.PairingWarning) ? scan.PairingWarning : "扫描完成，部分文件尚未找到，可点击「SHA256 校验」查看详情。"),
                !LocalReady(scan));
        }
        catch (Exception ex)
        {
            ShowDirectorBanner("扫描目录失败：" + ex.Message, true);
        }
    }

    async void VerifyLocalAssetsFullAsync()
    {
        if (TextWorking) return;
        int ticket = ++scanTicket;
        DB("dirVerifyLocalBtn").IsEnabled = false;
        ShowDirectorBanner("正在逐项计算 Qwen4 / llama.cpp 文件 SHA-256（大文件需数十秒）…", false);
        try
        {
            string homePath = StudioSetup.Home;
            string dl = StudioSetup.Active.Downloads ?? "";
            string mRoot = directorSettings.ModelsRoot ?? "";
            string rRoot = directorSettings.RuntimeRoot ?? "";
            using (var cts = new CancellationTokenSource())
            {
                var scan = await Task.Run(() => TextAssets.VerifyFull(homePath, dl, mRoot, rRoot, (msg, pct) => {
                    PostToUi(() => ShowDirectorBanner(pct >= 0 ? (msg + "  " + pct + "%") : msg, false));
                }, cts.Token));
                if (closing || ticket != scanTicket) return;
                cachedTextScan = scan;
                UpdateLocalSummaryText();
                UpdateDirectorStatusUI();

                var sb = new StringBuilder();
                sb.AppendLine("来源模式：" + scan.Origin);
                sb.AppendLine("权重就绪：" + (scan.WeightsReady ? "是" : "否") + "  ·  Repair LoRA：" + (scan.RepairReady ? "是" : "否") + "  ·  运行包就绪：" + (scan.AnyRuntimeReady ? "是" : "否"));
                if (!string.IsNullOrWhiteSpace(scan.PairingWarning))
                    sb.AppendLine("分片配对警告：" + scan.PairingWarning);
                sb.AppendLine();
                for (int i = 0; i < scan.Items.Length; i++)
                {
                    var it = scan.Items[i];
                    sb.AppendLine("[" + it.Status + "] " + it.Label + " (" + it.FileName + ")");
                    if (!string.IsNullOrWhiteSpace(it.FoundPath)) sb.AppendLine("    路径：" + it.FoundPath);
                    if (!string.IsNullOrWhiteSpace(it.Detail)) sb.AppendLine("    说明：" + it.Detail);
                }
                ShowDirectorBanner("SHA-256 校验完成。", !(scan.WeightsReady && scan.AnyRuntimeReady));
                ShowDirectorModal("本地文字引擎 SHA-256 校验报告", "校验失败的文件会原位保留，绝不会被删除。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
            }
        }
        catch (Exception ex)
        {
            if (!closing) ShowDirectorBanner("校验失败：" + ex.Message, true);
        }
        finally
        {
            if (!closing) DB("dirVerifyLocalBtn").IsEnabled = true;
        }
    }

    void CopyLocalDownloadLinks()
    {
        try
        {
            var m = TextAssets.LoadManifest();
            var lines = new List<string>();
            lines.Add("# " + m.ModelRepo);
            for (int i = 0; i < m.Weights.Length; i++)
                lines.Add(m.Weights[i].Name + "\n" + m.Weights[i].Url);
            lines.Add("");
            lines.Add("# llama.cpp " + m.RuntimeBuild);
            for (int i = 0; i < m.RuntimePacks.Length; i++)
                lines.Add(m.RuntimePacks[i].Name + "\n" + m.RuntimePacks[i].Url);
            CopyToClipboard(string.Join(Environment.NewLine, lines), "已复制 Qwen4 与 llama.cpp 官方下载链接");
        }
        catch (Exception ex)
        {
            ShowDirectorBanner("读取清单失败：" + ex.Message, true);
        }
    }

    // ---- L3 11-Preset Manager ----

    PresetStatusItem[] cachedPresetStatuses = new PresetStatusItem[0];

    void RefreshPresetFileCombo()
    {
        if (dirView == null || promptCatalog == null) return;
        try
        {
            cachedPresetStatuses = promptCatalog.ListStatuses();
            var labels = new string[cachedPresetStatuses.Length];
            int customCount = 0;
            int errCount = 0;
            for (int i = 0; i < cachedPresetStatuses.Length; i++)
            {
                var st = cachedPresetStatuses[i];
                string badge = !string.IsNullOrEmpty(st.StructuralError) ? " [结构错误]" :
                               st.IsCustomized ? " [已自定义]" :
                               !st.ExistsOnDisk ? " [内置出厂]" : " [出厂一致]";
                if (st.IsCustomized) customCount++;
                if (!string.IsNullOrEmpty(st.StructuralError)) errCount++;
                labels[i] = st.FileName + badge;
            }
            int prevIdx = DC("dirPresetFileCombo").SelectedIndex;
            DC("dirPresetFileCombo").ItemsSource = labels;
            DC("dirPresetFileCombo").SelectedIndex = (prevIdx >= 0 && prevIdx < labels.Length) ? prevIdx : 0;
            DL("dirPresetStatusText").Text = string.Format(CultureInfo.InvariantCulture,
                "共 11 份预设 · 已自定义 {0} 份 · 错误 {1} 份（目录：{2}）",
                customCount, errCount, promptCatalog.UserDirectory);
        }
        catch (Exception ex)
        {
            DL("dirPresetStatusText").Text = "预设状态读取失败：" + ex.Message;
        }
    }

    int SelectedPresetId()
    {
        int idx = DC("dirPresetFileCombo").SelectedIndex;
        if (idx < 0 || idx >= cachedPresetStatuses.Length) return 9;
        return cachedPresetStatuses[idx].Id;
    }

    void EditSelectedPresetFile()
    {
        EnsureDirectorInitializedOnDisk();
        RefreshPresetFileCombo();
        int idx = DC("dirPresetFileCombo").SelectedIndex;
        if (idx < 0 || idx >= cachedPresetStatuses.Length) return;
        string path = cachedPresetStatuses[idx].UserPath;
        if (!File.Exists(path))
        {
            ShowDirectorBanner("用户预设副本尚未生成：" + path, true);
            return;
        }
        Open(path);
        ShowDirectorBanner("已打开预设用户副本，保存后点击「重新加载」生效（进行中的请求仍使用原有快照）。", false);
    }

    void ReloadPresetsWithReport()
    {
        EnsureDirectorInitializedOnDisk();
        var snap = promptCatalog.CaptureSnapshot(true);
        RefreshPresetFileCombo();
        if (snap.IsValid)
            ShowDirectorBanner("已重新加载 11 份预设（自定义 " + snap.CustomizedFiles.Count + " 份），下次请求起生效。", false);
        else
            ShowDirectorBanner("预设重新加载发现结构错误：" + string.Join("；", snap.Errors), true);
    }

    void ShowSelectedPresetDiff()
    {
        int id = SelectedPresetId();
        string diff = promptCatalog.BuildFactoryDiff(id);
        ShowDirectorModal("预设与出厂版本对比 · " + PromptCatalog.FactoryFileName(id),
            "原始字节对比（出厂内嵌版本 vs 用户副本）。",
            diff, null, null, "关闭", CloseDirectorModal, null, null);
    }

    void RestoreSelectedPresetFactory()
    {
        EnsureDirectorInitializedOnDisk();
        int id = SelectedPresetId();
        string file = PromptCatalog.FactoryFileName(id);
        ShowDirectorModal(
            "确认恢复出厂预设 · " + file,
            "系统会先将您当前修改备份为 .bak-yyyyMMdd-HHmmss 文件，再恢复出厂原件。",
            "目标预设：" + file + "\n用户目录：" + promptCatalog.UserDirectory + "\n\n确认继续恢复出厂原件吗？",
            null, null,
            "备份并恢复出厂",
            () => {
                try
                {
                    string backupPath = promptCatalog.BackupAndRestoreFactory(id);
                    CloseDirectorModal();
                    RefreshPresetFileCombo();
                    ShowDirectorBanner("已恢复出厂原件" + (string.IsNullOrEmpty(backupPath) ? "。" : ("（原文件已备份至 " + Path.GetFileName(backupPath) + "）。")), false);
                }
                catch (Exception ex)
                {
                    DL("dirModalSubtitle").Text = "恢复失败：" + ex.Message;
                }
            },
            "取消",
            CloseDirectorModal);
    }

    void ShowPresetConflictsModal()
    {
        var snap = promptCatalog.CaptureSnapshot(true);
        var st = directorSession.State;
        ConflictReport rep = promptCatalog.InspectConflicts(snap, st.Mode, st.Creativity, st.Intensity, st.LockedText);

        var sb = new StringBuilder();
        sb.AppendLine("=== 1. 结构完整性检查 ===");
        if (rep.StructuralErrors.Count == 0) sb.AppendLine("✓ 全部 11 份预设结构与占位符完整。");
        else foreach (string e in rep.StructuralErrors) sb.AppendLine("✕ " + e);

        sb.AppendLine();
        sb.AppendLine("=== 2. 已自定义预设文件 ===");
        if (rep.CustomizedFiles.Count == 0) sb.AppendLine("（全部与出厂 SHA-256 逐字节一致）");
        else foreach (string c in rep.CustomizedFiles) sb.AppendLine("• " + c);

        sb.AppendLine();
        sb.AppendLine("=== 3. 当前参数静态提示 ===");
        if (rep.Advisories.Count == 0) sb.AppendLine("（当前组合无额外静态冲突提示）");
        else foreach (string a in rep.Advisories) sb.AppendLine("• " + a);

        sb.AppendLine();
        sb.AppendLine("=== 4. 已知保留措辞说明（属于刻意保留的原始设计，并非文件损坏）===");
        if (rep.IntentionalPresetNotes.Count == 0)
        {
            sb.AppendLine("• 09/04 预设 L10、L15，06 预设 L3，15 预设 L18「挡位」均为刻意保留的原始提示词措辞，非文件损坏。");
        }
        else
        {
            foreach (string n in rep.IntentionalPresetNotes) sb.AppendLine("• " + n);
        }

        ShowDirectorModal("预设结构与静态冲突检查", "已知措辞张力仅作透明提示，绝不判定为文件损坏。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
    }

    // ---- L3 Request Transparency Inspector & Sanitized Export ----

    void ShowComposedRulesModal()
    {
        var snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid) { ShowDirectorBanner("预设错误：" + string.Join("；", snap.Errors), true); return; }
        var st = directorSession.State;
        string rules = PromptComposer.ComposeSystemRules(snap, st, DirectorActionKind.Normal, st.History.Count, st.OutputLanguage, st.SystemLanguage);
        var route = PromptComposer.BuildRouting(st, DirectorActionKind.Normal, st.History.Count, st.OutputLanguage, st.SystemLanguage, false);
        string body = "规则路由：" + string.Join(" → ", route.ToArray()) + "\n\n" +
                      "================ 组合后的 System 规则 ================\n" +
                      (string.IsNullOrEmpty(rules) ? "（空 — 自由聊天或预设已关闭且无固定要求）" : rules);
        ShowDirectorModal("查看组合规则 (/查看预设)", "本地与在线 API 发送完全一致的系统规则。", body, null, null, "关闭", CloseDirectorModal, null, null);
    }

    void ShowCurrentParamsModal()
    {
        var st = directorSession.State;
        var p = st.Params;
        var r = st.Runtime;
        var sb = new StringBuilder();
        sb.AppendLine("推理来源：" + (IsRemoteProvider() ? "在线 OpenAI 兼容 API（模型：" + directorSettings.OnlineModel + "）" : "本地 Qwen4（" + (llamaClient != null ? llamaClient.EffectiveBackendSummary : "未加载") + "）"));
        sb.AppendLine("当前模式：" + PromptComposer.ModeDisplayName(st.Mode) + "  ·  分支：" + st.BranchName);
        sb.AppendLine("系统预设：" + st.Preset + " (" + st.SystemLanguage + ")  ·  输出语言：" + st.OutputLanguage + "  ·  风格：" + st.Style);
        sb.AppendLine("创作自由度：" + st.Creativity + "  ·  内容尺度：" + st.Intensity + " (" + st.IntensitySource + ")  ·  描述长度：" + (st.CustomLength > 0 ? ("自定义 " + st.CustomLength) : ("档位 " + st.LengthLevel)));
        sb.AppendLine("自动续写：" + (st.AutoContinue.HasValue ? (st.AutoContinue.Value ? "强制开" : "强制关") : "按模式默认") + "（实际生效：" + (st.EffectiveAutoContinue ? "开" : "关") + "）");
        sb.AppendLine("对话轮数：" + st.History.Count + "  ·  闲聊上限：" + st.ChatLimit);
        sb.AppendLine("固定要求：" + (string.IsNullOrWhiteSpace(st.LockedText) ? "（无）" : st.LockedText));
        sb.AppendLine("已确认稿件：" + (string.IsNullOrWhiteSpace(st.ConfirmedDraft) ? "（无）" : FirstLineSnippet(st.ConfirmedDraft, 60)));
        sb.AppendLine();
        sb.AppendLine("采样参数：Temp=" + p.Temperature + "  Top-P=" + p.TopP + "  Top-K=" + p.TopK + "  Min-P=" + p.MinP + "  Repeat=" + p.RepeatPenalty + "  Seed=" + p.Seed);
        sb.AppendLine("本机运行：Context=" + r.Context + "  KV=" + r.KvMode + "  RepairLoRA=" + r.RepairLora + "  Backend=" + r.Backend + "  GpuLayers=" + (r.GpuLayers < 0 ? "自动" : r.GpuLayers.ToString(CultureInfo.InvariantCulture)) + "  空闲卸载=" + directorSettings.IdleUnloadSeconds + "s");
        ShowDirectorModal("当前视觉导演参数 (/查看参数)", "本摘要不包含任何 API 密钥或私密凭据。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
    }

    void ShowArchitectureModal()
    {
        var snap = promptCatalog.CaptureSnapshot(true);
        var st = directorSession.State;
        var route = PromptComposer.BuildRouting(st, DirectorActionKind.Normal, st.History.Count, st.OutputLanguage, st.SystemLanguage, false);
        var sb = new StringBuilder();
        sb.AppendLine("架构模式：单套 11 份预设组合器 + 可切换 ITextInferenceClient（本地 Qwen4 / 在线 API 严格同构）");
        sb.AppendLine("当前引擎：" + (IsRemoteProvider() ? "在线 API (" + directorSettings.OnlineModel + ")" : "本地 llama-server (" + directorSettings.ModelsOrigin + ")"));
        sb.AppendLine("当前路由：" + string.Join(" → ", route.ToArray()));
        sb.AppendLine();
        sb.AppendLine("11 份预设来源与 SHA-256（" + (snap.FromEmbeddedFallback ? "内置出厂回退" : "用户副本目录") + "）：");
        foreach (var kv in snap.Hashes.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            bool custom = snap.CustomizedFiles.Contains(kv.Key);
            sb.AppendLine("  " + kv.Key + (custom ? " [已自定义]" : " [出厂]") + "  " + kv.Value.Substring(0, Math.Min(16, kv.Value.Length)) + "…");
        }
        ShowDirectorModal("架构与规则来源 (/查看架构)", "查看当前规则编排与预设哈希。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
    }

    void TriggerPreviewRequest()
    {
        if (TextWorking || !ValidateLength()) return;
        if (!IsRemoteProvider() && (!llamaClient.IsReady || !llamaClient.Matches(directorSession.State.Runtime)))
        {
            ShowDirectorModal(
                "提交前预览 (/预览)",
                "本地模型尚未加载，或参数已更改。",
                "选择「快速估算预览」将立即用本地估算器生成完整请求预览（零加载耗时、不占显存）；\n选择「加载模型精确预览」将先启动本地 llama-server（约需数十秒）以获取精确 tokenize 计数。",
                null, null,
                "快速估算预览",
                () => { CloseDirectorModal(); ExecutePreviewRequestAsync(false); },
                "加载模型精确预览",
                () => { CloseDirectorModal(); ExecutePreviewRequestAsync(true); });
            return;
        }
        ExecutePreviewRequestAsync(false);
    }

    async void ExecutePreviewRequestAsync(bool allowModelLoad)
    {
        var snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid) { ShowDirectorBanner("预设错误：" + string.Join("；", snap.Errors), true); return; }
        string raw = dirInput != null ? (dirInput.Text ?? "").Trim() : "";
        if (raw.Length == 0) raw = "（示例输入：预览当前规则与请求体）";

        directorOpActive = true;
        UpdateDirectorStatusUI();
        ShowDirectorBanner(allowModelLoad ? "正在加载模型并计算精确预览…" : "正在生成请求预览…", false);
        try
        {
            using (var cts = new CancellationTokenSource())
            {
                activeTextUiCts = cts;
                RequestPlan plan = await coordinator.RunTextOperationAsync<RequestPlan>(allowModelLoad, async (serial, client, token) => {
                    return await directorSession.PreviewTurnAsync(
                        snap, DirectorActionKind.Normal, raw, false, client,
                        allowModelLoad, directorSettings.OnlineSendSeed, promptRevision, referenceRevision,
                        stageMsg => PostToUi(() => ShowDirectorBanner(stageMsg, false)), token).ConfigureAwait(false);
                }, cts.Token);

                if (closing) return;
                ShowDirectorBanner("", false);
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                string bodyJson = PrettyJson(ser.Serialize(plan.BuildRequestBody()));
                var sb = new StringBuilder();
                sb.AppendLine("推理来源：" + plan.Provider + " (" + plan.ProviderModelName + ")");
                sb.AppendLine("规则路由：" + string.Join(" → ", plan.Route.ToArray()));
                sb.AppendLine("输入 Token：" + plan.InputTokens + (plan.TokensEstimated ? "（本地估算）" : "（模型精确计数）")
                    + " / 上下文 " + plan.EffectiveContext + "  ·  MaxTokens：" + plan.MaxTokens
                    + (plan.HistoryCompressed ? ("  ·  历史已压缩（省略 " + plan.OmittedTurns + " 轮）") : ""));
                sb.AppendLine();
                sb.AppendLine("==== 实际提交 JSON 请求体（不含任何 Authorization 头与密钥）====");
                sb.AppendLine(bodyJson);

                ShowDirectorModal("提交前请求预览 (/预览)", "下方 JSON 与实际发送给后端的请求体字段一致。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
            }
        }
        catch (Exception ex)
        {
            if (!closing) ShowDirectorBanner("预览失败：" + SecretStore.Mask(ex.Message, secretStore.GetEffectiveKey()), true);
        }
        finally
        {
            directorOpActive = false;
            activeTextUiCts = null;
            if (!closing) UpdateDirectorStatusUI();
        }
    }

    void ShowLastRequestsModal()
    {
        if (directorSession.LastRequests.Count == 0)
        {
            ShowDirectorBanner("尚无最近请求记录，请先发送一次消息或运行润色。", false);
            return;
        }
        var exported = DirectorSnapshot.BuildSanitizedExport(directorSession.LastRequests);
        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string text = PrettyJson(ser.Serialize(exported));
        ShowDirectorModal("最近完整请求 (/查看完整)", "包含本次操作的全部子请求（含自动续写与对比候选，含消息原文，请勿直接分享）。", text, null, null, "关闭", CloseDirectorModal, null, null);
    }

    void TriggerTokenBreakdown()
    {
        if (TextWorking) return;
        if (directorSession.LastRequests.Count == 0)
        {
            ShowDirectorBanner("尚无请求记录，发送一次对话后即可查看 Token 占用分解。", false);
            return;
        }
        if (!IsRemoteProvider() && !llamaClient.IsReady)
        {
            ShowDirectorModal(
                "Token 占用分解 (/查看占用)",
                "本地模型当前未加载。",
                "选择「快速估算」立即计算系统规则/历史/本轮的 Token 占比；\n选择「加载模型精确计数」将加载本地 llama-server 进行精确分词统计。",
                null, null,
                "快速估算",
                () => { CloseDirectorModal(); ExecuteTokenBreakdownAsync(false); },
                "加载模型精确计数",
                () => { CloseDirectorModal(); ExecuteTokenBreakdownAsync(true); });
            return;
        }
        ExecuteTokenBreakdownAsync(false);
    }

    async void ExecuteTokenBreakdownAsync(bool allowModelLoad)
    {
        RequestRecord latest = directorSession.LastRequests[directorSession.LastRequests.Count - 1];
        directorOpActive = true;
        UpdateDirectorStatusUI();
        try
        {
            using (var cts = new CancellationTokenSource())
            {
                activeTextUiCts = cts;
                TokenBreakdown bd = await coordinator.RunTextOperationAsync<TokenBreakdown>(allowModelLoad, async (serial, client, token) => {
                    return await directorSession.ComputeTokenBreakdownAsync(
                        latest, client, allowModelLoad,
                        stageMsg => PostToUi(() => ShowDirectorBanner(stageMsg, false)), token).ConfigureAwait(false);
                }, cts.Token);

                if (closing) return;
                ShowDirectorBanner("", false);
                var sb = new StringBuilder();
                sb.AppendLine("统计方式：" + (bd.Estimated ? "本地 UTF-8/CJK 估算" : "本地模型精确分词"));
                sb.AppendLine("有效上下文窗口：" + bd.EffectiveContext + " tokens");
                sb.AppendLine("  • 系统规则（System）：" + bd.SystemTokens + " tokens");
                sb.AppendLine("  • 历史对话（History）：" + bd.HistoryTokens + " tokens");
                sb.AppendLine("  • 本轮输入（Current）：" + bd.CurrentTurnTokens + " tokens");
                sb.AppendLine("  • 输入合计：" + bd.TotalInputTokens + " tokens");
                sb.AppendLine("  • 预留输出上限（max_tokens）：" + bd.RequestedMaxTokens + " tokens");
                ShowDirectorModal("Token 占用分解 (/查看占用)", "按该次请求发生时的有效上下文计算。", sb.ToString(), null, null, "关闭", CloseDirectorModal, null, null);
            }
        }
        catch (Exception ex)
        {
            if (!closing) ShowDirectorBanner("计算 Token 占用失败：" + ex.Message, true);
        }
        finally
        {
            directorOpActive = false;
            activeTextUiCts = null;
            if (!closing) UpdateDirectorStatusUI();
        }
    }

    void TriggerSanitizedExport()
    {
        if (directorSession.LastRequests.Count == 0)
        {
            ShowDirectorBanner("尚无最近请求可供导出。", false);
            return;
        }
        string warn =
            "导出 JSON 文件将包含最近一次操作（含全部自动续写 / 对比子请求）的：\n" +
            "  • 提示词文本、组合系统规则与历史消息内容\n" +
            "  • 规则路由、参数设置与耗时/Token 统计\n\n" +
            "隐私版移除消息正文、个人设置和服务标识。原文版保留正文，其中可能含路径、密钥及个人信息。两版均不导出鉴权头。\n" +
            "导出内容不会自动写入剪贴板，请确认保存位置安全。";

        ShowDirectorModal(
            "确认导出脱敏请求 JSON (/导出请求)",
            "文件包含对话与提示词正文，请自行妥善保管。",
            warn, null, null,
            "导出隐私版",
            () => {
                CloseDirectorModal();
                SaveSanitizedExportWithDialog(true);
            },
            "导出含原文版",
            () => { CloseDirectorModal(); SaveSanitizedExportWithDialog(false); });
    }

    void SaveSanitizedExportWithDialog(bool privacy)
    {
        coordinator.PauseIdleTimerForExport(true);
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "导出脱敏请求 JSON",
                Filter = "JSON 文件|*.json|所有文件|*.*",
                FileName = "qwenstudio-director-request-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json"
            };
            if (dlg.ShowDialog(win) == true)
            {
                DirectorSnapshot.WriteExportJson(dlg.FileName, directorSession.LastRequests, privacy);
                ShowDirectorBanner("已导出脱敏请求 JSON 至：" + dlg.FileName + "（未复制到剪贴板）。", false);
            }
        }
        catch (Exception ex)
        {
            ShowDirectorBanner("导出失败：" + ex.Message, true);
        }
        finally
        {
            coordinator.PauseIdleTimerForExport(false);
        }
    }

    // ---- Inner Modal Helper & Image Handoff 3-Choice Dialog ----

    void ShowDirectorModal(
        string title,
        string subtitle,
        string body,
        string inputLabel,
        string inputInitial,
        string primaryText,
        Action onPrimary,
        string secondaryText,
        Action onSecondary)
    {
        if (dirModalOverlay == null) return;
        DL("dirModalTitle").Text = title ?? "";
        DL("dirModalSubtitle").Text = subtitle ?? "";
        DL("dirModalSubtitle").Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;

        activeModalCopyText = body ?? "";
        DBox("dirModalBody").Text = activeModalCopyText;
        D<Border>("dirModalBodyBorder").Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;
        DB("dirModalCopy").Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;

        bool hasInput = !string.IsNullOrEmpty(inputLabel);
        D<StackPanel>("dirModalInputRow").Visibility = hasInput ? Visibility.Visible : Visibility.Collapsed;
        if (hasInput)
        {
            DL("dirModalInputLabel").Text = inputLabel;
            DBox("dirModalInputBox").Text = inputInitial ?? "";
        }

        modalPrimaryAction = onPrimary;
        modalSecondaryAction = onSecondary;
        DB("dirModalPrimary").Content = string.IsNullOrEmpty(primaryText) ? "确定" : primaryText;
        DB("dirModalSecondary").Visibility = string.IsNullOrEmpty(secondaryText) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrEmpty(secondaryText)) DB("dirModalSecondary").Content = secondaryText;

        dirModalOverlay.Visibility = Visibility.Visible;
        if (hasInput) DBox("dirModalInputBox").Focus();
        else DB("dirModalPrimary").Focus();
    }

    void CloseDirectorModal()
    {
        if (dirModalOverlay == null) return;
        dirModalOverlay.Visibility = Visibility.Collapsed;
        modalPrimaryAction = null;
        modalSecondaryAction = null;
    }

    // Returns 0 = Wait for local text to finish, 1 = Stop text & use applied prompt, 2 = Cancel
    int PromptImageHandoffChoice()
    {
        int result = 2;
        var dlg = new Window
        {
            Owner = win,
            Title = "显存切换确认",
            Width = 450,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13
        };
        foreach (string key in tokens.Split(' '))
        {
            if (win.Resources.Contains(key)) dlg.Resources[key] = win.Resources[key];
        }
        dlg.SetResourceReference(Window.BackgroundProperty, "pop");
        dlg.SetResourceReference(Window.ForegroundProperty, "text");

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        var title = new TextBlock { Text = "本地文字助手正在运行", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "text");
        var desc = new TextBlock
        {
            Text = "为避免显存冲突，开始生图前需要等待本地文字助手结束或立即停止它并释放显存。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "dim");

        var buttons = new StackPanel { Orientation = Orientation.Vertical };
        var btnWait = MakeHandoffDialogButton("等待文字完成并自动开始生图", true);
        var btnStop = MakeHandoffDialogButton("停止文字并使用已应用稿件", false);
        var btnCancel = MakeHandoffDialogButton("取消", false);

        btnWait.Click += delegate { result = 0; dlg.DialogResult = true; };
        btnStop.Click += delegate { result = 1; dlg.DialogResult = true; };
        btnCancel.Click += delegate { result = 2; dlg.DialogResult = false; };

        buttons.Children.Add(btnWait);
        buttons.Children.Add(btnStop);
        buttons.Children.Add(btnCancel);

        root.Children.Add(title);
        root.Children.Add(desc);
        root.Children.Add(buttons);
        dlg.Content = root;
        dlg.PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape) { result = 2; dlg.DialogResult = false; e.Handled = true; }
        };
        dlg.ShowDialog();
        return result;
    }

    static Button MakeHandoffDialogButton(string text, bool accent)
    {
        var b = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(12, 8, 12, 8),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal
        };
        b.SetResourceReference(Control.BackgroundProperty, accent ? "accentFill" : "field");
        b.SetResourceReference(Control.ForegroundProperty, accent ? "mint" : "text");
        b.SetResourceReference(Control.BorderBrushProperty, accent ? "mint" : "stroke");
        return b;
    }

    // ---- Exit / Teardown Safety ----

    bool ConfirmCloseWithDirector()
    {
        if (!TextWorking) return true;
        return MessageBox.Show(win, "AI 视觉导演正在加载或生成文字。退出会中断当前文字任务并释放模型，确定退出吗？",
            "千问画室", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    void CloseDirectorForExit()
    {
        CancelActiveTextUi();
        if (handoffCts != null)
        {
            try { handoffCts.Cancel(); } catch (Exception) { }
        }
        if (directorSession != null) directorSession.NewSession();
        if (secretStore != null) secretStore.ClearSessionOnly();
        SaveDirectorSettingsQuietly();
    }

    void DisposeDirector()
    {
        streamFlushTimer.Stop();
        CancelActiveTextUi();
        if (handoffCts != null)
        {
            try { handoffCts.Cancel(); } catch (Exception) { }
        }
        if (coordinator != null)
        {
            coordinator.StateChanged -= OnCoordinatorStateChanged;
            try { coordinator.Dispose(); } catch (Exception) { }
        }
        if (llamaClient != null) { try { llamaClient.Dispose(); } catch (Exception) { } }
        if (remoteClient != null) { try { remoteClient.Dispose(); } catch (Exception) { } }
        if (textBackend != null) { try { textBackend.Dispose(); } catch (Exception) { } }
        if (secretStore != null) { try { secretStore.ClearSessionOnly(); } catch (Exception) { } }
    }

    // ---- Small Utilities ----

    void CopyToClipboard(string text, string okMsg)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
            if (DirectorOpen) ShowDirectorBanner(okMsg, false);
            else Say(okMsg);
        }
        catch (Exception)
        {
            if (DirectorOpen) ShowDirectorBanner("剪贴板正忙，请重试。", true);
            else Say("剪贴板正忙，请重试");
        }
    }

    static bool IsUnderDirectory(string path, string rootDir)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(rootDir)) return false;
        try
        {
            string a = Path.GetFullPath(path).TrimEnd('\\', '/') + "\\";
            string b = Path.GetFullPath(rootDir).TrimEnd('\\', '/') + "\\";
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    static string PrettyJson(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(raw.Length + 128);
        int indent = 0;
        bool inStr = false;
        bool esc = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (inStr)
            {
                sb.Append(c);
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            switch (c)
            {
                case '"':
                    inStr = true;
                    sb.Append(c);
                    break;
                case '{':
                case '[':
                    sb.Append(c).Append('\n').Append(' ', (++indent) * 2);
                    break;
                case '}':
                case ']':
                    indent = Math.Max(0, indent - 1);
                    sb.Append('\n').Append(' ', indent * 2).Append(c);
                    break;
                case ',':
                    sb.Append(c).Append('\n').Append(' ', indent * 2);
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

    sealed class Win32Owner : Forms.IWin32Window
    {
        public Win32Owner(IntPtr handle) { Handle = handle; }
        public IntPtr Handle { get; private set; }
    }
}
