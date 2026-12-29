using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Web.Script.Serialization;
using System.Collections.Generic;

internal sealed partial class Desk
{
    static BitmapSource SupportCode(string name)
    {
        using(var data=Resource("Support."+name+".png")){
            var image=new BitmapImage();
            image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.StreamSource=data;
            image.EndInit();
            image.Freeze();
            return image;
        }
    }
    // An empty list intentionally takes no space. No requests until a link is clicked.
    static void FillSocial(Window window,WrapPanel row)
    {
        try{
            var links=new JavaScriptSerializer().Deserialize<List<Dictionary<string,string>>>(ReadResource("Support.links.json"));
            if(links==null)return;
            foreach(var link in links){
                string label,address;
                Uri uri;
                if(link==null||!link.TryGetValue("label",out label)||!link.TryGetValue("url",out address)
                   ||String.IsNullOrWhiteSpace(label)||label.Length>16||!Uri.TryCreate(address,UriKind.Absolute,out uri)
                   ||uri.Scheme!=Uri.UriSchemeHttps||uri.Host.Length==0||uri.UserInfo.Length!=0)continue;
                string target=uri.AbsoluteUri;
                var button=new Button{Content=label+"  ↗",ToolTip=target,Margin=new Thickness(4,2,4,2)};
                button.Click+=delegate{
                    try{Process.Start(new ProcessStartInfo(target){UseShellExecute=true});}
                    catch(Exception){MessageBox.Show(window,"无法打开链接，请检查默认浏览器。","千问画室");}
                };
                row.Children.Add(button);
                if(row.Children.Count>=3)break;
            }
            if(row.Children.Count>0)row.Visibility=Visibility.Visible;
        }catch(Exception ex){Debug.WriteLine(ex.Message);}
    }
    void Heartbeat(FrameworkElement element,bool repeat)
    {
        if(!Animate||WorkActive||motion!=2)return;
        var beat=new ScaleTransform();
        element.RenderTransformOrigin=new Point(.5,.5);
        element.RenderTransform=beat;
        var pulse=new DoubleAnimation(1,repeat?1.075:1.18,TimeSpan.FromMilliseconds(repeat?1300:170)){
            AutoReverse=true,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},
            RepeatBehavior=repeat?RepeatBehavior.Forever:new RepeatBehavior(1),FillBehavior=FillBehavior.Stop
        };
        beat.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
        beat.BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
    }
    // Freeze a tiny in-memory backdrop once. No blur shader on the canvas during inference.
    Brush FrostedBackdrop(Brush fallback)
    {
        if(motion==0||WorkActive||!SystemParameters.ClientAreaAnimation)return fallback;
        try{
            var shell=At<Grid>("shellRoot");
            if(shell.ActualWidth<=0||shell.ActualHeight<=0)return fallback;
            int w=145,h=Math.Max(1,(int)(w*shell.ActualHeight/shell.ActualWidth));
            var capture=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen()){
                var rect=new Rect(0,0,w,h);
                dc.DrawRectangle(new VisualBrush(shell){Stretch=Stretch.Fill},null,rect);
                dc.DrawRectangle(fallback,null,rect);
            }
            capture.Render(visual);
            capture.Freeze();
            return new ImageBrush(capture){Stretch=Stretch.Fill};
        }catch(Exception){return fallback;}
    }
    // The idle pulse is independent of the animated scene (graphite has no actors).
    readonly System.Windows.Threading.DispatcherTimer supportClock =
        new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {Interval=TimeSpan.FromSeconds(28)};

    void WireSupportButton()
    {
        var button=B("headerSupport");
        button.Click+=delegate{ShowSupport(true);};
        button.MouseEnter+=delegate{PulseHeader(false);};
        supportClock.Tick+=delegate{
            if(!CanDrift||!button.IsVisible){SyncSupportClock();return;}
            if(!button.IsMouseOver&&!button.IsKeyboardFocused)PulseHeader(true);
        };
        win.Closed+=delegate{supportClock.Stop();};
        SyncSupportClock();
    }

    void SyncSupportClock()
    {
        if(CanDrift){
            if(!supportClock.IsEnabled)supportClock.Start();
        }else{
            supportClock.Stop();
            var heart=At<Grid>("headerHeart");
            if(heart.RenderTransform!=Transform.Identity)heart.RenderTransform=Transform.Identity;
        }
    }

    void PulseHeader(bool idle)
    {
        if(!Animate || WorkActive || !win.IsActive || failed || (idle && !CanDrift))return;
        var heart=At<Grid>("headerHeart");
        var scale=new ScaleTransform();
        heart.RenderTransform=scale;
        bool eco=motion==1;
        var duration=TimeSpan.FromMilliseconds(idle?760:eco?95:155);
        var pulse=new DoubleAnimation(1,idle?1.09:eco?1.06:1.16,duration){
            AutoReverse=true,FillBehavior=FillBehavior.Stop,
            EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
    }

    void ShowSupport(bool fromHeader=false)
    {
        HideMenus();
        var shade=At<Border>("supportShade");
        Brush original=shade.Background;
        try{
            Window window;
            using(var stream=Resource("Support.xaml"))window=(Window)XamlReader.Load(stream);
            window.Owner=win;
            foreach(string key in tokens.Split(' '))window.Resources[key]=win.Resources[key];
            var sheet=(Grid)window.FindName("sheet");
            var heart=(FrameworkElement)window.FindName("heart");
            var row=(WrapPanel)window.FindName("social");
            FillSocial(window,row);
            window.Width=Math.Min(window.Width,SystemParameters.WorkArea.Width);
            window.Height=Math.Min(window.Height+(row.Children.Count>0?48:0),SystemParameters.WorkArea.Height);
            foreach(string name in new[]{"wechat","alipay"})
                ((Image)window.FindName(name)).Source=SupportCode(name);
            var art=ReadScene(themeIndex,760);
            if(art!=null)((Border)window.FindName("panorama")).Background=
                new ImageBrush(art){Stretch=Stretch.UniformToFill,AlignmentY=AlignmentY.Center};
            var resume=(Button)window.FindName("return");
            resume.Click+=delegate{window.Close();};
            ((Button)window.FindName("dismiss")).Click+=delegate{window.Close();};
            window.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){e.Handled=true;window.Close();}};
            ((Grid)window.FindName("handle")).MouseLeftButtonDown+=(s,e)=>{
                if(!e.Handled && e.LeftButton==MouseButtonState.Pressed)window.DragMove();
            };
            window.Loaded+=delegate{
                if(Animate&&!WorkActive){
                    ShowPop(sheet);
                    if(motion==2){
                        // Animate only the inner lens. Leave both barcode grids at native scale.
                        var lens=(Grid)heart.Parent;
                        var glass=new ScaleTransform();
                        lens.RenderTransformOrigin=new Point(.5,.5);
                        lens.RenderTransform=glass;
                        Tween(glass,ScaleTransform.ScaleXProperty,.86,1,280);
                        Tween(glass,ScaleTransform.ScaleYProperty,.86,1,280);
                    }
                }
                resume.Focus();
            };
            window.Activated+=delegate{Heartbeat(heart,true);};
            window.Deactivated+=delegate{heart.RenderTransform=Transform.Identity;};
            window.Closed+=delegate{heart.RenderTransform=Transform.Identity;};
            shade.Background=FrostedBackdrop(original);
            shade.Visibility=Visibility.Visible;
            window.ShowDialog();
        }catch(Exception ex){
            Debug.WriteLine(ex);
            Say("无法打开支持页面，请使用完整的发行版本。");
        }finally{
            shade.Visibility=Visibility.Collapsed;
            shade.Background=original;
            B(fromHeader?"headerSupport":"themeButton").Focus();
            SetAmbient();
        }
    }
}
