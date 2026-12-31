using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

internal sealed partial class Desk
{
    sealed class Picture
    {
        public BitmapSource Pixels;
        public string PathOnDisk, Name;
        // Source dimensions of the file. Pixels may hold a smaller decoded copy.
        public int SourceWidth, SourceHeight;
        public string Size { get { return SourceWidth + " × " + SourceHeight; } }
    }

    readonly Picture[] refs = new Picture[2], results = new Picture[2];
    readonly Image[] thumbs = new Image[2];
    readonly TextBlock[] slotLabels = new TextBlock[2];
    readonly Button[] removeButtons = new Button[2];
    readonly string[] prompts = { "", "" };
    readonly int[] quality = { 512, 768, 1024 };
    const int ReferenceEdge = 3072;
    bool editing, showingOriginal, loadingRefs;
    int importTicket;
    int level = StudioSetup.EditLevel;
    int Mode { get { return editing ? 1 : 0; } }
    bool AutoSize { get { return editing && tune.Width==0 && At<CheckBox>("follow").IsChecked == true; } }
    int Resolution { get { return AutoSize ? quality[level] : 768; } }
    bool Busy { get { return sending || job != null || imageHandoffPending || At<Grid>("zoom").Visibility == Visibility.Visible; } }

    void SelectButton(Button b, bool active)
    {
        b.Background = Tone(active ? "accentFill" : "panel");
        b.Foreground = Tone(active ? "mint" : "dim");
        b.BorderBrush = Tone(active ? "mint" : "stroke");
    }

    void SetupEditing()
    {
        B("textMode").Click += delegate { SwitchMode(false); };
        B("editMode").Click += delegate { SwitchMode(true); };
        B("before").Click += delegate { DisplayPreview(true); };
        B("after").Click += delegate { DisplayPreview(false); };
        B("again").Click += delegate {
            var pic = results[Mode];
            if (Busy || pic == null) return;
            DropImport();
            SwitchMode(true);
            refs[0] = pic;
            refs[1] = null;
            ReferencesChanged();
            Box("prompt").Clear();
            Box("prompt").Focus();
            Say("已将结果设为原图，请输入下一步修改要求");
        };
        B("pasteRef").Click += delegate {
            if (!PasteReference()) Say("请先复制图片或图片文件");
        };
        for (int i = 0; i < 2; i++) MakeSlot(i);
        var panel = At<Panel>("resolutions");
        for (int i = 0; i < quality.Length; i++)
        {
            int index = i;
            var b = new Button { Content = new[]{"512  预览","768  标准","1024  高清"}[i],
                FontSize = 12, Padding = new Thickness(2,4,2,4), Margin = new Thickness(i==0?0:6,0,0,0) };
            b.Click += delegate { level = index; UpdateDimensions(); };
            panel.Children.Add(b);
        }
        At<CheckBox>("follow").Click += delegate { UpdateDimensions(); };
        win.PreviewDragOver += (s,e) => {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = Busy || DiffOpen || ProOpen || DirectorOpen || OnboardingOpen || FeatureGuideOpen ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        win.PreviewDrop += (s,e) => {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            if (Busy || DiffOpen || ProOpen || DirectorOpen || OnboardingOpen || FeatureGuideOpen) return;
            int index = -1;
            for (int i=0;i<2;i++) if (editing && At<Panel>("slots").Children[i].IsMouseOver) index=i;
            ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop),index);
        };
        win.PreviewKeyDown += (s,e) => {
            if (!DiffOpen && !DirectorOpen && !OnboardingOpen && !FeatureGuideOpen && !ProOpen && !Busy && e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !KeepTextPaste() && PasteReference())
                e.Handled = true;
        };
        SwitchMode(false);
    }

    void MakeSlot(int i)
    {
        var host = new Grid { Margin = new Thickness(i==0?0:5,0,i==0?5:0,0) };
        var face = new StackPanel { Orientation=Orientation.Vertical };
        thumbs[i] = new Image { Height=45, Width=92, Stretch=Stretch.Uniform };
        slotLabels[i] = new TextBlock { FontSize=12, HorizontalAlignment=HorizontalAlignment.Center };
        face.Children.Add(thumbs[i]);
        face.Children.Add(slotLabels[i]);
        var pick = new Button { Content=face, Background=Tone("field"), BorderBrush=Tone("stroke"),
            HorizontalContentAlignment=HorizontalAlignment.Stretch, Padding=new Thickness(0), AllowDrop=true };
        AutomationProperties.SetName(pick,i==0?"添加原图":"添加参考图");
        pick.Click += delegate {
            var dialog = new OpenFileDialog { Title=i==0?"选择原图":"选择第二张参考图", Multiselect=i==0,
                Filter="图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp|所有文件|*.*" };
            if (dialog.ShowDialog(win)==true) ImportFiles(dialog.FileNames,i);
        };
        host.Children.Add(pick);
        removeButtons[i] = new Button { Content="×", FontSize=17, Width=24, Height=24, Padding=new Thickness(0),
            Margin=new Thickness(3), Background=Tone("panel"), VerticalAlignment=VerticalAlignment.Top,
            HorizontalAlignment=HorizontalAlignment.Right, ToolTip="移除这张图" };
        removeButtons[i].Click += delegate {
            if (i==0) refs[0]=refs[1];
            refs[1]=null;
            ReferencesChanged();
        };
        host.Children.Add(removeButtons[i]);
        At<Panel>("slots").Children.Add(host);
    }

    void SwitchMode(bool edit)
    {
        if (Busy || DiffOpen) return;
        prompts[Mode] = Box("prompt").Text;
        editing = edit;
        Reveal(At<StackPanel>("refs"));
        applyingProgrammaticPrompt = true;
        try { Box("prompt").Text = prompts[Mode]; }
        finally { applyingProgrammaticPrompt = false; }
        OnStudioModeSwitched(editing);
        SelectButton(B("textMode"),!editing);
        SelectButton(B("editMode"),editing);
        L("promptLabel").Text = editing ? "修改要求" : "提示词";
        L("hint").Text = editing ? "例如：只把窗外换成雪景，保留主体和构图" : "描述你想创作的画面，让想象自由展开…";
        At<StackPanel>("refs").Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        At<CheckBox>("follow").Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        if (editing) RedrawSlots();
        Fill(0);
        elapsed.Reset();
        if (online) Say(editing && refs[0]==null ? "点击、拖入或粘贴图片" : "准备就绪");
        UpdateDimensions();
        DisplayPreview(false);
        Refresh();
    }

    void RedrawSlots()
    {
        for (int i=0;i<2;i++)
        {
            Picture pic = refs[i];
            thumbs[i].Source = pic==null?null:pic.Pixels;
            thumbs[i].Visibility = removeButtons[i].Visibility = pic==null?Visibility.Collapsed:Visibility.Visible;
            slotLabels[i].Text = pic==null ? (i==0?"＋  添加原图":"＋  图二（可选）")
                : (i==0?"图一  ":"图二  ") + pic.Size;
            var pick = ((Grid)At<Panel>("slots").Children[i]).Children[0] as Button;
            pick.ToolTip = pic==null ? "点击选择，或拖入图片" : pic.Name + "  ·  点击替换";
        }
    }

    void ReferencesChanged()
    {
        referenceRevision++;
        results[1] = null;
        pages[1].Clear();selectedPage[1]=0;
        RedrawSlots();
        UpdateDimensions();
        DisplayPreview(true);
        Fill(0);
        elapsed.Reset();
        Say(refs[0]==null ? "请添加原图" : refs[1]==null ? "已载入原图，请描述要修改的内容" : "可在修改要求中用「图一」「图二」指定参考图");
        OnStudioReferencesChanged();
    }

    void UpdateDimensions()
    {
        bool auto = AutoSize;
        B("changeCustom").Visibility=tune.Width>0?Visibility.Visible:Visibility.Collapsed;
        At<CheckBox>("follow").Visibility=editing && tune.Width==0?Visibility.Visible:Visibility.Collapsed;
        At<Panel>("sizes").Visibility = auto || tune.Width>0 ? Visibility.Collapsed : Visibility.Visible;
        At<Panel>("resolutions").Visibility = auto ? Visibility.Visible : Visibility.Collapsed;
        L("sizeLabel").Text = auto ? "尺寸" : "画幅";
        var buttons = At<Panel>("resolutions").Children;
        for(int i=0;i<buttons.Count;i++) SelectButton((Button)buttons[i],i==level);
        int width=W, height=H;
        if (auto)
        {
            double factor = refs[0] == null ? 1 : Math.Sqrt((double)refs[0].SourceWidth / refs[0].SourceHeight);
            width = 32 * Math.Max(1, (int)Math.Round(Resolution * factor / 32));
            height = 32 * Math.Max(1, (int)Math.Round(Resolution / factor / 32));
        }
        outputW=width;outputH=height;
        L("pixels").Text = auto && refs[0]==null ? "按图一比例" : width + " × " + height;
        FitCanvas();
    }

    void DisplayPreview(bool original)
    {
        Picture result = results[Mode];
        bool compare = editing && result!=null && refs[0]!=null;
        showingOriginal = editing && (original || result==null);
        Picture pic = showingOriginal ? refs[0] : result;
        current = pic==null ? null : pic.PathOnDisk;
        At<Image>("preview").Source = pic==null ? null : pic.Pixels;
        At<Image>("preview").Visibility = pic==null ? Visibility.Collapsed : Visibility.Visible;
        At<Grid>("blank").Visibility = pic==null ? Visibility.Visible : Visibility.Collapsed;
        At<StackPanel>("compare").Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        L("previewTitle").Visibility = compare ? Visibility.Collapsed : Visibility.Visible;
        L("previewTitle").Text = showingOriginal && pic!=null ? "原图" : "预览";
        SelectButton(B("before"),showingOriginal);
        SelectButton(B("after"),!showingOriginal);
        B("copy").Visibility = B("expand").Visibility = pic==null ? Visibility.Collapsed : Visibility.Visible;
        B("again").Visibility = result!=null && !showingOriginal ? Visibility.Visible : Visibility.Collapsed;
        L("info").Text = pic==null ? "" : pic.Size;
        L("filename").Visibility = pic==null ? Visibility.Collapsed : Visibility.Visible;
        L("filename").Text = pic==null ? "" : pic.Name;
        L("filename").ToolTip = L("filename").Text;
        UpdatePager();
        LayoutTheme();
        if(pic!=null)Reveal(At<Image>("preview"));
        SetAmbient();
    }


    static Picture FromPixels(BitmapSource pixels, string path)
    {
        if (pixels==null || pixels.PixelWidth<1 || pixels.PixelHeight<1) throw new InvalidDataException("未读取到图片");
        if ((long)pixels.PixelWidth * pixels.PixelHeight > 100000000L) throw new InvalidDataException("图片过大，请缩小后再添加");
        double aspect = (double)pixels.PixelWidth / pixels.PixelHeight;
        if (aspect > 8 || aspect < .125) throw new InvalidDataException("图片过长，请先裁剪到 8:1 以内");
        if (pixels.CanFreeze) pixels.Freeze();
        return new Picture { Pixels=pixels, SourceWidth=pixels.PixelWidth, SourceHeight=pixels.PixelHeight, Name=path==null?"剪贴板图片":Path.GetFileName(path), PathOnDisk=path };
    }

    static Picture LoadReference(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("找不到图片");
        if (new FileInfo(path).Length > 96L*1024*1024) throw new InvalidDataException("请使用小于 96 MB 的图片");
        int orientation = 1, sourceW, sourceH;
        BitmapSource pixels;
        using (var stream = File.OpenRead(path))
        {
            var frame = BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
            sourceW=frame.PixelWidth; sourceH=frame.PixelHeight;
            if ((long)sourceW * sourceH > 100000000L) throw new InvalidDataException("图片过大，请缩小后再添加");
            try
            {
                var meta = frame.Metadata as BitmapMetadata;
                if (meta!=null) orientation = Convert.ToInt32(meta.GetQuery("/app1/ifd/{ushort=274}"));
            }
            catch (Exception) { orientation=1; }
        }
        using (var s=File.OpenRead(path))
        {
            var bmp=new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption=BitmapCacheOption.OnLoad;
            bmp.StreamSource=s;
            if (Math.Max(sourceW,sourceH) > ReferenceEdge)
            {
                if (sourceW >= sourceH) bmp.DecodePixelWidth=ReferenceEdge;
                else bmp.DecodePixelHeight=ReferenceEdge;
            }
            bmp.EndInit();
            pixels=bmp;
        }
        var matrix = Matrix.Identity;
        if (orientation==2 || orientation==5 || orientation==7) matrix.Scale(-1,1);
        if (orientation==4) matrix.Scale(1,-1);
        if (orientation==3) matrix.Rotate(180);
        if (orientation==6 || orientation==7) matrix.Rotate(90);
        if (orientation==8 || orientation==5) matrix.Rotate(270);
        // Realize the rotation here as well, so the window thread only receives finished pixels.
        if (!matrix.IsIdentity) pixels=new CachedBitmap(new TransformedBitmap(pixels,new MatrixTransform(matrix)),
            BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var picture=FromPixels(pixels,path);
        bool turned=orientation>=5 && orientation<=8;
        picture.SourceWidth=turned?sourceH:sourceW;
        picture.SourceHeight=turned?sourceW:sourceH;
        return picture;
    }

    // A newer picture replaces an import that is still being decoded.
    void DropImport() { importTicket++; loadingRefs=false; }

    bool KeepTextPaste()
    {
        if (DirectorOpen) return true;
        if (Keyboard.FocusedElement is PasswordBox) return true;
        var box = Keyboard.FocusedElement as TextBox;
        if (box == null || box.IsReadOnly) return false;
        if (box != Box("prompt")) return true;
        try { return Clipboard.ContainsText(); }
        catch (Exception) { return false; }
    }

    async void ImportFiles(string[] files,int slot)
    {
        if (Busy || files==null || files.Length==0) return;
        if (files.Length>2) { Say("最多添加两张图片，请选一张原图和一张参考图"); return; }
        int ticket=++importTicket;
        loadingRefs=true;
        slotLabels[files.Length==2 || refs[0]==null || slot==0 ? 0 : 1].Text="正在读取…";
        Say("正在读取图片…");
        Refresh();
        try
        {
            var pictures=await Task.Run(() => Array.ConvertAll(files,LoadReference));
            if (closing || ticket!=importTicket) return;
            AssignPictures(pictures,slot);
        }
        catch (Exception e)
        {
            if (!closing && ticket==importTicket) Say("图片读取失败，请检查文件或转为 PNG / JPG  ·  "+e.Message);
        }
        finally
        {
            if (!closing && ticket==importTicket) { loadingRefs=false; RedrawSlots(); Refresh(); }
        }
    }

    void AssignPictures(Picture[] pictures,int slot)
    {
        if (!editing) SwitchMode(true);
        if (pictures.Length==2) { refs[0]=pictures[0]; refs[1]=pictures[1]; }
        else
        {
            int i = refs[0]==null || slot==0 ? 0 : 1;
            refs[i]=pictures[0];
        }
        ReferencesChanged();
    }

    bool PasteReference(IDataObject source = null)
    {
        try
        {
            var data = source ?? Clipboard.GetDataObject();
            if (data == null) return false;
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                ImportFiles((string[])data.GetData(DataFormats.FileDrop),-1);
                return true;
            }
            using (var png = data.GetDataPresent("PNG") ? data.GetData("PNG") as Stream : null)
            {
                if (png != null && png.CanRead && png.CanSeek && png.Length < 96L*1024*1024)
                {
                    png.Position=0;
                    var frame=BitmapFrame.Create(png,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                    DropImport();
                    AssignPictures(new[]{FromPixels(frame,null)},-1);
                    return true;
                }
            }
            if (!data.GetDataPresent(DataFormats.Bitmap)) return false;
            BitmapSource pixels = data.GetData(DataFormats.Bitmap) as BitmapSource;
            if (pixels==null) return false;
            // Windows clipboard DIBs often have undefined alpha, including on screenshots.
            if (pixels.Format == PixelFormats.Bgra32 || pixels.Format == PixelFormats.Pbgra32)
                pixels = new FormatConvertedBitmap(pixels, PixelFormats.Bgr32, null, 0);
            DropImport();
            AssignPictures(new[]{FromPixels(pixels,null)},-1);
            return true;
        }
        catch (Exception e) { Say("无法粘贴图片  ·  "+e.Message); return true; }
    }

    // Only register PNGs created by this launcher. Pre-existing files are borrowed.
    readonly object referenceGate = new object();
    volatile bool referencesClosed;
    static string inputFolder {get{return Path.Combine(StudioSetup.Active.Work,"input");}}
    static string referenceFolder {get{return Path.Combine(inputFolder, "QwenDesk");}}
    static string referenceLog {get{return Path.Combine(StudioSetup.Data, @"runtime\references.list");}}

    static bool IsLink(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    static bool SafeReferencePaths()
    {
        return !IsLink(StudioSetup.Active.Work) &&
            !IsLink(inputFolder) && !IsLink(referenceFolder) && !IsLink(dir) &&
            !IsLink(Path.GetDirectoryName(referenceLog)) &&
            (!File.Exists(referenceLog) || !IsLink(referenceLog));
    }

    static string Digest(Stream bytes)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }

    string StageReference(Picture pic)
    {
        if (referencesClosed) throw new OperationCanceledException();
        var encoder = new PngBitmapEncoder();
        BitmapSource src = pic.Pixels;
        double scale=Math.Min(1,(double)ReferenceEdge/Math.Max(src.PixelWidth,src.PixelHeight));
        if (scale<1) src=new TransformedBitmap(src,new ScaleTransform(scale,scale));
        encoder.Frames.Add(BitmapFrame.Create(src,null,null,null));
        using (var bytes = new MemoryStream())
        {
            encoder.Save(bytes);
            bytes.Position=0;
            string hash=Digest(bytes);
            string name=hash+".png";
            string path=Path.Combine(referenceFolder,name);
            lock (referenceGate)
            {
                if (referencesClosed) throw new OperationCanceledException();
                Directory.CreateDirectory(referenceFolder);
                Directory.CreateDirectory(Path.GetDirectoryName(referenceLog));
                if (!SafeReferencePaths()) throw new IOException("参考图目录已重定向，请检查本地路径");
                if (File.Exists(path))
                {
                    if (IsLink(path)) throw new IOException("参考图路径指向其他位置");
                    using (var existing=File.OpenRead(path))
                        if (existing.Length!=bytes.Length || Digest(existing)!=hash)
                            throw new IOException("同名文件已修改，未覆盖 "+path);
                }
                else
                {
                    bytes.Position=0;
                    var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    try
                    {
                        using (file) bytes.CopyTo(file);
                        File.AppendAllText(referenceLog,hash+" "+File.GetCreationTimeUtc(path).Ticks+Environment.NewLine);
                    }
                    catch
                    {
                        File.Delete(path);
                        throw;
                    }
                }
            }
            return "QwenDesk/"+name;
        }
    }

    // Keep the list on disk for retries after a crash, a sharing violation,
    // or an unfinished task on an independently started ComfyUI server.
    void ReleaseReferences(bool final)
    {
        lock (referenceGate)
        {
            if (final) referencesClosed = true;
            try
            {
                if (!File.Exists(referenceLog) || !SafeReferencePaths()) return;
                if (Backend.PortBusy)
                {
                    if (!final || sending) return;
                    var response = http.GetStringAsync("prompt");
                    if (!response.Wait(1400)) return;
                    var status = json.Deserialize<Dictionary<string, object>>(response.Result);
                    if (Convert.ToInt32(M(status["exec_info"])["queue_remaining"]) != 0) return;
                }
                bool retry = false;
                foreach (string entry in File.ReadAllLines(referenceLog))
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(entry, @"\A[a-f0-9]{64} [0-9]{1,19}\z")) continue;
                    string hash=entry.Substring(0,64);
                    string path=Path.Combine(referenceFolder,hash+".png");
                    try
                    {
                        if (!File.Exists(path) || IsLink(path) ||
                            File.GetCreationTimeUtc(path).Ticks.ToString()!=entry.Substring(65)) continue;
                        using (var data=File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                            if (Digest(data)!=hash) continue;
                        File.Delete(path);
                    }
                    catch (IOException) { retry=true; }
                    catch (UnauthorizedAccessException) { retry=true; }
                }
                if (!retry) File.Delete(referenceLog);
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); }
        }
    }
}
