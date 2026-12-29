using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

internal sealed partial class Desk
{
    // Static wallpaper + small independent vector layers. There is no render loop
    // for static/eco, in the background, or while the inference queue is active.
    readonly DispatcherTimer drift=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(45)};
    readonly List<Action<double>> actors=new List<Action<double>>();
    double sceneSeconds;
    readonly System.Diagnostics.Stopwatch frameClock = new System.Diagnostics.Stopwatch();
    TranslateTransform capsule;
    Line cable;
    void SetAmbient()
    {
        if(!visualReady)return;
        SyncSupportClock();
        var front=At<Canvas>("liveArt");
        front.Visibility = Animate && motion==2 && !WorkActive && At<Image>("preview").Source==null ? Visibility.Visible : Visibility.Collapsed;
        if(CanDrift && actors.Count>0) { if(!drift.IsEnabled) {frameClock.Restart();drift.Start();} }
        else if(drift.IsEnabled) drift.Stop();
    }
    void MoveScene(object sender, EventArgs e)
    {
        if(!CanDrift) {drift.Stop();return;}
        sceneSeconds+=Math.Min(.13,frameClock.Elapsed.TotalSeconds);frameClock.Restart();
        foreach(var update in actors) update(sceneSeconds);
    }
    static Brush Halo(string color)
    {
        var c=Paint(color).Color;
        return new RadialGradientBrush(c,Color.FromArgb(0,c.R,c.G,c.B));
    }
    static Path Art(Canvas world,string data,Brush fill,string stroke=null,double weight=1)
    {
        var p=new Path {Style=null,Fill=fill,Data=Geometry.Parse(data),Stroke=stroke==null?null:Paint(stroke),StrokeThickness=weight,StrokeLineJoin=PenLineJoin.Round};
        world.Children.Add(p);
        return p;
    }
    static Ellipse Disc(Canvas world,Brush color,double x,double y,double w,double h)
    {
        var b=new Ellipse{Width=w,Height=h,Fill=color};
        Canvas.SetLeft(b,x-w/2); Canvas.SetTop(b,y-h/2);
        world.Children.Add(b);
        return b;
    }
    static TranslateTransform MoveLayer(UIElement view)
    {
        var t=new TranslateTransform(); view.RenderTransform=t; return t;
    }
    void Scatter(Canvas sky,int count,bool snow)
    {
        for(int i=0;i<count;i++)
        {
            double x=decorative.NextDouble()*1200,y=decorative.NextDouble()*800;
            double size=.9+decorative.NextDouble()*(snow?3.1:1.9);
            var dot=Disc(sky,Paint(snow?"F1F7FF":"FFD490"),x,y,size,size);
            var t=MoveLayer(dot);
            dot.Opacity=.44;
            actors.Add(s=>{
                if(snow) {
                    t.Y=(y+s*(18+6*size))%805-y;
                    t.X=7*Math.Sin(s*.5+y);
                } else t.Y=27*Math.Sin(y+s*.67);
                dot.Opacity=.39+.29*Math.Sin(s*.75+x);
            });
        }
    }
    void DrawScene()
    {
        var world=At<Canvas>("world");
        drift.Stop();actors.Clear();world.Children.Clear();capsule=null;cable=null;
        sceneSeconds=0;
        switch(themes[themeIndex].Key)
        {
            case "mist":
                var dawn=Disc(world,Halo("86FFEAB3"),1030,288,245,196);
                var cloud=MoveLayer(Disc(world,Halo("90FFFEF6"),826,538,490,72));
                actors.Add(s=>{ dawn.Opacity=.6+.35*Math.Sin(s*.72); cloud.X=80*Math.Sin(s*.14); });
                break;
            case "tide":
                var beam=Art(world,"M1130,274 L824,197 V342 Z",new LinearGradientBrush(Paint("00FFDE67").Color,Paint("CCFFE384").Color,0));
                var rot=new RotateTransform(0,1130,274);beam.RenderTransform=rot;
                actors.Add(s=>{rot.Angle=19*Math.Sin(s*1.07);beam.Opacity=.53+.4*Math.Sin(s*.81);});
                var sail=new Canvas();world.Children.Add(sail);
                Art(sail,"M-38,0 L32,0 L20,13 L-23,13 Z",Paint("FFFEF6"));
                Art(sail,"M-5,-52 V-5 H-32 Z",Paint("FFFFF8"));
                Art(sail,"M0,-44 L23,-5 H0 Z",Paint("FFCB52"));
                var movement=MoveLayer(sail); movement.X=1112;movement.Y=707;
                actors.Add(s=>{movement.X=1112+48*Math.Sin(s*.71);movement.Y=707+6*Math.Sin(s*2.1);});
                break;
            case "sea": DrawSubmarine(world);break;
            case "moon":
                var glow=Disc(world,Halo("5AFF8643"),1025,253,430,412);
                actors.Add(s=>glow.Opacity= .57+.40*Math.Sin(s*1.5));
                for(int i=0;i<12;i++)
                {
                    double x=1010+decorative.NextDouble()*61,y=470+decorative.NextDouble()*212;
                    var ripple=Disc(world,Paint("FFCB72"),x,y,9+decorative.NextDouble()*27,1.4);
                    var tr=MoveLayer(ripple);ripple.Opacity=.44;
                    actors.Add(s=>{tr.X=21*Math.Sin(s*1.37+y);ripple.Opacity=.3+.29*Math.Cos(s*.94+x);});
                }
                Scatter(world,24,false);
                break;
            case "kiln":
                var shine=Disc(world,Halo("64FFB969"),1049,335,151,404);
                var shineX=MoveLayer(shine);
                actors.Add(s=>{shineX.X=49*Math.Sin(s*1.23);shine.Opacity=.5+.4*Math.Sin(s*.53);});
                Scatter(world,24,false);
                break;
            case "snow": Scatter(world,82,true);break;
        }
        LiveLayer();
        ResetScenePosition();
        SetAmbient();
    }

    void DrawSubmarine(Canvas world)
    {
        var gold=Paint("FFD065");
        cable=new Line{ X1=1111,X2=1111,Y1=92,Y2=334,Stroke=gold,StrokeThickness=1.45};
        world.Children.Add(cable);
        Art(world,"M1078,83 H1142 L1130,96 H1087 Z",Paint("EA7157"));
        Art(world,"M1094,82 V70 H1120 V82 H1134 V85 H1086 V82 Z",Paint("FFFEF1"));
        Art(world,"M1101,74 H1112 V80 H1101 Z",Paint("FF9E6A"));
        var sub=new Canvas();world.Children.Add(sub);
        Art(sub,"M-39,-5 L-210,-38 V45 L-39,6 Z",new LinearGradientBrush(Paint("00FFE5A1").Color,Paint("AAFFF1BB").Color,0));
        Art(sub,"M-25,24 V41 H25 V24 M-32,41 H32",null,"E59735",4);
        Disc(sub,Paint("CD7818"),0,-38,16,17);
        Disc(sub,new LinearGradientBrush(Paint("FFE88D").Color,Paint("ED9222").Color,82),0,0,86,80);
        Disc(sub,Paint("9E5313"),0,0,64,64);
        Disc(sub,Paint("FCAF30"),0,0,58,58);
        Disc(sub,new LinearGradientBrush(Paint("497EB3").Color,Paint("09294A").Color,85),0,0,45,45);
        Art(sub,"M-15,-3 Q-13,-14 -3,-15",null,"B8E9FB",3);
        for(int i=0;i<10;i++) Disc(sub,Paint("FFF1B6"),26*Math.Cos(i*.628),26*Math.Sin(i*.628),3,3);
        Disc(sub,Paint("FFF4BA"),-42,0,9,12);
        capsule=MoveLayer(sub);capsule.X=1111;
        Dive(fraction,false);
        actors.Add(s=>{capsule.Y=336+32*Math.Sin(s*1.08);cable.Y2=capsule.Y-40;});
        for(int i=0;i<10;i++)
        {
            double x=1152+decorative.NextDouble()*35,y=150+decorative.NextDouble()*430;
            double r=decorative.NextDouble()*5+2;
            var bubble=Disc(world,null,x,y,r,r);
            bubble.Stroke=Paint("85A4E4F8");bubble.StrokeThickness=1;
            var tr=MoveLayer(bubble);
            actors.Add(s=>{tr.X=4*Math.Sin(x+s);tr.Y=600-(600-y+s*(26+r*2))%465-y;});
        }
    }
    void Dive(double progress,bool running)
    {
        if(capsule==null)return;
        double y=running && motion>0 ? 210+progress*395 : 336;
        double old=capsule.Y;
        capsule.Y=y;
        cable.Y2=y-40;
        if(Animate && old>0 && Math.Abs(y-old)>1)
        {
            Tween(capsule,TranslateTransform.YProperty,old,y,285);
            Tween(cable,Line.Y2Property,old-40,y-40,285);
        }
    }
    // Only draw foreground decorations inside the empty preview. Never put
    // a particle, light beam or drifting object on top of a generated image.
    void LiveLayer()
    {
        Canvas front=At<Canvas>("liveArt");
        front.Children.Clear();
        front.Clip=new RectangleGeometry(new Rect(497,185,697,445),16,16);
        string key=themes[themeIndex].Key;
        if(key=="mist" || key=="tide")
        {
            bool mist=key=="mist";
            for(int i=0;i<6;i++)
            {
                int n=i;
                double size=1.18-n*.09;
                var bird=Art(front,"M-14,-4 Q-5,-6 0,3 Q6,-6 14,-4 Q4,-3 0,6 Q-4,-3 -14,-4 Z",Paint(mist?"BA43565C":"E1FFFFFF"));
                var stretch=new ScaleTransform(size,size);
                var move=new TranslateTransform();
                var group=new TransformGroup();
                group.Children.Add(stretch);group.Children.Add(move);bird.RenderTransform=group;
                actors.Add(s=>{
                    double x=1120-((s*47+218-n*41+780)%780);
                    move.X=x; move.Y=239+n*12+19*Math.Sin(.88*s+n*.48)-6*Math.Cos(.33*s+n*.9);
                    stretch.ScaleY=size*(.28+1.18*Math.Sin(4.6*s+n*.85));
                    bird.Opacity=Math.Max(0,Math.Min(1,Math.Min((x-510)/70,(1100-x)/52)));
                });
            }
            if(mist)
            {
                for(int i=0;i<3;i++)
                {
                    int n=i;
                    var fog=Disc(front,Halo("B5FFFCF4"),0,0,380,68);
                    var t=MoveLayer(fog);
                    actors.Add(s=>{t.X=730+n*116+164*Math.Sin(s*.31+n*2);t.Y=540+n*26+8*Math.Sin(s*.7+n);});
                }
            }
        }
        else if(key=="sea")
        {
            var whale=new Canvas();
            front.Children.Add(whale);
            Art(whale,"M-68,0 Q-60,-29 -16,-24 Q17,-20 38,-10 C54,-3 61,-15 65,-29 Q49,-34 51,-50 Q64,-49 69,-37 Q78,-54 90,-51 Q89,-34 73,-29 C73,7 43,25 -13,24 Q-65,24 -68,0Z",new LinearGradientBrush(Paint("77B6E2").Color,Paint("27609A").Color,88));
            Art(whale,"M-67,4 Q-40,17 -12,9 Q2,8 11,21 Q-54,32 -67,4Z",Paint("C0DBEA"));
            Art(whale,"M-28,3 Q-5,-1 3,16 Q-16,17 -28,3Z",Paint("32618B"));
            Disc(whale,Paint("132E51"),-45,-4,5,5);
            var tilt=new RotateTransform();var move=new TranslateTransform();
            var g=new TransformGroup();g.Children.Add(tilt);g.Children.Add(move);whale.RenderTransform=g;
            actors.Add(s=>{
                double x=1200-(s*53+180)%810;
                move.X=x; move.Y=554+20*Math.Sin(s*1.34);
                tilt.Angle=-8*Math.Cos(s*1.34);
                whale.Opacity=Math.Max(0,Math.Min(.86,Math.Min((x-492)/90,(1200-x)/86)));
            });
        }
        else if(key=="snow" || key=="moon" || key=="kiln")
        {
            bool flakes=key=="snow", petals=key=="moon";
            int count=flakes?64:petals?17:29;
            for(int i=0;i<count;i++)
            {
                double x=506+decorative.NextDouble()*682;
                double y=decorative.NextDouble()*440;
                double a=decorative.NextDouble();
                FrameworkElement dot;
                if(petals)
                    dot=Art(front,"M-7,0 Q-4,-7 7,-4 Q5,3 -7,0Z",Paint("FF9359"));
                else
                {
                    double r=flakes?2.4+a*4.3:3+a*3;
                    dot=Disc(front,Paint(flakes?"F5FCFF":"FFCA67"),0,0,r,r);
                }
                var spin=new RotateTransform(); var tr=new TranslateTransform();
                var g=new TransformGroup();g.Children.Add(spin);g.Children.Add(tr);dot.RenderTransform=g;
                actors.Add(s=>{
                    double h=(y+s*(flakes?38+45*a:petals?36+29*a:22+26*a))%440;
                    tr.X=x+Math.Sin(s*(1.1+a*.6)+a*41)*(petals?45:14);
                    tr.Y=190+(flakes||petals?h:440-h);
                    if(petals)spin.Angle=y+85*s;
                    dot.Opacity=Math.Min(1,Math.Min(h,440-h)/49)*(.51+.32*Math.Sin(a*14+s*1.8));
                });
            }
        }
        else if(key=="graphite")
        {
            for(int i=0;i<3;i++)
            {
                int n=i;
                var light=Disc(front,Halo(n==0?"4C66EAC2":"335EBEDE"),0,0,290,134);
                var t=MoveLayer(light);
                actors.Add(s=>{t.X=830+118*Math.Sin(.54*s+n*2);t.Y=497+34*Math.Cos(.89*s+n);});
            }
        }
    }

    void ResetScenePosition()
    {
        sceneSeconds=0;
        foreach(var fn in actors) fn(0);
        if(!WorkActive) Dive(0,false);
    }
    void StartScene()
    {
        if(!CanDrift) return;
        var front=At<Canvas>("liveArt");
        if(front.Visibility==Visibility.Visible)
        {
            Tween(front,UIElement.OpacityProperty,.15,1,280);
            var tr=new TranslateTransform();
            front.RenderTransform=tr;
            Tween(tr,TranslateTransform.XProperty,24,0,450);
        }
        if(capsule!=null) Tween(capsule,TranslateTransform.YProperty,225,336,680);
    }


}
