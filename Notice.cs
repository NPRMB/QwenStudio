using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

internal sealed partial class Desk
{
    // A local reminder, not identity verification. Bump for substantive text changes.
    const string NoticeRevision="1.1";
    const string NoticeFile="Studio.notice";
    static bool acceptedThisRun;
    static readonly string[,] clauses={
        {"内容与判断","模型可能生成令人不适、失实或带有偏见的画面。请自行核对内容，分享前判断受众是否适合，避免将合成内容冒充真实记录。"},
        {"合法使用","请遵守所在地法律和平台规则。禁止制作或传播涉及未成年人性剥削、未经同意的私密影像、诈骗、恶意冒充或其他违法侵权内容。"},
        {"肖像与作品","请确保有权使用参考图片、肖像和其他素材。生成或编辑他人形象时，请尊重其隐私、名誉和授权范围。"},
        {"本地与隐私","画室默认在本机推理，不主动上传提示词、参考图或成图。配置时可能搜索本地固定盘。PNG 可能含提示词和工作流，分享前请检查。仅运行可信的第三方环境和插件。"},
        {"模型与许可","画室代码的 MIT 许可不包括模型权重。所选模型按 Qwen Research License 用于非商业研究与评估，商业使用须另获授权。其他组件见 NOTICE.txt。"},
        {"运行风险与责任","生成时可能出现高显存占用、卡顿或程序异常，请先保存重要工作。请对自己的使用和传播行为负责。本说明不排除法律规定不得免除的责任。"}
    };

    static string NoticeKey()
    {
        using(var user=WindowsIdentity.GetCurrent())
        using(var hash=SHA256.Create()){
            string value="QwenStudio|"+NoticeRevision+"|"+Environment.MachineName+"|"+user.User.Value;
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
    }
    static bool HasNotice(string folder)
    {
        try{
            var path=Path.Combine(folder,NoticeFile);
            return LocalDisks.Ordinary(path)&&new FileInfo(path).Length<128&&File.ReadAllText(path)==NoticeKey();
        }catch(Exception){return false;}
    }
    internal static bool RememberNotice(string folder)
    {
        if(!acceptedThisRun)return false;
        try{
            string testHome=StudioSetup.TestHomeOverride;
            if(testHome!=null){
                string expected=Path.GetFullPath(Path.Combine(testHome,"Studio")).TrimEnd('\\','/');
                string actual=Path.GetFullPath(folder).TrimEnd('\\','/');
                if(!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))return false;
            }
            if(HasNotice(folder))return true;
            string file=Path.Combine(folder,NoticeFile);
            if(!LocalDisks.Ordinary(folder)||(File.Exists(file)&&!LocalDisks.Ordinary(file)))return false;
            StudioSetup.WriteFile(file,NoticeKey());
            return true;
        }catch(Exception){return false;}
    }
    static int SavedThemeIndex(string home)
    {
        int index=4;
        try{
            if(home!=null){
                string file=Path.Combine(home,@"Config\settings.json");
                if(LocalDisks.Ordinary(file)&&new FileInfo(file).Length<65536){
                    var prefs=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(File.ReadAllText(file));
                    object key;
                    if(prefs!=null&&prefs.TryGetValue("theme",out key))
                        for(int i=0;i<themes.Length;i++)if(themes[i].Key==key as string)index=i;
                }
            }
        }catch(Exception){/* use the default cover */}
        return index;
    }
    internal static bool FirstNotice()
    {
        string testHome=StudioSetup.TestHomeOverride;
        if(testHome!=null){
            string testStudio=Path.Combine(testHome,"Studio");
            if(HasNotice(testStudio)){
                acceptedThisRun=true;
                return true;
            }
            if(!ShowNotice(null,SavedThemeIndex(testHome)))return false;
            acceptedThisRun=true;
            try{Directory.CreateDirectory(testStudio);}catch(Exception){}
            if(!RememberNotice(testStudio))
                MessageBox.Show("当前测试目录无法保存确认记录。本次可继续，重新启动时可能需要再次确认。","千问画室");
            return true;
        }
        var app=StudioSetup.AppDir;
        var home=StudioSetup.KnownHome();
        if(HasNotice(app)||(home!=null&&HasNotice(Path.Combine(home,"Studio")))){
            acceptedThisRun=true;
            return true;
        }
        int index=SavedThemeIndex(home);
        if(!ShowNotice(null,index))return false;
        acceptedThisRun=true;
        if(!RememberNotice(app))
            MessageBox.Show("当前启动目录无法保存确认记录。本次可继续，重新启动时可能需要再次确认。","千问画室");
        return true;
    }
    static bool ShowNotice(Window owner,int index)
    {
        Window dialog;
        using(var stream=Resource("Notice.xaml"))
            dialog=(Window)System.Windows.Markup.XamlReader.Load(stream);
        string[] keys=tokens.Split(' '),colors=themes[index].Palette.Split(' ');
        for(int i=0;i<keys.Length;i++)dialog.Resources[keys[i]]=Paint(colors[i]);
        if(owner!=null){
            dialog.Owner=owner;
            dialog.WindowStartupLocation=WindowStartupLocation.CenterOwner;
            dialog.ShowInTaskbar=false;
        }
        var area=SystemParameters.WorkArea;
        dialog.Width=Math.Min(dialog.Width,area.Width);
        dialog.Height=Math.Min(dialog.Height,area.Height);
        try{
            var image=ReadScene(index,900);
            if(image!=null)((Border)dialog.FindName("scene")).Background=new ImageBrush(image){Stretch=Stretch.UniformToFill};
        }catch(Exception){/* Solid header works without external artwork. */}
        ((Grid)dialog.FindName("drag")).MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
            if(e.LeftButton==MouseButtonState.Pressed)dialog.DragMove();
        };
        var entries=(StackPanel)dialog.FindName("clauses");
        for(int i=0;i<clauses.GetLength(0);i++){
            var heading=new TextBlock{Text=(i+1).ToString("00")+"    "+clauses[i,0],FontWeight=FontWeights.Bold,
                Margin=new Thickness(0,13,0,3)};
            heading.SetResourceReference(TextBlock.ForegroundProperty,"mint");
            entries.Children.Add(heading);
            entries.Children.Add(new TextBlock{Text=clauses[i,1],TextWrapping=TextWrapping.Wrap,LineHeight=21,FontSize=13});
        }
        var check=(CheckBox)dialog.FindName("accept");
        var yes=(Button)dialog.FindName("go");
        var no=(Button)dialog.FindName("leave");
        ((TextBlock)dialog.FindName("revision")).Text="声明 v"+NoticeRevision+"   ·   本机记录";
        no.Click+=delegate{dialog.DialogResult=false;};
        dialog.PreviewKeyDown+=(sender,e)=>{if(e.Key==Key.Escape){e.Handled=true;dialog.DialogResult=false;}};
        if(owner!=null){
            yes.Visibility=check.Visibility=Visibility.Collapsed;
            no.Content="返回画室";
        }else{
            check.Checked+=delegate{yes.IsEnabled=true;};
            check.Unchecked+=delegate{yes.IsEnabled=false;};
            yes.Click+=delegate{if(check.IsChecked==true)dialog.DialogResult=true;};
        }
        return dialog.ShowDialog()==true;
    }
    void ReviewNotice()
    {
        HideMenus();
        ShowNotice(win,themeIndex);
    }
}
