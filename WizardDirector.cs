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
    static string sessionEndpoint,sessionHome,sessionKey;
    internal static void TransferKey(string home, string endpoint, SecretStore keys)
    {
        if (sessionKey!=null && sessionEndpoint==endpoint && String.Equals(sessionHome,home,StringComparison.OrdinalIgnoreCase))
            keys.SetSessionKey(sessionKey);
        sessionKey=sessionHome=sessionEndpoint=null;
    }

    sealed partial class Guide
    {
        CancellationTokenSource directorScanCts;
        TextEnvironmentScan directorScan;


        bool directorScanning;
        int directorScanAttempt;

        int directorChoice;
        string directorHome;
        bool editingPage, verifiedScan, onlineTouched;
        readonly System.Windows.Threading.DispatcherTimer directorWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        FileSystemWatcher[] watchers = new FileSystemWatcher[0];
        volatile bool refreshFiles;
        CancellationTokenSource testCts;

        void SetupDirectorStep()
        {
            B("chooseLocal").Click += delegate { SelectSetup(0); };
            B("chooseOnline").Click += delegate { SelectSetup(1); };
            B("chooseLater").Click += delegate { SelectSetup(2); };
            B("browseDirectorFolder").Click += delegate { ChooseDirectorFolder("directorFolder"); };
            B("browseRuntimeFolder").Click += delegate { ChooseDirectorFolder("runtimeFolder"); };
            B("scanDirectorAssets").Click += delegate {
                if (directorScanning) { CancelProbe();
                    if(directorScan!=null){
                        editingPage=true;
                        if(directorScan.WeightsReady)Box("directorFolder").Text=directorScan.ModelsRoot;
                        if(directorScan.AnyRuntimeReady)Box("runtimeFolder").Text=directorScan.RuntimeRoot;
                        editingPage=false;
                        WatchDownloads();
                    }
                    L("directorQuickBadge").Text = "已停止检测"; L("directorEstimate").Text="保留已找到的文件，可重新检测。"; }
                else RunDirectorScan(false);
            };
            B("verifyDirector").Click += delegate { RunDirectorScan(true); };
            B("deepDirector").Click += delegate { RunDirectorScan(false,true); };
            B("copyAllDirectorLinks").Click += delegate { CopyAllDirectorLinks(); };
            UI<CheckBox>("otherBackends").Click += delegate { if (directorScan != null) RenderDirectorScan(directorScan,verifiedScan); };
            foreach (var name in new[]{"directorFolder","runtimeFolder"})
            {
                Box(name).TextChanged += delegate {
                    if (editingPage) return;
                    CancelProbe(); directorScan=null;
                    UI<StackPanel>("directorAssetList").Children.Clear();
                    L("directorQuickBadge").Text="目录已更改";
                    L("directorEstimate").Text="按 Enter 或点击重新检测。";
                };
                Box(name).KeyDown += (s,e) => {
                    if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;RunDirectorScan(false);}
                };
            }
            directorWatch.Tick += delegate {
                if (step==2 && directorChoice==0 && !directorScanning && refreshFiles)
                { refreshFiles=false; RunDirectorScan(verifiedScan); }
            };
            Box("wizardUrl").TextChanged += delegate {
                if(editingPage)return;
                onlineTouched=true;
                UI<CheckBox>("wizardConsent").IsChecked=false;
                UI<CheckBox>("wizardRemember").IsChecked=false;
                UI<PasswordBox>("wizardKey").Clear();
                UpdateConsent();
            };
            Box("wizardModel").TextChanged += delegate { if(!editingPage)UpdateConsent(); };
            UI<CheckBox>("wizardConsent").Click += delegate { onlineTouched=true; UpdateConsent(); };
            UI<CheckBox>("wizardRemember").Click += delegate { onlineTouched=true; };
            UI<PasswordBox>("wizardKey").PasswordChanged += delegate { if(!editingPage){onlineTouched=true;UpdateConsent();} };
            B("wizardTest").Click += delegate { TestOnline(); };
        }

        void OnEnterDirectorStep()
        {
            if(!String.Equals(directorHome,plan.Home,StringComparison.OrdinalIgnoreCase))
            {
                editingPage=true;
                try {
                    directorHome=plan.Home;
                    string dir=Path.Combine(plan.Home,"Config");
                    var cfg=DirectorSettings.Load(dir);
                    directorScan=null; verifiedScan=false; onlineTouched=false;
                    directorChoice=File.Exists(DirectorSettings.FilePath(dir)) && !cfg.Enabled ? 2 : cfg.Provider=="remote" ? 1 : 0;
                    Box("directorFolder").Text=cfg.ModelsRoot;
                    Box("runtimeFolder").Text=cfg.RuntimeRoot;
                    Box("wizardUrl").Text=cfg.OnlineBaseUrl;
                    Box("wizardModel").Text=cfg.OnlineModel;
                    UI<PasswordBox>("wizardKey").Clear();
                    UI<CheckBox>("wizardConsent").IsChecked=cfg.OnlineDataScopeAccepted && cfg.ApprovedEndpoint==RemoteOpenAiClient.Endpoint(cfg.OnlineBaseUrl);
                    UI<CheckBox>("wizardRemember").IsChecked=cfg.OnlineRememberKey;
                    UI<StackPanel>("directorAssetList").Children.Clear();
                } finally { editingPage=false; }
            }
            SelectSetup(directorChoice);
        }

        void SelectSetup(int choice)
        {
            DisposeDirectorStep();
            directorChoice=choice;
            string[] names={"chooseLocal","chooseOnline","chooseLater"};
            for(int i=0;i<3;i++) {
                var button=B(names[i]);
                button.BorderBrush=Color(i==choice?"accent":"line");
                button.Foreground=i==choice ? Color("accent") : System.Windows.Media.Brushes.White;
                button.Background=i==choice ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(24,55,53)) : Color("surface");
                System.Windows.Automation.AutomationProperties.SetHelpText(button,i==choice?"当前选择":"");
            }
            Visible("directorSetupPanel",choice==0);
            Visible("onlineSetup",choice==1);
            Visible("laterSetup",choice==2);
            Footer(choice==0?"缺少文件也能继续，稍后可在画室补齐。":choice==1?"可先留空，进入画室后再设置。":"仅配置生图环境，不下载文字模型。");
            if(choice==0)RunDirectorScan(false);
            if(choice==1)UpdateConsent();
            Buttons();
        }

        void UpdateConsent()
        {
            if(testCts!=null){testCts.Cancel();testCts=null;}
            bool ok=UI<CheckBox>("wizardConsent").IsChecked==true && RemoteOpenAiClient.Endpoint(Box("wizardUrl").Text.Trim()).Length>0;
            UI<PasswordBox>("wizardKey").IsEnabled=UI<CheckBox>("wizardRemember").IsEnabled=ok;
            B("wizardTest").IsEnabled=ok && Box("wizardModel").Text.Trim().Length>0;
            L("wizardTestResult").Text=ok && UI<CheckBox>("wizardRemember").IsChecked==true?"已保存的同地址密钥无需重复输入。":"";
        }

        bool AcceptDirectorPage()
        {
            if(directorChoice!=1 || Box("wizardUrl").Text.Trim().Length==0)return true;
            string a,b;
            string error=RemoteOpenAiClient.NormalizeAndValidateEndpoint(Box("wizardUrl").Text.Trim(),out a,out b);
            if(error.Length==0)return true;
            L("wizardTestResult").Text=error+" 可清空地址，稍后配置。";
            return false;
        }

        DirectorSettings OnlineOptions(string dir)
        {
            var cfg=DirectorSettings.Load(dir);
            cfg.Enabled=cfg.OnboardingCompleted=true;
            cfg.Provider="remote";
            cfg.OnlineBaseUrl=Box("wizardUrl").Text.Trim();
            cfg.OnlineModel=Box("wizardModel").Text.Trim();
            string url=RemoteOpenAiClient.Endpoint(cfg.OnlineBaseUrl);
            cfg.OnlineDataScopeAccepted=url.Length>0 && UI<CheckBox>("wizardConsent").IsChecked==true;
            cfg.ApprovedEndpoint=cfg.OnlineDataScopeAccepted?url:"";
            cfg.OnlineRememberKey=cfg.OnlineDataScopeAccepted && UI<CheckBox>("wizardRemember").IsChecked==true;
            return cfg;
        }

        async void TestOnline()
        {
            if(!AcceptDirectorPage())return;
            string dir=Path.Combine(plan.Home,"Config");
            var cfg=OnlineOptions(dir);
            if(!cfg.OnlineDataScopeAccepted)return;
            var keys=new SecretStore(dir);
            keys.Bind(cfg.ApprovedEndpoint);
            string key=UI<PasswordBox>("wizardKey").Password.Trim();
            if(key.Length>0)keys.SetSessionKey(key);
            var cts=testCts=new CancellationTokenSource();
            B("wizardTest").IsEnabled=false;
            L("wizardTestResult").Text="正在测试服务…";
            try {
                using(var client=new RemoteOpenAiClient(()=>cfg,keys)){
                    var result=await client.TestConnectionAsync(cts.Token);
                    if(testCts==cts)L("wizardTestResult").Text=result.Summary+"  "+result.LatencyMs+" ms";
                }
            } catch(OperationCanceledException) {}
            catch(Exception) { if(testCts==cts)L("wizardTestResult").Text="连接失败，请检查地址、网络与密钥。"; }
            finally { if(testCts==cts){testCts=null; B("wizardTest").IsEnabled=true;} cts.Dispose(); }
        }

        void WatchDownloads()
        {
            foreach(var watcher in watchers)watcher.Dispose();
            var active=new List<FileSystemWatcher>();
            foreach(string path in new[]{Box("downloads").Text,Box("directorFolder").Text,Box("runtimeFolder").Text}.Distinct(StringComparer.OrdinalIgnoreCase)){
                try {
                    if(String.IsNullOrWhiteSpace(path) || !LocalDisks.Ordinary(path))continue;
                    var watch=new FileSystemWatcher(path);
                    FileSystemEventHandler changed=(s,e)=>{
                        string ext=Path.GetExtension(e.Name);
                        if(String.Equals(ext,".gguf",StringComparison.OrdinalIgnoreCase)||String.Equals(ext,".zip",StringComparison.OrdinalIgnoreCase))refreshFiles=true;
                    };
                    watch.Changed+=changed; watch.Created+=changed; watch.Deleted+=changed; watch.Renamed+=(s,e)=>changed(s,e);
                    watch.EnableRaisingEvents=true;
                    active.Add(watch);
                } catch(Exception) { /* Manual rescan remains available. */ }
            }
            watchers=active.ToArray();
            directorWatch.Start();
        }

        void DisposeDirectorStep()
        {
            directorWatch.Stop();
            foreach(var watcher in watchers)watcher.Dispose();
            watchers=new FileSystemWatcher[0];
            if(testCts!=null){testCts.Cancel();testCts=null;}
            CancelProbe();
        }

        void CancelProbe()
        {
            directorScanAttempt++;
            directorScanning=false;
            if(directorScanCts!=null){directorScanCts.Cancel();directorScanCts=null;}
            B("scanDirectorAssets").Content="重新检测";
            B("deepDirector").IsEnabled=B("verifyDirector").IsEnabled=B("browseDirectorFolder").IsEnabled=true;
        }

        void ChooseDirectorFolder(string field)
        {
            try
            {
                string current = (Box(field).Text ?? "").Trim();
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
                    Box(field).Text = picker.SelectedPath;
                }
                RunDirectorScan(false);
            }
            catch (Exception ex)
            {
                L("directorWarning").Text = "目录选择失败：" + ex.Message;
                Visible("directorWarning", true);
            }
        }

        // Published byte counts for the hash-pinned b13810 Windows files.
        static long DownloadSize(TextAssetCheckItem item)
        {
            switch(item.FileName){
                case "cudart-llama-bin-win-cuda-12.4-x64.zip":return 391443627;
                case "llama-b13810-bin-win-cpu-x64.zip":return 27823194;
                case "llama-b13810-bin-win-cuda-12.4-x64.zip":return 393076277;
                case "llama-b13810-bin-win-vulkan-x64.zip":return 31227762;
                default:return item.ExpectedBytes;
            }
        }

        static bool Present(TextAssetCheckItem i)
        {
            return new[]{"local","installed","reusable","verified","found","ready"}.Contains(i.Status);
        }

        IEnumerable<TextAssetCheckItem> Recommended(TextEnvironmentScan scan)
        {
            var cfg=DirectorSettings.Load(Path.Combine(plan.Home,"Config"));
            string backend=cfg.Backend;
            if(backend=="auto"){
                string[] priority=plan.Hardware.CudaVersion>=12040 ? new[]{"cuda","vulkan","cpu"}:new[]{"vulkan","cpu","cuda"};
                backend=priority.FirstOrDefault(k=>scan.BackendExePaths.ContainsKey(k)) ??
                    priority.FirstOrDefault(k=>scan.Items.Any(i=>i.Id=="rt-"+k && i.Status=="local") &&
                        (k!="cuda" || scan.Items.Any(i=>i.Id=="rt-cudart" && i.Status=="local"))) ?? priority[0];
            }
            return scan.Items.Where(i=>i.Required || (i.Id=="repair" && cfg.RepairLora) || i.Id=="rt-"+backend || (backend=="cuda" && i.Id=="rt-cudart"));
        }

        void CopyAllDirectorLinks()
        {
            if(directorScan==null)return;
            var links=Recommended(directorScan).Where(i=>!Present(i)).Select(i=>i.Url).Where(u=>!String.IsNullOrWhiteSpace(u)).ToArray();
            if(links.Length==0){Footer("当前方案无需补充下载。");return;}
            Copy(String.Join(Environment.NewLine,links));
        }

        static TextEnvironmentScan FindOnDrives(string home,string downloads,string models,string runtime,CancellationToken token,Action<TextEnvironmentScan> found)
        {
            var scan=TextAssets.ProbeQuick(home,downloads,models,runtime);
            var weights=TextAssets.LoadManifest().Weights;
            foreach(string drive in LocalDisks.FixedRoots(home)){
                if(scan.WeightsReady && scan.AnyRuntimeReady && scan.RepairReady)break;
                LocalDisks.Walk(drive,true,(dir,name,length)=>{
                    if(length<=0)return false;
                    bool model=(!scan.WeightsReady || !scan.RepairReady) && weights.Any(w=>w.Bytes==length && String.Equals(w.Name,name,StringComparison.OrdinalIgnoreCase));
                    bool engine=!scan.AnyRuntimeReady && String.Equals(name,"llama-server.exe",StringComparison.OrdinalIgnoreCase);
                    if(model || engine){
                        var next=TextAssets.ProbeQuick(home,downloads,model?dir:models,engine?dir:runtime);
                        if(model && next.WeightsReady && (!scan.WeightsReady || next.RepairReady))models=next.ModelsRoot;
                        if(engine && next.AnyRuntimeReady)runtime=next.RuntimeRoot;
                        scan=TextAssets.ProbeQuick(home,downloads,models,runtime);
                        found(scan);
                    }
                    return scan.WeightsReady && scan.AnyRuntimeReady && scan.RepairReady;
                },null,null,token);
            }
            return scan;
        }

        async void RunDirectorScan(bool fullVerify,bool deep=false)
        {
            if(closed || step!=2 || directorChoice!=0)return;
            CancelProbe();
            var cts=directorScanCts=new CancellationTokenSource();
            int myAttempt=++directorScanAttempt;
            directorScanning=true;
            string homePath=plan.Home, downloadsPath=Box("downloads").Text.Trim();
            string modelsHint=Box("directorFolder").Text.Trim(),runtimeHint=Box("runtimeFolder").Text.Trim();
            L("directorQuickBadge").Text=fullVerify?"正在校验…":deep?"正在查找…":"正在检测…";
            L("directorEstimate").Text=deep?"扫描本机固定盘，跳过网络盘和目录链接。":"优先复用本机资源，不复制模型。";
            B("scanDirectorAssets").Content="停止检测";
            B("verifyDirector").IsEnabled=B("deepDirector").IsEnabled=false;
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

                Action<TextEnvironmentScan> found=partial=>{
                    if(win.Dispatcher.HasShutdownStarted)return;
                    win.Dispatcher.BeginInvoke(new Action(()=>{
                        if(closed || myAttempt!=directorScanAttempt || token.IsCancellationRequested)return;
                        directorScan=partial; verifiedScan=false;
                        RenderDirectorScan(partial,false);
                        L("directorEstimate").Text="正在查找本机资源，可停止并保留已找到的文件。";
                    }));
                };
                TextEnvironmentScan scan = await Task.Run(() =>
                    deep ? FindOnDrives(homePath,downloadsPath,modelsHint,runtimeHint,token,found) : fullVerify
                        ? TextAssets.VerifyFull(homePath, downloadsPath, modelsHint, runtimeHint, progress, token)
                        : TextAssets.ProbeQuick(homePath, downloadsPath, modelsHint, runtimeHint), token);

                if (closed || myAttempt != directorScanAttempt || token.IsCancellationRequested) return;
                directorScan = scan;
                verifiedScan=fullVerify;
                editingPage=true;
                if(scan.WeightsReady)Box("directorFolder").Text=scan.ModelsRoot;
                if(scan.AnyRuntimeReady)Box("runtimeFolder").Text=scan.RuntimeRoot;
                B("copyAllDirectorLinks").ToolTip="复制当前推荐方案缺失的下载链接。保存到 "+downloadsPath;
                editingPage=false;
                WatchDownloads();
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
                    directorScanCts=null;
                    B("scanDirectorAssets").Content="重新检测";
                    B("verifyDirector").IsEnabled=B("deepDirector").IsEnabled=true;
                    B("scanDirectorAssets").IsEnabled = true;
                    B("browseDirectorFolder").IsEnabled = true;
                }
                cts.Dispose();
            }
        }

        void RenderDirectorScan(TextEnvironmentScan scan, bool fullVerify)
        {
            if (scan == null) return;

            var wanted=Recommended(scan).ToArray();
            var missing=wanted.Where(i=>!Present(i)).ToArray();
            long bytes=missing.Sum(i=>DownloadSize(i));
            string need=bytes==0?"":Size(bytes);
            if(missing.Any(i=>DownloadSize(i)==0))need+=(need==""?"":" + ")+"运行包（大小见下载页）";
            L("directorQuickBadge").Text=(wanted.Length-missing.Length)+" / "+wanted.Length+(fullVerify?" 已验证":" 已找到");
            L("directorEstimate").Text="需下载 "+(need==""?"0 B":need)+"    ·    "+(wanted.Any(i=>i.Status=="local")?"运行包解压需预留 4 GB":"模型原位复用，无需复制")+"    ·    "+(fullVerify?"已完成校验":"启用前核对 SHA-256");
            L("directorEstimate").ToolTip=L("directorEstimate").Text;
            string warning=(scan.PairingWarning??"").Replace("shard1 与 shard2","分片 1 与分片 2");
            if(missing.Any(i=>i.Id=="repair"))warning+="  Repair LoRA 已启用，请补齐文件。";
            if(wanted.Any(i=>i.Status=="invalid"))warning+="  校验失败，请重新下载对应文件。";
            Visible("directorWarning",!String.IsNullOrWhiteSpace(warning));
            L("directorWarning").Text=warning;
            B("copyAllDirectorLinks").IsEnabled=missing.Length>0;
            var list = UI<StackPanel>("directorAssetList");
            list.Children.Clear();
            if (scan.Items == null) return;

            for (int i = 0; i < scan.Items.Length; i++)
            {
                var item = scan.Items[i];
                if(!wanted.Contains(item) && UI<CheckBox>("otherBackends").IsChecked!=true)continue;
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
                bool ok = Present(item);
                if (ok)
                {
                    string originTag = isLocalZip ? (fullVerify?"已验证 · 待部署":"已找到压缩包") : fullVerify?"校验通过":"可复用";
                    string path=item.FoundPath;
                    if(!String.IsNullOrWhiteSpace(path)){
                        var folder=new Button { Content="目录 ↗",Style=(Style)win.FindResource("link"), ToolTip=path };
                        folder.Click+=delegate {
                            try{string parent=Path.GetDirectoryName(path); if(LocalDisks.Ordinary(parent))System.Diagnostics.Process.Start("explorer.exe","\""+parent+"\"");}
                            catch(Exception){Footer("无法打开所在目录。");}
                        };
                        right.Children.Add(folder);
                    }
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
                string sizePart = DownloadSize(item)>0 ? "   ·   " + Size(DownloadSize(item)) : "";
                string reqPart = wanted.Contains(item) ? "" : "（可选）";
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
                    Text = subText, ToolTip=subText,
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
                int choice=directorChoice;
                string homePath=plan.Home;
                string dir=Path.Combine(homePath,"Config");
                if(choice!=0){
                    var options=choice==1?OnlineOptions(dir):DirectorSettings.Load(dir);
                    options.Enabled=choice==1;
                    options.OnboardingCompleted=true;
                    if(choice==1 && options.OnlineDataScopeAccepted){
                        var keys=new SecretStore(dir);
                        keys.Bind(options.ApprovedEndpoint);
                        string key=UI<PasswordBox>("wizardKey").Password.Trim();
                        if(key.Length>0){
                            if(options.OnlineRememberKey)keys.SavePersistedKey(key);
                            else { sessionEndpoint=options.ApprovedEndpoint; sessionHome=homePath; sessionKey=key; }
                        }
                        if(onlineTouched && !options.OnlineRememberKey && keys.HasPersistedKey)keys.DeletePersistedKeyOnly();
                    }
                    DirectorSettings.Save(dir,options);
                    return choice==2?"\nAI 视觉导演已跳过，随时点击「视觉导演」即可启用。":
                        "\nAI 视觉导演 · 在线 API"+(options.OnlineDataScopeAccepted && options.OnlineModel.Length>0?"（已保存设置）":"（进入画室后继续配置）");
                }
                string downloadsPath=plan.Downloads ?? "";
                string customFolder=Box("directorFolder").Text.Trim();
                string runtimeFolder=Box("runtimeFolder").Text.Trim();
                TextEnvironmentScan snapshot=directorScan;
                return await Task.Run(() => {
                    try
                    {
                        string configDir = Path.Combine(homePath, "Config");
                        Directory.CreateDirectory(configDir);
                        DirectorSettings cfg = DirectorSettings.Load(configDir);
                        cfg.Enabled = true;
                        cfg.Provider = "local";
                        if(customFolder.Length>0) cfg.ModelsRoot=customFolder;
                        if(runtimeFolder.Length>0) cfg.RuntimeRoot=runtimeFolder;
                        cfg.OnboardingCompleted = true;

                        TextEnvironmentScan scan = snapshot ?? TextAssets.ProbeQuick(homePath, downloadsPath, customFolder, runtimeFolder);
                        string appTextEngine = Path.Combine(homePath, "TextEngine");

                        // NEVER copy 24 GB GGUF weights; always reference in place as External or AppOwned.
                        if (!string.IsNullOrWhiteSpace(scan.ModelsRoot))
                        {
                            cfg.ModelsRoot = scan.ModelsRoot;
                            cfg.ModelsOrigin = IsPathInside(scan.ModelsRoot, appTextEngine) ? "app_owned" : "external";
                        }

                        if (scan.AnyRuntimeReady && (cfg.Backend=="auto" || scan.BackendExePaths.ContainsKey(cfg.Backend)) && !string.IsNullOrWhiteSpace(scan.RuntimeRoot))
                        {
                            cfg.RuntimeRoot = scan.RuntimeRoot;
                            cfg.RuntimeOrigin = IsPathInside(scan.RuntimeRoot, appTextEngine) ? "app_owned" : "external";
                        }
                        else
                        {
                            // Extract ONLY runtime ZIPs into <Home>\TextEngine\runtime when >= 4 GB free.
                            bool extractedAny = TryExtractFoundRuntimeZips(homePath,token,Recommended(scan).ToArray());
                            scan = TextAssets.ProbeQuick(homePath, downloadsPath, cfg.ModelsRoot, Path.Combine(appTextEngine,"runtime"));
                            if (extractedAny && scan.AnyRuntimeReady)
                            {
                                cfg.RuntimeRoot = Path.Combine(appTextEngine, "runtime");
                                cfg.RuntimeOrigin = "app_owned";
                            }
                        }

                        DirectorSettings.Save(configDir, cfg);

                        if (scan.WeightsReady && scan.AnyRuntimeReady && (cfg.Backend=="auto" || scan.BackendExePaths.ContainsKey(cfg.Backend)) && (!cfg.RepairLora || scan.RepairReady))
                        {
                            string originNote = cfg.ModelsOrigin == "external" ? "原位复用，无需复制" : "画室自管目录";
                            return "\nAI 视觉导演：本地资源已找到，使用前校验（" + originNote + "）。";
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

        static bool TryExtractFoundRuntimeZips(string homePath,CancellationToken token,TextAssetCheckItem[] items)
        {
            try
            {
                string drive = Path.GetPathRoot(Path.GetFullPath(homePath));
                var volume = new DriveInfo(drive);
                if (volume.AvailableFreeSpace < 4L * 1024L * 1024L * 1024L)
                    return false;

                TextAssetManifest manifest = TextAssets.LoadManifest();
                string textEngineRoot = Path.Combine(homePath, "TextEngine");
                string runtimeDir = Path.Combine(textEngineRoot, "runtime");
                bool extractedAny = false;

                for (int i = 0; i < manifest.RuntimePacks.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var spec = manifest.RuntimePacks[i];
                    var match=items.FirstOrDefault(x=>x.FileName==spec.Name && x.Status=="local");
                    if(match==null)continue;
                    string zipPath=match.FoundPath;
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
