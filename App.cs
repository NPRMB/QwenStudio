using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

[assembly: AssemblyTitle("千问画室 · 无审查版")]
[assembly: AssemblyProduct("千问画室 · 无审查版")]
[assembly: AssemblyVersion("4.0.0.2")]
[assembly: AssemblyFileVersion("4.0.0.2")]
[assembly: AssemblyInformationalVersion("4.0.0-beta2")]

internal sealed partial class Desk : IDisposable
{
    static readonly string dir = AppDomain.CurrentDomain.BaseDirectory;
    static string root {get{return StudioSetup.Active.Runtime;}}
    static string output {get{return Path.Combine(StudioSetup.Active.Work,"output");}}
    static string settings {get{return Path.Combine(StudioSetup.Config,"settings.json");}}
    static string log {get{return Path.Combine(StudioSetup.Data, "runtime", "ComfyUI.log");}}
    static Stream Resource(string n) { return typeof(Desk).Assembly.GetManifestResourceStream(n); }
    static string ReadResource(string n)
    {
        using (var r = new StreamReader(Resource(n))) return r.ReadToEnd();
    }

    readonly Window win = (Window)XamlReader.Load(Resource("panel.xaml"));
    readonly Backend backend = new Backend(root, log);
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8000000 };
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
    readonly int[] widths = Defaults.Sizes(StudioSetup.Active.Size,false), heights = Defaults.Sizes(StudioSetup.Active.Size,true);
    int ratio;
    string current;
    bool dirty, loaded, closing;
    double fraction;

    T At<T>(string n) where T : class { return (T)win.FindName(n); }
    Button B(string n) { return At<Button>(n); }
    TextBlock L(string n) { return At<TextBlock>(n); }
    TextBox Box(string n) { return At<TextBox>(n); }
    CheckBox RandomSeed { get { return At<CheckBox>("random"); } }
    void Say(string text)
    {
        L("msg").Text = text;
        L("msg").ToolTip = text;
    }

    void Fill(double value)
    {
        fraction = Math.Min(1, Math.Max(0, value));
        var bar=At<Border>("bar");
        double target=At<Border>("track").ActualWidth*fraction;
        double prior=bar.ActualWidth;
        bar.Width=target;
        if(Animate && target>prior && job!=null) Tween(bar, FrameworkElement.WidthProperty,prior,target,180);
        Dive(fraction,sending || job!=null);
    }

    void Pick(int index)
    {
        ratio = index;
        L("pixels").Text = widths[index] + " × " + heights[index];
        UpdateDimensions();
        Reveal(At<Grid>("artboard"));
        int i = 0;
        foreach (Button b in At<Panel>("sizes").Children)
        {
            bool on = i++ == index;
            b.Background = Tone(on ? "accentFill" : "panel");
            b.BorderBrush = Tone(on ? "mint" : "stroke");
            b.Foreground = Tone(on ? "mint" : "dim");
        }
        Changed();
    }

    void Changed()
    {
        Box("seed").IsReadOnly = RandomSeed.IsChecked == true;
        Box("seed").Opacity = Box("seed").IsReadOnly ? .68 : 1;
        if (!loaded) return;
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    void Save()
    {
        saveTimer.Stop();
        if (!dirty) return;
        try
        {
            string data = json.Serialize(new {
                width = widths[ratio], height = heights[ratio],
                random = RandomSeed.IsChecked == true, seed = Box("seed").Text,
                theme = themes[themeIndex].Key, motion = motion
            });
            string tmp = settings + ".tmp";
            File.WriteAllText(tmp, data);
            if (File.Exists(settings)) File.Replace(tmp, settings, null);
            else File.Move(tmp, settings);
            dirty = false;
        }
        catch (Exception e) { Say("参数保存失败  ·  " + e.Message); }
    }

    void Restore()
    {
        int selected = 0;
        if (File.Exists(settings))
        {
            try
            {
                Map saved = json.Deserialize<Map>(File.ReadAllText(settings));
                for (int i = 0; i < widths.Length; i++)
                    if (widths[i] == (int)saved["width"] && heights[i] == (int)saved["height"]) selected = i;
                RandomSeed.IsChecked = (bool)saved["random"];
                Box("seed").Text = (string)saved["seed"];
                object option;
                if (saved.TryGetValue("theme",out option))
                    for(int i=0;i<themes.Length;i++) if(themes[i].Key==option as string) themeIndex=i;
                if (saved.TryGetValue("motion",out option) && option is int && (int)option>=0 && (int)option<=2)
                    motion=(int)option;
                dirty = saved.ContainsKey("prompt");
            }
            catch (Exception e) { Say("无法还原部分参数  ·  " + e.Message); }
        }
        Pick(selected);
        loaded = true;
        if (dirty) Save();
    }

    void ShowFile(string path)
    {
        if (path == null) return;
        var image = new BitmapImage();
        using (var s = File.OpenRead(path))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = s;
            image.EndInit();
        }
        results[Mode] = FromPixels(image,path);
        DisplayPreview(false);
    }

    void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { Say(e.Message); }
    }

    void Init()
    {
        SetupView();
        Restore();
        SetupEditing();
        SetupThemes();
        SetupProfessional();
        SetupDirector();
        B("noticeBadge").Click+=delegate {ReviewNotice();};
        B("reviewNotice").Click+=delegate {ReviewNotice();};
        SetupOutage();
        SetupTaskbar();
        WireSupportButton();
        B("supportButton").Click+=delegate {ShowSupport();};
        B("supportButton").MouseEnter+=delegate {Heartbeat(At<FrameworkElement>("supportHeart"),false);};
        B("manage").Click += delegate {
            if(Busy || TextWorking) return;
            if(MessageBox.Show(win,"进入向导会关闭当前后端并清空本次未保存的提示词和预览。已保存的图片会保留。继续吗？",
                "环境管理", MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK) {
                ConfigureAgain=true; win.Close();
            }
        };
        B("clear").Click += delegate { Box("prompt").Clear(); Box("prompt").Focus(); };
        B("retry").Click += delegate { Boot(); };
        B("logs").Click += delegate { Open(log); };
        B("folder").Click += delegate { Open(output); };
        At<Image>("preview").MouseLeftButtonUp += delegate {
            if (showingOriginal) Expand(true);
            else if (current != null) Open(current);
        };
        RandomSeed.Checked += delegate { Changed(); };
        RandomSeed.Unchecked += delegate { Changed(); };
        Box("prompt").TextChanged += delegate {
            L("count").Text = Box("prompt").Text.Length + " 字";
            L("hint").Visibility = Box("prompt").Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!applyingProgrammaticPrompt)
            {
                promptRevision++;
                OnMainPromptMutated();
            }
        };
        Box("seed").TextChanged += delegate { Changed(); };
        At<Border>("track").SizeChanged += delegate { Fill(fraction); };
        B("generate").Click += delegate { Generate(); };
        B("cancel").Click += delegate { CancelJob(); };
        win.PreviewKeyDown += (s,e) => {
            if (!e.Handled && !DirectorOpen && !OnboardingOpen && !FeatureGuideOpen && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Generate();
            }
        };
        win.SourceInitialized += delegate {
            int on = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 20, ref on, sizeof(int));
        };
        win.Closing += OnClosing;
        timer.Tick += delegate { Tick(); };
        saveTimer.Tick += delegate { Save(); };
        win.Loaded += delegate {
            ReleaseReferences(false);
            EnsureDirectorLoaded();
            Boot();
            timer.Start();
        };
    }

    void OnClosing(object sender, CancelEventArgs e)
    {
        if (closing) return;
        if (backend.Running && (job != null || sending || queue > 0))
        {
            if (MessageBox.Show(win, "后台还有生成任务。退出会中断未完成的任务，确定退出吗？",
                "千问画室", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        else if (!ConfirmCloseWithDirector())
        {
            e.Cancel = true;
            return;
        }
        closing = true;
        timer.Stop();
        CloseDirectorForExit();
        Save();
    }

    public void Dispose()
    {
        closing = true;
        timer.Stop();
        saveTimer.Stop();
        DisposeDirector();
        if (live != null) live.Dispose();
        backend.Dispose();
        ReleaseReferences(true);
        http.Dispose();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr h, int key, ref int val, int n);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

    internal static void ActivateExisting()
    {
        var me = Process.GetCurrentProcess();
        foreach (var other in Process.GetProcessesByName(me.ProcessName))
        {
            if (other.Id == me.Id || other.SessionId != me.SessionId || other.MainWindowHandle == IntPtr.Zero) continue;
            if (!String.Equals(other.MainModule.FileName, me.MainModule.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9);
            SetForegroundWindow(other.MainWindowHandle);
            return;
        }
    }

    public bool ConfigureAgain { get; private set; }
    public bool Run()
    {
        Init();
        win.ShowDialog();
        return ConfigureAgain;
    }
}
