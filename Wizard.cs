using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

internal static partial class Wizard
{
    public static bool Run(Plan initial)
    {
        return new Guide(initial).Show();
    }

    sealed partial class Guide
    {
        readonly Plan plan;
        readonly Window win;
        readonly DispatcherTimer folderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        readonly DispatcherTimer diskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        readonly int[] sizes = { 512, 768, 1024, 1536, 2048 };
        readonly string[] stages = { "硬件与配置", "生图模型", "视觉导演 · 可选", "部署与自检", "准备就绪" };

        Item[] items;
        Rig[] cards;
        Asset[] models, encoders;
        CancellationTokenSource operation;
        int step, attempt;
        bool reading, detecting, installing, requestedClose, closed, checkingFolder;
        bool canContinue, installFailed;
        string lastSnapshot, errorDetails;
        double percent;
        string lastDiskRoot="", lastDiskKind="";
        int diskRequest;
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int data,int length);

        T UI<T>(string name) where T:class { return (T)win.FindName(name); }
        Button B(string name) { return UI<Button>(name); }
        TextBlock L(string name) { return UI<TextBlock>(name); }
        TextBox Box(string name) { return UI<TextBox>(name); }
        ComboBox C(string name) { return UI<ComboBox>(name); }
        Brush Color(string name) { return (Brush)win.FindResource(name); }
        void Visible(string name, bool on) { UI<UIElement>(name).Visibility=on ? Visibility.Visible : Visibility.Collapsed; }
        bool Running { get { return operation!=null; } }
        bool Ready { get { return items!=null && items.Length!=0 && items.All(i=>i.Ready); } }
        static string Size(long bytes)
        {
            if (bytes == 0) return "0 B";
        if (bytes >= 1000000000L) return (bytes/1e9).ToString("0.00")+" GB";
            if (bytes >= 1000000L) return (bytes/1e6).ToString("0.0")+" MB";
            return Math.Ceiling(bytes/1000.0).ToString("0")+" KB";
        }

        public Guide(Plan initial)
        {
            plan=initial;
            using(var file=Assembly.GetExecutingAssembly().GetManifestResourceStream("Wizard.xaml"))
                win=(Window)XamlReader.Load(file);
            win.Width=Math.Min(SystemParameters.WorkArea.Width,win.Width);
            win.Height=Math.Min(SystemParameters.WorkArea.Height,win.Height);
            win.MinWidth=Math.Min(win.MinWidth,win.Width);
            win.MinHeight=Math.Min(win.MinHeight,win.Height);
            win.SourceInitialized+=delegate {
                int dark=1;
                try { DwmSetWindowAttribute(new WindowInteropHelper(win).Handle,20,ref dark,sizeof(int)); } catch (EntryPointNotFoundException) {}
            };
            try
            {
                string bg=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"Scenes\snow.png");
                if(File.Exists(bg))
                {
                    var image=new BitmapImage();
                    image.BeginInit(); image.UriSource=new Uri(bg); image.DecodePixelHeight=650;
                    image.CacheOption=BitmapCacheOption.OnLoad; image.EndInit(); image.Freeze();
                    UI<Image>("wallpaper").Source=image;
                }
            }
            catch(Exception e) { Debug.WriteLine(e.Message); }

            Box("home").Text=plan.Home;
            Box("downloads").Text=plan.Downloads;
            UI<CheckBox>("shortcut").IsChecked=plan.Shortcut;
            if(StudioSetup.Installed){
                Box("home").IsReadOnly=true;
                Visible("browseHome",false);
                Visible("shortcut",false);
                L("homeTip").Text="由安装程序管理此目录。优先复用已有环境，下一步也可选择独立部署。";
            }
            UI<CheckBox>("calibrate").IsChecked=plan.Calibrate;
            cards=new[]{plan.Hardware};
            ShowCards(plan.Hardware);
            C("resolution").ItemsSource=sizes.Select(x=>x+" × "+x).ToArray();
            LoadChoices();
            SetStep(0);
            win.Loaded+=delegate {RefreshSpace();};

            B("rescanGpu").Click+=delegate { Detect(true); };
            B("drivers").Click+=delegate {OpenLink("https://www.nvidia.cn/drivers/");};
            C("gpu").SelectionChanged+=delegate {
                if(reading || C("gpu").SelectedIndex<0)return;
                plan.Hardware=cards[C("gpu").SelectedIndex];
                UseDefaults();
            };
            B("defaults").Click+=delegate {UseDefaults();};
            C("runtimeChoice").SelectionChanged+=delegate {
                if(reading||C("runtimeChoice").SelectedIndex<0)return;
                int selected=C("runtimeChoice").SelectedIndex;
                plan.AutoEngine=selected==0;
                plan.EngineId=plan.AutoEngine?Catalog.Recommend(plan.Hardware).EngineId:selected==1?"cu130":"cu126";
                UpdateProfile();
            };
            foreach (var key in new[]{"model","encoder","resolution"})
                C(key).SelectionChanged+=delegate {UpdateProfile();};
            B("browseHome").Click+=delegate {ChooseDirectory("home","选择画室专用安装目录");};
            B("browseDownloads").Click+=delegate {ChooseDirectory("downloads","选择存放下载文件的目录");};
            B("pickImport").Click+=delegate {ChooseDirectory("import","选择已有 ComfyUI 便携版的根目录，内含 ComfyUI 和 python_embeded");};
            B("removeImport").Click+=delegate {plan.ImportFrom=""; SetPortable(false); SourceChanged(); Scan(false);};
            C("usePortable").SelectionChanged+=PortableChanged;
            
            B("license").Click+=delegate {OpenLink(Catalog.ModelRepo+"#credits--license");};
            B("rescan").Click+=delegate {Scan(false,(System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift)!=0);};
            Box("home").TextChanged+=delegate {
                diskTimer.Stop(); diskTimer.Start();
                L("capacity").Text=""; UpdateProfile();
            };
            Box("downloads").TextChanged+=delegate { if(!Running)SourceChanged(); };
            Box("downloads").KeyDown+=(sender,e)=>{
                if(e.Key==System.Windows.Input.Key.Enter && !Running){e.Handled=true;Scan(false);}
            };
            UI<CheckBox>("calibrate").Click+=delegate {UpdateProfile();};
            B("openFolder").Click+=delegate {
                try { Process.Start(new ProcessStartInfo(plan.Home){UseShellExecute=true}); }
                catch(Exception ex){ShowError("未能打开目录",ex);}
            };
            B("copyError").Click+=delegate {Copy(errorDetails);};
            B("next").Click+=delegate {Next();};
            B("back").Click+=delegate {Back();};
            SetupDirectorStep();
            B("quickHelp").Click+=delegate{
                bool show=L("quickGuide").Visibility!=Visibility.Visible;
                Visible("quickGuide",show);
                B("quickHelp").Content=show?"收起指南":"查看功能指南";
            };
            UI<Border>("track").SizeChanged+=delegate {Progress(percent);};
            folderTimer.Tick+=delegate {WatchFolder();};
            diskTimer.Tick+=delegate {diskTimer.Stop();RefreshSpace();};
            win.Closing+=Closing;
            win.Closed+=delegate {closed=true;CancelWarmup();DisposeDirectorStep();folderTimer.Stop();diskTimer.Stop();};
            win.ContentRendered+=delegate { Detect(false); };
        }

        public bool Show() { return win.ShowDialog()==true; }

        void ShowCards(Rig selected)
        {
            reading=true;
            C("gpu").ItemsSource=cards.Select(g=>String.IsNullOrWhiteSpace(g.Gpu) ?
                "未检测到可用的 NVIDIA 独显" : g.Gpu+(cards.Length>1?"   ·   GPU "+g.GpuIndex:"")).ToArray();
            C("gpu").SelectedIndex=Array.IndexOf(cards,selected);
            reading=false;
        }

        async void Detect(bool refresh)
        {
            if(detecting || Running || step!=0 || closed)return;
            detecting=true; Buttons();
            try
            {
                var list=await Task.Run(()=>Catalog.Devices());
                if(closed || step!=0 || list.Length==0)return;
                var current=plan.Hardware;
                var found=list.FirstOrDefault(c=>c.Fingerprint==current.Fingerprint && c.GpuIndex==current.GpuIndex);
                cards=list;plan.Hardware=found??list[0];
                ShowCards(plan.Hardware);
                if(found==null)UseDefaults();
                else {
                    if(current.CudaVersion!=found.CudaVersion || !Catalog.Compatible(found,plan.EngineId)){
                        plan.AutoEngine=true;plan.EngineId=Catalog.Recommend(found).EngineId;
                    }
                    LoadChoices();
                }
                if(refresh)ClearError();
            if(plan.Hardware.Supported)Warmup();
            }
            catch(Exception ex){if(!closed)ShowError("硬件检测失败",ex);}
            finally {detecting=false;if(!closed)Buttons();}
        }

        static int Compute(Rig hw)
        {
            int cap=0;
            string prefix=(hw.Fingerprint??"").Split('-')[0];
            if(prefix.StartsWith("sm",StringComparison.Ordinal))int.TryParse(prefix.Substring(2),out cap);
            return cap;
        }

        void LoadChoices()
        {
            reading=true;
            var hw=plan.Hardware;
            var rec=Catalog.Recommend(hw);
            bool dual=Catalog.Compatible(hw,"cu126")&&Catalog.Compatible(hw,"cu130");
            if(!Catalog.Compatible(hw,plan.EngineId)){plan.EngineId=rec.EngineId;plan.AutoEngine=true;}
            if(!dual)plan.AutoEngine=true;
            C("runtimeChoice").ItemsSource=new[]{"自动选择","指定 CUDA 13.0","指定 CUDA 12.6"};
            C("runtimeChoice").SelectedIndex=plan.AutoEngine?0:plan.EngineId=="cu130"?1:2;
            Visible("runtimeChoice",dual);
            int cap=Compute(hw);
            models=Catalog.All.Where(a=>a.Kind=="model" && (a.Id!="nvfp4" || cap>=100)).ToArray();
            encoders=Catalog.All.Where(a=>a.Kind=="encoder").ToArray();
            C("model").ItemsSource=models.Select(m=>m.Label+(m.Id==rec.ModelId?"  ·  推荐":"")).ToArray();
            C("encoder").ItemsSource=encoders.Select(m=>m.Label+(m.Id==rec.EncoderId?"  ·  推荐":"")).ToArray();
            Choose("model",Array.FindIndex(models,a=>a.Id==plan.ModelId),Array.FindIndex(models,a=>a.Id==rec.ModelId));
            Choose("encoder",Array.FindIndex(encoders,a=>a.Id==plan.EncoderId),Array.FindIndex(encoders,a=>a.Id==rec.EncoderId));
            Choose("resolution",Array.IndexOf(sizes,plan.Size),Array.IndexOf(sizes,rec.Size));
            reading=false;
            UpdateProfile();
        }

        void Choose(string id,int wanted,int fallback)
        {
            C(id).SelectedIndex=wanted<0?Math.Max(0,fallback):wanted;
        }

        void UseDefaults()
        {
            var rec=Catalog.Recommend(plan.Hardware);
            plan.AutoEngine=true;plan.EngineId=rec.EngineId;
            plan.ModelId=rec.ModelId; plan.EncoderId=rec.EncoderId; plan.Size=rec.Size;
            LoadChoices();
        }

        void UpdateProfile()
        {
            if(reading||C("model").SelectedIndex<0||C("encoder").SelectedIndex<0||C("resolution").SelectedIndex<0)return;
            plan.ModelId=models[C("model").SelectedIndex].Id;
            plan.EncoderId=encoders[C("encoder").SelectedIndex].Id;
            plan.Size=sizes[C("resolution").SelectedIndex];
            var rig=plan.Hardware;
            string vram=rig.VramMB>0 ? (rig.VramMB/1024d).ToString("0.#")+" GB" : "未知";
            string ram=rig.RamMB>0 ? (rig.RamMB/1024d).ToString("0.#")+" GB" : "未知";
            L("machine").Text="独显显存 "+vram+"     ·     系统内存 "+ram+(String.IsNullOrEmpty(rig.Driver)?"":"     ·     驱动 "+rig.Driver.Replace(" · CUDA ","  /  最高支持 CUDA "));
            L("machine").ToolTip="当前可用独显显存 "+(rig.FreeVramMB>0?(rig.FreeVramMB/1024d).ToString("0.0")+" GB":"未知")+"   ·   可用系统内存 "+(rig.FreeRamMB>0?(rig.FreeRamMB/1024d).ToString("0.0")+" GB":"未知");
            L("platform").Text=String.Join("  ·  ",new[]{rig.SystemName,rig.Cpu}.Where(x=>!String.IsNullOrWhiteSpace(x)));
            L("platform").ToolTip=L("platform").Text;
            Visible("platform",L("platform").Text.Length>0);
            L("deviceWarning").Text=rig.Warning;
            Visible("drivers",!rig.Supported && (Compute(rig)==0 || Compute(rig)>=60));
            Visible("deviceWarning",!String.IsNullOrWhiteSpace(rig.Warning));
            var assets=Catalog.Required(plan);
            L("engine").Text=Catalog.PythonLabel(plan.EngineId)+"    ·    "+(assets.Any(a=>a.Kind=="plugin")?"含 GGUF 节点":"原生模型加载器");
            string note="";
            if(plan.ModelId=="fp8" && Compute(rig)<89)note="这张显卡可能无法加速 FP8，建议使用推荐模型。";
            else if(plan.Size>1024 && rig.VramMB<15000)note="大尺寸可能超出可用显存。建议开启试跑校准，或将尺寸降到 1024。";
            else if(plan.EncoderId=="te16" && rig.RamMB<40000)note="BF16 编码器约需 17.5 GB 磁盘空间，内存紧张时推荐 INT8。";
            else if(!Catalog.Get(plan.ModelId).FileName.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase) && rig.VramMB<9700)
                note="可用显存较少，建议优先使用 Q4_K_M。";
            L("modelWarning").Text=note;
            Visible("modelWarning",note.Length>0);
            L("calibrateTip").Text=UI<CheckBox>("calibrate").IsChecked==true ?
                (plan.Size==512?"以 512 × 512 试跑一张。":"从 512 逐步测试至 "+plan.Size+"，保存实测通过的尺寸。")+" 旧款显卡可能需要几分钟。":
                "仍会检查推理环境。跳过试跑时，目标尺寸的显存需求尚未验证。";
            canContinue=rig.Supported && Catalog.Compatible(rig,plan.EngineId) && !String.IsNullOrWhiteSpace(Box("home").Text);
            if(step==0)
            {
                if(warm!=null && !MatchesWarmup())CancelWarmup();
            Footer(rig.Supported?"先查常用位置。下一步若缺少文件，会自动扫描本机固定磁盘。":"请准备兼容的 NVIDIA 独显和驱动后重新检测。");
                Buttons();
            }
        }

        async void RefreshSpace()
        {
            int seq=++diskRequest;
            try
            {
                string path=Normalize(Box("home").Text);
                string drive=Path.GetPathRoot(path);
                string detail=await Task.Run(()=>{
                    var volume=new DriveInfo(drive);
                    var kind=lastDiskRoot==drive?lastDiskKind:Catalog.DiskType(path);
                    if(seq==diskRequest){lastDiskRoot=drive;lastDiskKind=kind;}
                    return drive+"   ·   "+kind+"   ·   可用 "+Size(volume.AvailableFreeSpace);
                });
                if(!closed && seq==diskRequest)L("capacity").Text=detail;
            }
            catch(Exception){ if(!closed && seq==diskRequest)L("capacity").Text="请选择本地磁盘"; }
        }

        static string Normalize(string value)
        {
            string input=(value??"").Trim().Trim('"').Trim();
            if(input.Length<3 || !Char.IsLetter(input[0]) || input[1]!=':' || (input[2]!='\\' && input[2]!='/'))
                throw new ArgumentException("请填写完整的本地目录路径，例如 D:\\QwenStudioData。");
            return Path.GetFullPath(input);
        }

        void ChooseDirectory(string field,string title)
        {
            if(Running)return;
            string value = field=="import" ? plan.ImportFrom:Box(field).Text;
            try
            {
                using(var picker=new Forms.FolderBrowserDialog {Description=title,ShowNewFolderButton=field!="import"})
                {
                    if(Directory.Exists(value))picker.SelectedPath=value;
                    if(picker.ShowDialog(new Owner(new WindowInteropHelper(win).Handle))!=Forms.DialogResult.OK)return;
                    string path=picker.SelectedPath;
                    if(field=="import"){plan.ImportFrom=path;SetPortable(true); SourceChanged();}
                    else Box(field).Text=path;
                }
                if(field!="home")Scan(false);
                else ClearError();
            }
            catch(Exception ex){ShowError("请选择可访问的本地目录",ex);}
        }
        sealed class Owner : Forms.IWin32Window
        {
            public Owner(IntPtr handle){Handle=handle;}
            public IntPtr Handle {get;private set;}
        }

        void OpenLink(string url)
        {
            try {
                var uri=new Uri(url);
                if(uri.Scheme!="https" || !(uri.Host=="huggingface.co" || uri.Host=="github.com" || url=="https://www.nvidia.cn/drivers/"))
                    throw new InvalidOperationException("地址不在发布清单中。");
                Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
                if(url=="https://www.nvidia.cn/drivers/")Footer("安装驱动后请重新检测显卡。");
                else if(url.Contains("#credits--license"))Footer("已打开模型发布页。");
                else Footer("请将文件保存到选定的下载文件夹。");
            }
            catch(Exception ex){ShowError("无法打开浏览器，请复制链接手动下载",ex);}
        }
        void Copy(string text)
        {
            try {Clipboard.SetText(text);Footer("已复制到剪贴板。");}
            catch(Exception){Footer("剪贴板被占用，请稍后重试。");}
        }
        void Footer(string message)
        {
            L("footer").Text=message;
            L("footer").ToolTip=message;
        }
        void ShowError(string title,Exception ex)
        {
            var messages=new List<string>();
            for(var cause=ex; cause!=null; cause=cause.InnerException)
                if(!String.IsNullOrWhiteSpace(cause.Message) && !messages.Contains(cause.Message))
                    messages.Add(cause.Message);
            errorDetails=String.Join(Environment.NewLine,messages);
            L("errorTitle").Text=title;
            L("errorMessage").Text=errorDetails;
            Visible("errorBox",true);
            UI<ScrollViewer>("body").ScrollToBottom();
            Footer(title);
        }
        void ClearError(){Visible("errorBox",false);}
        void Progress(double value)
        {
            percent=Math.Min(100,Math.Max(0,value));
            UI<Border>("progress").Width=UI<Border>("track").ActualWidth*percent/100;
        }
        void Buttons()
        {
            var next=B("next");var back=B("back");
            next.Content=step==0?"检查所需文件":step==1?"下一步":step==2?(directorChoice==2?"跳过并开始配置":"开始配置"):step==3?"重新检测":"进入画室";
            back.Content=Running ? (operation.IsCancellationRequested?"正在取消…":installing?"取消配置":"停止检测"):
                step==0?"退出":step<=2?"上一步":step==3?"修改方案":"暂不启动";
            next.IsEnabled=!Running && (step==0?canContinue&&!detecting:step==1?Ready:step!=3||installFailed);
            back.IsEnabled=!Running || !operation.IsCancellationRequested;
            UI<StackPanel>("config").IsEnabled=!Running && !detecting;
            foreach(string name in new[]{"downloads","browseDownloads","pickImport","removeImport","usePortable","rescan"})
                UI<Control>(name).IsEnabled=!Running;
            Visible("next",step!=3||installFailed);
        }
        void SetStep(int target)
        {
            step=target;
            if(step!=1)folderTimer.Stop();
            if(step!=2)DisposeDirectorStep();
            var pages=new[]{"config","prepare","directorPage","installing","ready"};
            var titles=new[]{"选择本机配置","检查生图资源","AI 视觉导演   ·   可选","配置本地环境","可以开始创作了"};
            var descriptions=new[]{
                "根据显卡和内存推荐模型。通过检查后，画室会记住这套配置。",
                "优先复用本机文件。缺项时自动扫描各固定盘，可随时停止并保留已找到的项目。",
                "把简单想法写成生图提示词。支持一键润色、创意提案、多轮精修和版本对比。",
                "保留原始下载文件，配置期间请不要移动安装目录。",
                "以后启动时直接使用已保存的本机方案。"};
            L("heading").Text=titles[step];
            L("byline").Text=descriptions[step];
            for(int i=0;i<pages.Length;i++)Visible(pages[i],i==step);
            var rail=UI<StackPanel>("stages");
            rail.Children.Clear();
            for(int i=0;i<pages.Length;i++)
            {
                var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,18)};
                var number=new Border { Width=27,Height=27,CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),
                    BorderBrush=i<=step?Color("accent"):new SolidColorBrush(System.Windows.Media.Color.FromRgb(90,113,125)),
                    Background=i==step?Color("accent"):Brushes.Transparent };
                number.Child=new TextBlock {Text=i<step?"✓":(i+1).ToString(), FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.SemiBold,
                    HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center,
                    Foreground=i==step?Color("surface"):i<step?Color("accent"):Color("quiet")};
                row.Children.Add(number);
                row.Children.Add(new TextBlock{Text=stages[i],Margin=new Thickness(11,0,0,0),FontSize=14,
                    VerticalAlignment=VerticalAlignment.Center,Foreground=i==step?Brushes.White:i<step?Color("accent"):Color("quiet"),
                    FontWeight=i==step?FontWeights.DemiBold:FontWeights.Normal});
                rail.Children.Add(row);
            }
            Progress(step==4?100:step==3?0:step==2?50:step==1?25:10);
            ClearError();
            UI<ScrollViewer>("body").ScrollToTop();
            if(step==0)UpdateProfile();
            Visible("body",step!=2);
            if(step==1)SourceChanged();
            if(step==2)OnEnterDirectorStep();
            if(step==4)Footer("已保存本机方案。");
            Buttons();
        }

        void Next()
        {
            if(Running||detecting)return;
            try
            {
                if(step==0)
                {
                    if(!plan.Hardware.Supported)throw new InvalidOperationException(plan.Hardware.Warning);
                    plan.Home=Normalize(Box("home").Text);
                    if(!StudioSetup.Installed&&File.Exists(Path.Combine(plan.Home,@"Studio\.setup-v31")))
                        throw new IOException("这个目录属于安装版。请从开始菜单打开画室，或为免安装版另选空目录。");
                    plan.Shortcut=UI<CheckBox>("shortcut").IsChecked==true;
                    plan.Calibrate=UI<CheckBox>("calibrate").IsChecked==true;
                    var error=Deploy.CheckHome(plan);
                    if(!String.IsNullOrWhiteSpace(error))throw new IOException(error);
                    SetStep(1); Scan(false);
                }
                else if(step==1 && Ready && ConfirmSource()) SetStep(2);
            else if(step==2 && Ready && AcceptDirectorPage()) Install();
                else if(step==3 && installFailed){SetStep(1); Scan(false);}
                else if(step==4) win.DialogResult=true;
            }
            catch(Exception ex){ShowError("请检查配置",ex);}
        }
        void Back()
        {
            if(Running){RequestStop(false);return;}
            if(step==2){SetStep(1); Scan(false);return;}
            if(step==0||step==4){win.DialogResult=false;return;}
            SetStep(0);
        }
        void RequestStop(bool close)
        {
            if(!Running)return;
            if(installing&&!operation.IsCancellationRequested && MessageBox.Show(win,
                "当前步骤会在安全节点停止，已下载的文件会保留。确定取消配置吗？",
                "千问画室",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            requestedClose|=close;
            operation.Cancel(); Buttons();
            Footer("正在停止当前操作…");
        }
        void Closing(object sender,CancelEventArgs args)
        {
            if(!Running)return;
            args.Cancel=true;
            RequestStop(true);
        }

        void SourceChanged()
        {
            items=null;lastSnapshot=null;ClearError();
            Visible("importLine",!String.IsNullOrEmpty(plan.ImportFrom));
            L("importPath").Text="已有环境    "+plan.ImportFrom;
            L("importPath").ToolTip=plan.ImportFrom;
            L("watch").Text="只读取候选文件，校验大小和 SHA-256。";
            L("need").Text="等待检测";
            Footer("选择下载目录后，画室将检测所需文件。");
            UI<StackPanel>("assets").Children.Clear();
            Buttons();
            if(step==1&&!Ready)folderTimer.Start();
        }

        void ShowItems(bool busy=false)
        {
            var list=UI<StackPanel>("assets"); list.Children.Clear();
            int done=0;
            foreach(var item in items)
            {
                var a=item.Asset;
                var card=new Border {Style=(Style)win.FindResource("box"),Padding=new Thickness(13,6,10,6),Margin=new Thickness(0,0,0,5),CornerRadius=new CornerRadius(9)};
                var layout=new DockPanel();
                var right=new StackPanel {Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center};
                if(item.Ready)
                {
                    done++;
                    string state=item.Status=="installed"?"已就绪":item.Indexed||item.Status=="reusable"?"可复用":"已校验";
                    right.Children.Add(new TextBlock{Text="✓  "+state,Foreground=Color("accent"),Margin=new Thickness(10,0,7,0),FontSize=13});
                }
                else if(busy){
                    right.Children.Add(new TextBlock{Text="查找中…",Foreground=Color("quiet"),FontSize=13,Margin=new Thickness(10,0,7,0)});
                }
                else
                {
                    if(item.Status=="invalid"||item.Status=="incompatible")right.Children.Add(new TextBlock { Text=item.Status=="invalid"?"校验失败":"版本不符",Foreground=Color("warn"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0),FontSize=12 });
                    var copy=new Button{Content="复制链接",Style=(Style)win.FindResource("link"),ToolTip=a.Url};
                    var open=new Button{Content="下载  ↗",Margin=new Thickness(6,0,0,0),Padding=new Thickness(12,6,12,6),ToolTip=a.Url};
                    copy.Click+=delegate {Copy(a.Url);};
                    open.Click+=delegate {OpenLink(a.Url);};
                    right.Children.Add(copy);right.Children.Add(open);
                }
                DockPanel.SetDock(right,Dock.Right);layout.Children.Add(right);
                var labels=new StackPanel {Margin=new Thickness(0,0,6,0)};
                labels.Children.Add(new TextBlock{Text=a.Label+"   ·   "+Size(a.Bytes),FontWeight=FontWeights.DemiBold,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis});
                labels.Children.Add(new TextBlock{Text=item.Ready?item.Path:a.FileName,Foreground=Color("quiet"),FontSize=12,
                    Margin=new Thickness(0,3,0,0),FontFamily=new FontFamily("Segoe UI"), TextTrimming=TextTrimming.CharacterEllipsis});
                layout.Children.Add(labels);
                card.Child=layout;
                card.ToolTip=String.Join(Environment.NewLine,new[] {a.FileName,item.Path,item.Detail}.Where(t=>!String.IsNullOrEmpty(t)));
                list.Children.Add(card);
            }
            if(busy){
                L("need").Text=done+" / "+items.Length+"  项已找到";
                return;
            }
            var chosen=items.Single(i=>i.Asset.Kind=="engine").Asset.Id;
            if(plan.AutoEngine&&Catalog.Compatible(plan.Hardware,chosen))plan.EngineId=chosen;
            ShowEstimate(done);
            Progress(100.0*done/items.Length);
            Buttons();
        }

        // Watch only candidate files in the directory the user selected. No
        // background hashing until a completed file appears or changes.
        static string Snapshot(string folder)
        {
            try
            {
                if(!LocalDisks.Ordinary(folder)||!Directory.Exists(folder))return "<absent>";
                var stamps=new List<string>();
                foreach(string suffix in new[]{"","text_encoders","vae","diffusion_models","unet","models","models\\text_encoders","models\\vae","models\\diffusion_models","models\\unet"})
                {
                    string sub=Path.Combine(folder,suffix);
                    if(!LocalDisks.Ordinary(sub) || !Directory.Exists(sub))continue;
                    foreach(string file in Directory.EnumerateFiles(sub,"*",SearchOption.TopDirectoryOnly))
                    {
                        string ext=Path.GetExtension(file).ToLowerInvariant();
                        if(ext!=".7z" && ext!=".zip" && ext!=".safetensors" && ext!=".gguf")continue;
                        try
                        {
                            var info=new FileInfo(file);
                        if(!LocalDisks.Normal(info.Attributes))continue;
                            if(Catalog.All.Any(a=>a.Bytes==info.Length))
                                stamps.Add(suffix+"|"+info.Name+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks);
                        }
                        catch(IOException){}
                    }
                }
                stamps.Sort(StringComparer.OrdinalIgnoreCase);
                return String.Join("\n",stamps);
            }
            catch(IOException) {return "<busy>";}
            catch(UnauthorizedAccessException){return "<unreadable>";}
        }
        async void WatchFolder()
        {
            if(closed || Running || Ready || checkingFolder || step!=1 || Box("downloads").IsKeyboardFocused)return;
            string folder=Box("downloads").Text.Trim();
            if(String.IsNullOrEmpty(folder))return;
            checkingFolder=true;
            try
            {
                var snap=await Task.Run(()=>Snapshot(folder));
                if(closed||Running||step!=1||Box("downloads").Text.Trim()!=folder)return;
                if((snap!=lastSnapshot && (lastSnapshot!=null || Directory.Exists(folder))) ||
                   (items!=null && items.Any(a=>!a.Ready && (a.Detail??"").Contains("文件被占用"))))
                    Scan(true);
            }
            finally {checkingFolder=false;}
        }

        Action<string,int> Updates(int myAttempt,int start,int range)
        {
            return (message,percentage)=>{
                if(win.Dispatcher.HasShutdownStarted)return;
                win.Dispatcher.BeginInvoke(new Action(()=>{
                    if(closed || !Running || myAttempt!=attempt || operation.IsCancellationRequested)return;
                    if(percentage>=0) Progress(start+Math.Min(100,percentage)*range/100.0);
                    if(installing)
                    {
                        L("phaseDetail").Text=message;
                        Footer(percentage>=0 ? "当前阶段  "+Math.Min(100,percentage)+"%" : "正在处理，请稍候…");
                    }
                    else ScanStatus(message,percentage);
                }));
            };
        }
        void StartOperation(bool setup)
        {
            operation=new CancellationTokenSource();attempt++;
            installing=setup;
            folderTimer.Stop();
            ClearError();
            Buttons();
        }
        void CompleteOperation()
        {
            attempt++;
            operation.Dispose(); operation=null;installing=false;
            if(requestedClose){win.Close();return;}
            if(step==1&&!Ready)folderTimer.Start();
            Buttons();
        }

        async void Install()
        {
            if(Running || !Ready)return;
            DisposeDirectorStep();
            installFailed=false;
            StartOperation(true);
            SetStep(3);
            L("phase").Text="01   配置运行环境";
            L("phaseDetail").Text="正在检查已校验的文件…";
            L("phaseTip").Text=plan.BindExternal?"复用已有 Python 和模型，只在画室目录保存数据。":"准备内置 Python 和模型，请勿移动下载文件。";
            L("installFolder").Text=plan.Home;
            Footer("准备中…");
            try
            {
                var token=operation.Token;
                var files=items;
                var update=Updates(attempt,0,55);
                await Task.Run(()=>Deploy.Install(plan,files,update,token),token);
                token.ThrowIfCancellationRequested();
                attempt++;
                L("phase").Text="02   "+(plan.Calibrate?"验证环境并试跑生图":"验证运行环境");
                L("phaseTip").Text=plan.Calibrate?"校准会暂时占用 GPU 和内存，大尺寸可能需要数分钟。":"检查推理服务和工作流。";
                L("phaseDetail").Text="启动本机推理服务…";
                Progress(55);
                var validate=Updates(attempt,55,45);
                var result=await Task.Run(()=>StudioSetup.ValidateAndSave(plan,validate,token),token);
                string directorSummary=await ApplyOptionalDirectorSetupAsync(token);
                attempt++;
                L("readyGpu").Text=plan.Hardware.Gpu;
                L("readyModel").Text=Catalog.Get(plan.ModelId).Label+"    ·    "+Catalog.Get(plan.EncoderId).Label+"    ·    "+result.Size+" × "+result.Size;
                L("summary").Text=result.Summary;
                L("directorSummary").Text=directorSummary.Trim().Replace("AI 视觉导演：","").Replace("AI 视觉导演 · ","");
                L("readyFolder").Text=(plan.Shared?"直接复用  ·  "+plan.Runtime+"\n":"独立部署  ·  ")+plan.Home;
                SetStep(4);
            }
            catch(OperationCanceledException)
            {
                installFailed=true;
                L("phase").Text="配置已取消";
                L("phaseDetail").Text="可重新检测已准备好的文件，继续配置。";
                L("phaseTip").Text="";
                Footer("已停止。");
            }
            catch(Exception ex)
            {
                installFailed=true;
                L("phase").Text="配置未完成";
                L("phaseDetail").Text="可以重新检测现有文件，或返回修改配置。";
                L("phaseTip").Text="";
                ShowError("配置遇到问题",ex);
            }
            finally {CompleteOperation();}
        }
    }
}

