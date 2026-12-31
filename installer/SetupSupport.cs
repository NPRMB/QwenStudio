// Compiled only into the setup helper. No backend, GPU checks or network calls.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using VB=Microsoft.VisualBasic.FileIO;

internal sealed partial class Desk
{
    internal static int SetupConsent(string home,bool silent)
    {
        if(HasNotice(Path.Combine(home,"Studio"))||HasNotice(dir))return 0;
        if(silent||!ShowNotice(null,4))return 1;
        acceptedThisRun=true;
        return RememberNotice(dir)?0:2;
    }
}
internal static class SetupSupport
{
    const string DataTag="QwenDesk portable engine 3";
    static string Base {get{return AppDomain.CurrentDomain.BaseDirectory;}}
    static bool Mark(string folder,string leaf,string value)
    {
        var f=Path.Combine(folder,leaf);
        return LocalDisks.Ordinary(f)&&File.Exists(f)&&new FileInfo(f).Length<128&&File.ReadAllText(f).Trim()==value;
    }
    static bool Owned(string folder){return Mark(folder,".qwen-data-v3",DataTag);}
    static bool Existing(string home)
    {
        return Mark(Path.Combine(home,"Studio"),".studio-v3","QwenStudio 3") ||
            Owned(Path.Combine(home,"Config")) || Owned(Path.Combine(home,"Workspace")) ||
            Owned(Path.Combine(home,"TextEngine")) ||
            Deploy.IsManaged(Path.Combine(home,"Engine"));
    }
    static string Suggest()
    {
        string sys=Path.GetPathRoot(Environment.SystemDirectory);
        var dirs=new List<DriveInfo>();
        foreach(var d in DriveInfo.GetDrives()){
            try{
                if(d.DriveType!=DriveType.Fixed || !d.IsReady)continue;
                foreach(string n in new[]{"QwenStudioData","QwenStudio"}){
                    var h=Path.Combine(d.Name,n);
                    if(LocalDisks.Ordinary(h)&&Existing(h)&&File.Exists(Path.Combine(h,@"Config\recommended.json")))return h;
                }
                if(d.AvailableFreeSpace>=35000000000L && !d.Name.Equals(sys,StringComparison.OrdinalIgnoreCase))dirs.Add(d);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        var local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QwenStudioData");
        if(Existing(local))return local;
        foreach(var d in dirs.OrderByDescending(d=>Catalog.DiskType(d.Name).Contains("SSD")).ThenByDescending(d=>d.AvailableFreeSpace)){
            var h=Path.Combine(d.Name,"QwenStudio");
            if(!Directory.Exists(h)||Existing(h))return h;
        }
        return local;
    }
    static void Validate(string home)
    {
        if(!LocalDisks.Local(home)||!String.Equals(Path.GetFullPath(home),home,StringComparison.OrdinalIgnoreCase)
           ||new DriveInfo(Path.GetPathRoot(home)).DriveType!=DriveType.Fixed)
            throw new IOException("请选择本机固定磁盘中的独立目录。");
        var plan=new Plan{Home=home};
        var error=Deploy.CheckHome(plan);
        if(error!="")throw new IOException(error);
        if(Directory.Exists(home)){
            if(!LocalDisks.Ordinary(home))throw new IOException("请勿使用链接目录。");
            if(Directory.EnumerateFileSystemEntries(home).Any()&&!Existing(home))
                throw new IOException("请选择空目录或已有千问画室数据目录。请勿覆盖 ComfyUI、模型目录或免安装压缩包的解压目录。");
            foreach(var name in new[]{"Maintenance","Workspace","TextEngine"}){
                var path=Path.Combine(home,name);
                if(!Directory.Exists(path))continue;
                if(!LocalDisks.Ordinary(path))throw new IOException("目录包含链接，请换一个安装位置。");
                if(Directory.EnumerateFileSystemEntries(path).Any()&&
                    !(name=="Maintenance"?Mark(path,".setup-v31","QwenStudio Desktop Setup 3"):Owned(path)))
                    throw new IOException(name+" 已有其他数据，请换一个安装位置。");
                if(name=="Maintenance"&&Directory.GetFileSystemEntries(path).Any(f=>!LocalDisks.Ordinary(f)))
                    throw new IOException("维护目录存在重定向文件。");
            }
            var presets=Path.Combine(home,@"Config\DirectorPresets");
            if(Directory.Exists(presets)&&(!LocalDisks.Ordinary(presets)||Directory.GetFileSystemEntries(presets).Any(f=>!LocalDisks.Ordinary(f))))
                throw new IOException("预设目录存在重定向文件。");
            var studio=Path.Combine(home,"Studio");
            if(Directory.Exists(studio)){
                foreach(string rel in new[]{"Scenes","tools",@"tools\wheels"}){
                    string sub=Path.Combine(studio,rel);
                    if(Directory.Exists(sub)&&(!LocalDisks.Ordinary(sub)||Directory.GetFileSystemEntries(sub).Any(f=>!LocalDisks.Ordinary(f))))
                        throw new IOException("组件目录存在重定向文件。");
                }
            }
        }
    }
    [STAThread] public static int Main(string[] args)
    {
        try{
            if(args.Length==1 && args[0]=="suggest"){
                File.WriteAllText(Path.Combine(Base,"default-path.txt"),Suggest(),new UTF8Encoding(true));return 0;
            }
            if(args.Length==2 && args[0]=="validate"){Validate(args[1]);return 0;}
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            if(args.Length==2&&(args[0]=="notice"||args[0]=="silent-notice"))
                return Desk.SetupConsent(args[1],args[0]=="silent-notice");
            if(args.Length==1 && args[0]=="remove-options"){
                var d=new DirectoryInfo(Base);
                if(d.Parent==null||!d.Name.Equals("Maintenance",StringComparison.OrdinalIgnoreCase)
                    ||!Mark(Base,".setup-v31","QwenStudio Desktop Setup 3"))return 3;
                string home=d.Parent.FullName;
                Validate(home);
                if(!Mark(Path.Combine(home,"Studio"),".setup-v31","QwenStudio Desktop Setup 3"))return 3;
                RemoveOptions(home);return 0;
            }
            return 3;
        }catch(Exception ex){
            if(args.Length>0&&args[0]=="validate"){
                File.WriteAllText(Path.Combine(Base,"path-error.txt"),ex.Message,new UTF8Encoding(true));
            }else if(args.Length>0&&args[0]=="remove-options")
                MessageBox.Show("额外数据清理已跳过或未完成。请保留原目录并检查。 \n"+ex.Message,"千问画室");
            return 2;
        }
    }

    static SolidColorBrush Brush(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}
    static TextBlock Text(string value,double size,string color)
    {
        return new TextBlock{Text=value,FontSize=size,Foreground=Brush(color),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
    }
    static CheckBox Option(StackPanel panel,string label,bool selected,bool available)
    {
        var choice=new CheckBox{Content=label,FontSize=14,IsChecked=available&&selected,IsEnabled=available,
            Foreground=Brush(available?"#E5F0F6":"#8794A8"),Margin=new Thickness(0,6,0,7)};
        panel.Children.Add(choice);return choice;
    }
    static void RemoveOptions(string home)
    {
        var win=new Window{Title="千问画室  ·  卸载选项",Background=Brush("#111C2A"),Width=Math.Min(562,SystemParameters.WorkArea.Width),
            Height=Math.Min(564,SystemParameters.WorkArea.Height),WindowStartupLocation=WindowStartupLocation.CenterScreen,FontFamily=new FontFamily("Microsoft YaHei UI")};
        var panel=new StackPanel{Margin=new Thickness(26)};
        win.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(Text("选择要一起清理的数据",23,"#86E8CA"));
        panel.Children.Add(Text("应用程序将被卸载。关闭此窗口会保留全部数据。外部 ComfyUI、外部文字模型目录和原始下载文件始终保留。",13,"#D2DFED"));
        panel.Children.Add(Text(home,12,"#9BB1C9"));
        string engine=Path.Combine(home,"Engine"),studio=Path.Combine(home,"Studio"),config=Path.Combine(home,"Config");
        string workspace=Path.Combine(home,"Workspace"),cu=Path.Combine(engine,"ComfyUI");
        string textEngineDir=Path.Combine(home,"TextEngine");
        bool managed=Deploy.IsManaged(engine),shared=Owned(workspace),textOwned=Owned(textEngineDir);
        var logs=Option(panel,"运行日志、扫描索引和已结束的临时会话",true,true);
        var prefs=Option(panel,"本机推荐、个人设置（含导演配置与密钥）和声明确认记录（保留自定义预设）",false,true);
        var core=Option(panel,"独立环境中的 Python 和 ComfyUI 核心组件",false,managed);
        var weights=Option(panel,"独立环境中与发行清单一致的模型",false,managed);
        var textEngine=Option(panel,"画室自管目录中的 AI 视觉导演运行组件（TextEngine，不动外部模型）",false,textOwned);
        var pictures=Option(panel,"画室输出目录中的 qwen21 系列 PNG 成图",false,managed||shared);
        panel.Children.Add(Text("附加清理使用 Windows 回收站。请先备份重要图片。无法确认归属的文件、自定义导演预设、外部文字模型目录、参考图和历史备份不会清理。",12,"#F6D794"));
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var skip=new Button{Content="保留所有数据",Padding=new Thickness(12,8,12,8),IsCancel=true};
        var ok=new Button{Content="按选择清理",Padding=new Thickness(17,8,17,8),Background=Brush("#86E8CA"),Margin=new Thickness(12,0,0,0)};
        row.Children.Add(skip);row.Children.Add(ok);panel.Children.Add(row);
        ok.Click+=delegate{
            if(new[]{prefs,core,weights,textEngine,pictures}.Any(c=>c.IsChecked==true)){
                string selected=String.Join("\n",new[]{prefs,core,weights,textEngine,pictures}.Where(c=>c.IsChecked==true).Select(c=>"• "+c.Content));
                if(MessageBox.Show(win,"将清理以下内容，请确认已有备份。\n"+home+"\n\n"+selected,"再次确认",
                    MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            }
            win.DialogResult=true;
        };
        if(win.ShowDialog()!=true)return;
        var paths=new List<string>();
        if(logs.IsChecked==true){
            foreach(string name in new[]{@"runtime\ComfyUI.log",@"runtime\ComfyUI.log.1",@"runtime\llama-server.log",@"runtime\llama-server.log.1","Studio.resources.json","startup-error.log"})
                paths.Add(Path.Combine(studio,name));
            string sessions=Path.Combine(studio,@"runtime\sessions");
            if(LocalDisks.Ordinary(sessions))foreach(var dir in Directory.GetDirectories(sessions)){
                var id=Path.GetFileName(dir);
                if(Regex.IsMatch(id,"^[a-f0-9]{32}$")&&Mark(dir,".qwendesk-owner","QwenDesk temporary session v1 "+id))paths.Add(dir);
            }
            string llmSessions=Path.Combine(studio,@"runtime\llm-sessions");
            if(LocalDisks.Ordinary(llmSessions))foreach(var dir in Directory.GetDirectories(llmSessions)){
                var id=Path.GetFileName(dir);
                if(Regex.IsMatch(id,"^[a-f0-9]{32}$")&&Mark(dir,".qwenllm-owner","QwenDesk llm session v1 "+id))paths.Add(dir);
            }
        }
        if(prefs.IsChecked==true){
            paths.Add(Path.Combine(studio,"Studio.notice"));
            if(Owned(config)){
                foreach(var f in new[]{"settings.json","recommended.json","models.json","environment.json","hardware.json","director.json","director.secret"})
                    paths.Add(Path.Combine(config,f));
            }
        }
        if(managed&&core.IsChecked==true){
            paths.Add(Path.Combine(engine,"python_embeded"));
            foreach(var name in new[]{"alembic_db","api_server","app","blueprints","comfy","comfy_api","comfy_api_nodes","comfy_config",
                "comfy_execution","comfy_extras","middleware","utils","main.py","server.py","folder_paths.py","nodes.py","comfyui_version.py"})
                paths.Add(Path.Combine(cu,name));
        }
        if(managed&&weights.IsChecked==true){
            foreach(var a in Catalog.All.Where(a=>a.Kind=="model"||a.Kind=="encoder"||a.Kind=="vae")){
                var file=StudioSetup.ModelFile(new Plan{Home=home},a);
                if(!LocalDisks.Ordinary(file)||new FileInfo(file).Length!=a.Bytes)continue;
                using(var h=SHA256.Create())using(var f=File.OpenRead(file))
                    if(String.Equals(BitConverter.ToString(h.ComputeHash(f)).Replace("-",""),a.Sha256,StringComparison.OrdinalIgnoreCase))paths.Add(file);
            }
        }
        if(textOwned&&textEngine.IsChecked==true){
            paths.Add(textEngineDir);
        }
        if(pictures.IsChecked==true){
            foreach(var root in new[]{managed?cu:null,shared?workspace:null}){
                if(root==null)continue;
                string output=Path.Combine(root,"output");
                if(LocalDisks.Ordinary(output))paths.AddRange(Directory.GetFiles(output,"*.png").Where(f=>
                    Regex.IsMatch(Path.GetFileName(f),@"^qwen21(_edit)?_[0-9]+_\.png$")));
            }
        }
        foreach(var path in paths){
            var full=Path.GetFullPath(path);
            if(!full.StartsWith(home+"\\",StringComparison.OrdinalIgnoreCase)||!LocalDisks.Ordinary(full))continue;
            if(File.Exists(full))VB.FileSystem.DeleteFile(full,VB.UIOption.OnlyErrorDialogs,VB.RecycleOption.SendToRecycleBin,VB.UICancelOption.ThrowException);
            else if(Directory.Exists(full)&&SafeTree(full))
                VB.FileSystem.DeleteDirectory(full,VB.UIOption.OnlyErrorDialogs,VB.RecycleOption.SendToRecycleBin,VB.UICancelOption.ThrowException);
        }
    }
    static bool SafeTree(string dir)
    {
        foreach(var item in Directory.EnumerateFileSystemEntries(dir)){
            var attributes=File.GetAttributes(item);
            if(!LocalDisks.Normal(attributes))return false;
            if((attributes&FileAttributes.Directory)!=0&&!SafeTree(item))return false;
        }
        return true;
    }
}
