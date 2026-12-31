using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Collections.Generic;
using Path=System.IO.Path;

internal sealed partial class Desk
{
    sealed class Theme
    {
        public readonly string Key, Name, Palette;
        public Theme(string key,string name,string tokens) { Key=key; Name=name; Palette=tokens; }
    }
    // Each scene has a complete palette, including controls shown only during editing.
    const string tokens="base text dim mint ink primary onPrimary primaryOver muted panel surface surfaceR chrome field stroke edge accentFill hover mark paper well warning pop";
    static readonly Theme[] themes={
        new Theme("mist","晨雾山川","E9EFF0 22292C 4E5D61 975600 FFFFFF 272928 FFFDF7 414645 747F82 94FFFFFF B8FFFFFF 42F9FDFF B5FAFDFE A9FFFFFF 56657980 E3FFFFFF FFF0D4 EBF1F0 917143 25FFFFFF 11E8F0F3 854200 F2F6F6"),
        new Theme("tide","海岛灯塔","C7F0F2 063F4C 225D6B 007B84 FFFFFF FFDC68 053946 FFE587 E6D79E 8AFFFFFF D9FFFEF7 79F3FFFF BCE9FFFF B8FFFFFE 67438E98 E0FFFFFF D1F4F0 E7F9F9 287783 42FFFFFF 22A9DDE3 854500 F0FAFA"),
        new Theme("sea","深海潜航","06284B F2FDFF C0DBEA 78F3D5 043336 FFCC50 082844 FFDF80 B49A63 6D0C2445 AD07254A 550B2449 A7092041 66102448 678FC1D4 60B5DCEA 8C126064 C02D536A 84D8E9 16082F59 29022C53 FFD187 0E2A47"),
        new Theme("moon","赤月灯影","071226 FFF3DB D2D7E2 FFAA70 431D0D FF804F 281107 FF9B73 AD7864 730F1928 C00B1528 73081121 BC0B1324 8C081322 67DAA383 5EC0A288 A15B322C B1493240 F2A371 190F192C 2D040F20 FFD896 151F30"),
        new Theme("snow","雪夜小镇","172347 F9F7FF D5DFF6 FFDB94 2B2033 FFD18B 26223B FFE2B5 B7917C 75223763 B7152449 5A122345 CC141F42 8A132142 70C5D0F2 7EBECFF9 A75A4553 B8394E76 FFE4B4 19233E69 23142245 FFCC97 1E2F50"),
        new Theme("kiln","陶釉暖夜","23120B FFEED5 E6D1BB 8EE1CB 1D332F F6B548 301B0C FFCE76 BB8953 72271B14 B827180F 63271911 B721130C 8C170E0B 66DA9E6F 61ECAD77 B2235149 B356382C D4A267 16332419 160B0706 F8CC83 2D201B"),
        new Theme("graphite","经典墨色","101215 F0F3F5 ADB8C2 79E5C5 102922 79E5C5 102922 9DEED5 569887 1C2025 191C20 14181C 191C20 111417 394148 30383E 1E3934 292F35 78BAAD 171B1F 0D0F12 F8C17D 1B2025")
    };
    int themeIndex=0, motion=1;
    bool visualReady;
    static SolidColorBrush Paint(string hex)
    {
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+hex));
        b.Freeze();
        return b;
    }
    static string ScenePath(int i) { return Path.Combine(dir,"Scenes",themes[i].Key+".png"); }
    static BitmapSource ReadScene(int i,int size)
    {
        var path=ScenePath(i);
        if (!File.Exists(path)) return null;
        using (var file=File.OpenRead(path))
        {
            var image=new BitmapImage();
            image.BeginInit();
            image.StreamSource=file;
            image.CacheOption=BitmapCacheOption.OnLoad;
            if (size>0) image.DecodePixelWidth=size;
            image.EndInit();
            image.Freeze();
            return image;
        }
    }
    void SetupThemes()
    {
        for(int i=0;i<themes.Length;i++)
        {
            int index=i;
            var t=themes[i];
            var tile=new StackPanel();
            BitmapSource thumb=null;
            try { thumb=ReadScene(i,240); } catch (Exception) {}
            var art=new Border {Height=52,CornerRadius=new CornerRadius(6)};
            art.Background=thumb==null ? (Brush)new LinearGradientBrush(Paint("1E272B").Color,Paint("468577").Color,25)
                : new ImageBrush(thumb){Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Right,AlignmentY=AlignmentY.Center};
            tile.Children.Add(art);
            tile.Children.Add(new TextBlock {Text=t.Name,FontSize=13,Margin=new Thickness(1,5,0,0)});
            var b=new Button {Margin=new Thickness(3),Padding=new Thickness(5),Content=tile,Width=156};
            tile.Width=142;
            AutomationProperties.SetName(b,t.Name);
            b.Click+=delegate {ApplyTheme(index); HideMenus(); Changed();};
            At<Panel>("themeChoices").Children.Add(b);
        }
        B("themeButton").Click+=delegate { ShowMenu(); };
        B("hideThemes").Click+=delegate { HideMenus(); };
        At<Grid>("scrim").MouseDown+=(s,e)=>{ if(e.OriginalSource==s) {HideMenus();e.Handled=true;} };
        win.Deactivated+=delegate {if(!ProOpen) HideMenus(); SetAmbient();};
        win.Activated+=delegate {SetAmbient();};
        win.StateChanged+=delegate {SetAmbient();};
        win.SizeChanged+=delegate {LayoutTheme();};
        win.PreviewKeyDown+=(s,e)=>{
            if(At<Grid>("scrim").Visibility!=Visibility.Visible) return;
            if(e.Key==Key.Escape) { HideMenus(); e.Handled=true; }
            else if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control) e.Handled=true;
        };
        drift.Tick+=MoveScene;
        SetupDial();
        visualReady=true;
        ApplyTheme(themeIndex);
        SetMotion(motion,false);
        WireEffects();
    }

    void LayoutTheme()
    {
        if(!visualReady)return;
        double width=win.ActualWidth>0?win.ActualWidth:win.Width;
        bool visible=At<Image>("preview").Source!=null;
        At<StackPanel>("keyHint").Visibility=width<1080?Visibility.Collapsed:Visibility.Visible;
        L("modelName").Visibility=width<1116 || failed ? Visibility.Collapsed : Visibility.Visible;
        L("state").MaxWidth=failed&&width<1040?72:130;
        L("themeName").Visibility=failed&&width<1040?Visibility.Collapsed:Visibility.Visible;
        double share=themeIndex==6?0:themeIndex==0?.035:themeIndex==3?.185:.136;
        At<Border>("sceneryMargin").Width=Math.Max(0,Math.Min(width*share,width-(visible?965:880)));
        L("info").Visibility=visible && width<1080?Visibility.Collapsed:Visibility.Visible;
        var llmDiv=At<Border>("llmDivider");
        var llmStat=L("llmStatus");
        if(llmDiv!=null && llmStat!=null)
            llmDiv.Visibility=llmStat.Visibility=width<1020?Visibility.Collapsed:Visibility.Visible;
        UpdateDirectorLayout();
    }

    void ApplyTheme(int index)
    {
        themeIndex=index;
        BitmapSource artwork=null;
        try { artwork=ReadScene(index,0); } catch(Exception) {}
        if(artwork==null && index!=6) themeIndex=6;
        var theme=themes[themeIndex];
        string[] names=tokens.Split(' '), palette=theme.Palette.Split(' ');
        for(int i=0;i<names.Length;i++) win.Resources[names[i]]=Paint(palette[i]);
        L("themeName").Text=theme.Name;
        var image=At<Image>("backdrop");
        image.Source=artwork;
        image.Visibility=artwork==null?Visibility.Collapsed:Visibility.Visible;
        At<Border>("gridDots").Visibility=themeIndex==6?Visibility.Visible:Visibility.Collapsed;
        int n=0;
        foreach(Button b in At<Panel>("themeChoices").Children) SelectButton(b,n++==themeIndex);
        n=0;
        foreach(Button b in At<Panel>("sizes").Children) SelectButton(b,n++==ratio);
        SelectButton(B("textMode"),!editing);
        SelectButton(B("editMode"),editing);
        SelectButton(B("before"),showingOriginal);
        SelectButton(B("after"),!showingOriginal);
        for(int i=0;i<2;i++)
        {
            var pick=(Button)((Grid)At<Panel>("slots").Children[i]).Children[0];
            pick.Background=Tone("field"); pick.BorderBrush=Tone("stroke");
            removeButtons[i].Background=Tone("panel");
        }
        UpdateDimensions();
        LayoutTheme();
        DrawScene();
        RefreshDirectorTheme();
        Refresh();
        SetAmbient();
    }

    void ShowMenu()
    {
        if(At<Grid>("zoom").Visibility==Visibility.Visible) Expand(false);
        At<Grid>("scrim").Visibility=Visibility.Visible;
        var card=At<Border>("themes");
        card.Visibility=Visibility.Visible;
        B("hideThemes").Focus();
        ShowPop(card);
        SetAmbient();
    }
    void HideMenus()
    {
        At<Border>("proSheet").Visibility=Visibility.Collapsed;
        At<Grid>("workspace").IsEnabled=!DirectorOpen && At<Grid>("zoom").Visibility!=Visibility.Visible;
        At<Grid>("scrim").Background=Paint("01000000");
        At<Grid>("scrim").Visibility=Visibility.Collapsed;
        At<Border>("themes").Visibility=Visibility.Collapsed;
        SetAmbient();
    }
}
