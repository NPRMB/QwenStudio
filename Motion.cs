using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;

internal sealed partial class Desk
{
    readonly DispatcherTimer copiedTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1350)};
    readonly Random decorative=new Random(847);
    bool Animate {get {return visualReady && motion>0 && SystemParameters.ClientAreaAnimation && !closing && win.WindowState!=WindowState.Minimized;}}
    bool WorkActive { get {return sending || job!=null || queue>0 || TextWorking;} }
    bool CanDrift {get{return Animate && motion==2 && !WorkActive && !DirectorOpen && win.IsActive && !failed &&
        At<Grid>("zoom").Visibility!=Visibility.Visible && At<Grid>("scrim").Visibility!=Visibility.Visible;}}
    static void Tween(IAnimatable target,DependencyProperty dp,double from,double to,int ms)
    {
        var a=new DoubleAnimation(from,to,new Duration(TimeSpan.FromMilliseconds(ms))){
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
        };
        target.BeginAnimation(dp,a,HandoffBehavior.SnapshotAndReplace);
    }

    void WireEffects()
    {
        win.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object s,RoutedEventArgs e){
            var b=e.OriginalSource as Button;
            if(!Animate || b==null || b==B("quit") || b==B("minimize") || b==B("maximize"))return;
            var scale=new ScaleTransform(1,1);
            b.RenderTransformOrigin=new Point(.5,.5);
            b.RenderTransform=scale;
            double depth=b.ActualWidth>150?.979:.945;
            Tween(scale,ScaleTransform.ScaleXProperty,depth,1,motion==2?200:115);
            Tween(scale,ScaleTransform.ScaleYProperty,depth,1,motion==2?200:115);
        }),true);
        var path=At<Path>("copyPath");
        var idle=path.Data;
        copiedTimer.Tick+=delegate {copiedTimer.Stop();path.Data=idle;};
        win.Closed+=delegate { copiedTimer.Stop(); drift.Stop(); };
    }
    void CopyFeedback()
    {
        var path=At<Path>("copyPath");
        path.Data=Geometry.Parse("M1,8 L6,13 L16,2");
        if(Animate)
        {
            path.StrokeDashArray=new DoubleCollection{24,24};
            Tween(path,Shape.StrokeDashOffsetProperty,23,0,170);
        }
        copiedTimer.Stop();copiedTimer.Start();
    }
    void ShowPop(FrameworkElement card)
    {
        if(!Animate)return;
        Tween(card,UIElement.OpacityProperty,0,1,120);
        var tr=new TranslateTransform();
        card.RenderTransform=tr;
        Tween(tr,TranslateTransform.YProperty,card==At<Border>("themes")?-7:7,0,motion==2?210:130);
    }
    void Reveal(FrameworkElement target)
    {
        if(!Animate || !target.IsVisible)return;
        Tween(target,UIElement.OpacityProperty,.52,1,motion==2?205:115);
    }
    const double StepWidth=76;
    readonly string[] modeNames = {"stillMode","ecoMode","fullMode"};
    bool dragging;
    double originX;

    void SetupDial()
    {
        var dial=At<Grid>("dial");
        for(int i=0;i<3;i++)
        {
            int index=i;
            B(modeNames[i]).Click+=delegate { SetMotion(index,true); };
        }
        dial.PreviewMouseLeftButtonDown+=(s,e)=>{
            originX=e.GetPosition(dial).X;
            if(!dial.CaptureMouse()) return;
            dragging=true;
            B(modeNames[Closest(originX)]).Focus();
            e.Handled=true;
        };
        dial.PreviewMouseMove+=(s,e)=>{
            if(!dragging || !dial.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed)return;
            double x=e.GetPosition(dial).X;
            if(Math.Abs(x-originX)<3) return;
            Slide(x);
        };
        dial.PreviewMouseLeftButtonUp+=(s,e)=>{
            if(!dragging)return;
            int choice=Closest(e.GetPosition(dial).X);
            dragging=false;
            dial.ReleaseMouseCapture();
            SetMotion(choice,true);
            e.Handled=true;
        };
        dial.LostMouseCapture+=delegate {
            if(!dragging)return;
            dragging=false;
            SetMotion(motion,true);
        };
        dial.PreviewKeyDown+=(s,e)=>{
            int v=motion;
            switch(e.Key) {
                case Key.Left:case Key.Down:v--;break;
                case Key.Right:case Key.Up:v++;break;
                case Key.Home:v=0;break;
                case Key.End:v=2;break;
                default:return;
            }
            SetMotion(Math.Min(2,Math.Max(0,v)),true);
            B(modeNames[motion]).Focus();
            e.Handled=true;
        };
        dial.MouseWheel+=(s,e)=>{SetMotion(Math.Min(2,Math.Max(0,motion+Math.Sign(e.Delta))),true);e.Handled=true;};
    }

    int Closest(double x) { return Math.Max(0,Math.Min(2,(int)(x/StepWidth))); }
    void Slide(double x)
    {
        int index=Closest(x);
        if(index!=motion) SetMotion(index,true);
        PositionThumb(Math.Max(0,Math.Min(StepWidth*2,x-StepWidth*.5)),false);
    }
    void PositionThumb(double left,bool ease)
    {
        var tr=(TranslateTransform)At<Border>("thumb").RenderTransform;
        double prior=tr.X;
        tr.BeginAnimation(TranslateTransform.XProperty,null);
        tr.X=left;
        if(ease && Math.Abs(prior-left)>.1)
            Tween(tr,TranslateTransform.XProperty,prior,left,185);
    }
    void SetMotion(int level,bool save)
    {
        int previous=motion;
        motion=level;
        for(int i=0;i<3;i++)
        {
            var b=B(modeNames[i]);
            b.SetResourceReference(Control.ForegroundProperty,i==level?"mint":"dim");
            b.FontWeight=i==level ? FontWeights.SemiBold : FontWeights.Normal;
            System.Windows.Automation.AutomationProperties.SetItemStatus(b,i==level?"已选择":"");
        }
        PositionThumb(level*StepWidth,Animate && !dragging);
        RefreshDirectorMotion();
        if (save && previous!=level) Changed();
        SetAmbient();
        if(previous!=level && visualReady)
        {
            if (level==0) ResetScenePosition();
            else if(level==2 && CanDrift) StartScene();
            if(WorkActive) Dive(fraction,true);
        }
    }


    // Only the digits that change move. The underlying status polling stays unchanged.
    string digits="";
    void SetDigits(string text)
    {
        var row=At<StackPanel>("tempo");
        if(!Animate || job==null)
        {
            row.Visibility=Visibility.Collapsed;
            if(digits!="") { row.Children.Clear(); digits=""; }
            return;
        }
        row.Visibility=Visibility.Visible;
        if(digits==text)return;
        if(row.Children.Count!=text.Length) {row.Children.Clear();digits="";}
        for(int i=0;i<text.Length;i++)
        {
            if(i<digits.Length && text[i]==digits[i])continue;
            if(i>=row.Children.Count)row.Children.Add(new Grid{Height=19,Width=text[i]==':'?6:9,ClipToBounds=true});
            Grid cell=(Grid)row.Children[i];
            TextBlock last=cell.Children.Count==0?null:(TextBlock)cell.Children[cell.Children.Count-1];
            cell.Children.Clear();
            if(last!=null)
            {
                var up=new TranslateTransform(0,-20);
                last.RenderTransform=up;
                cell.Children.Add(last);
                Tween(up,TranslateTransform.YProperty,0,-20,140);
            }
            var shift=new TranslateTransform();
            var label=new TextBlock{Text=text[i].ToString(),FontFamily=new FontFamily("Consolas"),FontSize=14,VerticalAlignment=VerticalAlignment.Center,RenderTransform=shift};
            label.SetResourceReference(TextBlock.ForegroundProperty,"mint");
            cell.Children.Add(label);
            if(last!=null)Tween(shift,TranslateTransform.YProperty,19,0,140);
        }
        digits=text;
    }
}
