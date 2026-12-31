using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;

internal static class StudioSetup
{
    internal static readonly string AppDir=AppDomain.CurrentDomain.BaseDirectory;
    internal static readonly string Exe=Assembly.GetExecutingAssembly().Location;
    internal static Plan Active;
    internal static string Home {get {return Active.Home;}}
    internal static string Config {get {return Path.Combine(Home,"Config");}}
    internal static string Data {get {return Path.Combine(Home,"Studio");}}
    internal static string MainModel {get{return Catalog.Get(Active.ModelId).FileName;}}
    internal static string TextModel {get{return Catalog.Get(Active.EncoderId).FileName;}}
    internal static int CacheFree {get{return Active.Hardware.RamMB>=46080?5:Active.Hardware.RamMB>=30000?3:2;}}
    internal static string CacheArgs {get{return CacheFree==5?"5 12":CacheFree==3?"3 8":"2.5 6";}}
    internal static bool FastDisk;
    internal static bool SmallGpu { get {return Active.Hardware.VramMB<7680;} }
    internal static int EditLevel {get{return Active.Size<=512 || SmallGpu ? 0 : Active.Size>=1024 && Active.Hardware.VramMB>=15000?2:1;}}
    static readonly HashSet<string> approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    internal static IEnumerable<string> Eligible(string kind)
    {
        return Catalog.All.Where(a=>a.Kind==kind && approved.Contains(a.FileName)).Select(a=>a.FileName);
    }
    static void ApprovedFiles(Plan plan, Saved saved)
    {
        approved.Clear();
        foreach(var a in Catalog.All.Where(x=>x.Kind=="model"||x.Kind=="encoder")){
            if(a.FileName.EndsWith(".gguf")&&!MainModel.EndsWith(".gguf"))continue;
            var f=new FileInfo(ModelFile(plan,a));
            long ticks;
            if(saved.Ticks.TryGetValue(a.Id,out ticks) && f.Exists && f.Length==a.Bytes &&
                f.LastWriteTimeUtc.Ticks==ticks && (f.Attributes&FileAttributes.ReparsePoint)==0)
                approved.Add(a.FileName);
        }
    }
    internal static string PortBase {get{return "http://127.0.0.1:"+Backend.Port+"/api/";}}
    static string Pointer {get{return Path.Combine(AppDir,"Studio.home");}}
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    // The profile is committed last, after a successful native node check.
    public sealed class Saved
    {
        public int Schema=3, Size;
        public string SharedRoot="";
        public Dictionary<string,string> Sources=new Dictionary<string,string>();
        public Dictionary<string,string> Stamps=new Dictionary<string,string>();
        public string ModelId, EncoderId, EngineId, Fingerprint, Revision, Disk;
        public bool Shortcut, TiledVae;
        public int EditSize;
        public string KvDevice, KvPrecision;
        public Dictionary<string,long> Ticks=new Dictionary<string,long>();
    }

    internal static string ModelFile(Plan plan,Asset a)
    {
        if(plan.Shared){
            string file;
            return plan.Sources.TryGetValue(a.Id,out file)?file:Path.Combine(plan.Home,".absent",a.FileName);
        }
        string slot=a.Kind=="model"?"diffusion_models":a.Kind=="encoder"?"text_encoders":"vae";
        return Path.Combine(plan.Engine,"ComfyUI","models",slot,a.FileName);
    }

    internal static void WriteFile(string file,string contents)
    {
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(tmp,contents,Utf8);
        if(File.Exists(file)) File.Replace(tmp,file,null);
        else File.Move(tmp,file);
    }
    static string Json(object x){return new JavaScriptSerializer().Serialize(x);}
    static string Profile(string home){return Path.Combine(home,"Config","recommended.json");}
    static string DefaultDownloads()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    }
    static string DefaultHome()
    {
        string disk=Path.GetPathRoot(AppDir);
        try {
            var volumes=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady&&d.AvailableFreeSpace>30L*1024*1024*1024)
                .OrderByDescending(d=>d.AvailableFreeSpace).ToArray();
            string sys=Path.GetPathRoot(Environment.SystemDirectory);
            var other=volumes.FirstOrDefault(d=>!d.Name.Equals(sys,StringComparison.OrdinalIgnoreCase));
            if(other!=null && (disk.Equals(sys,StringComparison.OrdinalIgnoreCase)||
                !volumes.Any(d=>d.Name.Equals(disk,StringComparison.OrdinalIgnoreCase))))disk=other.Name;
            if(!disk.Equals(sys,StringComparison.OrdinalIgnoreCase))return Path.Combine(disk,"QwenStudioData");
        }catch(IOException){}
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QwenStudioData");
    }
    internal static string TestHomeOverride
    {
        get
        {
            string raw=Environment.GetEnvironmentVariable("QWENSTUDIO_TEST_HOME");
            if(String.IsNullOrWhiteSpace(raw))return null;
            raw=raw.Trim();
            if(!LocalDisks.Local(raw))return null;
            try{
                string full=Path.GetFullPath(raw);
                if(File.Exists(full))return null;
                var drive=new DriveInfo(Path.GetPathRoot(full));
                if(drive.DriveType!=DriveType.Fixed&&drive.DriveType!=DriveType.Removable)return null;
                for(var d=new DirectoryInfo(full);d!=null;d=d.Parent){
                    if(d.Exists&&(d.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                }
                return full;
            }catch(Exception){return null;}
        }
    }
    internal static string MutexName
    {
        get
        {
            string testHome=TestHomeOverride;
            if(testHome==null)return @"Local\QwenStudio3.UI";
            using(var sha=System.Security.Cryptography.SHA256.Create()){
                byte[] hash=sha.ComputeHash(Encoding.UTF8.GetBytes(testHome.ToLowerInvariant()));
                string sha8=BitConverter.ToString(hash,0,4).Replace("-","").ToLowerInvariant();
                return @"Local\QwenStudio3.UI.Test."+sha8;
            }
        }
    }
    internal static bool Installed { get{
        if(TestHomeOverride!=null)return false;
        var dir=new DirectoryInfo(AppDir);
        return dir.Parent!=null && dir.Name.Equals("Studio",StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(AppDir,".setup-v31"));
    }}
    static string Locate(){return KnownHome()??DefaultHome();}
    internal static string KnownHome()
    {
        string testHome=TestHomeOverride;
        if(testHome!=null)return testHome;
        var app = new DirectoryInfo(AppDir);
        if(Installed)return app.Parent.FullName;
        if (app.Name.Equals("Studio",StringComparison.OrdinalIgnoreCase) && app.Parent!=null &&
            File.Exists(Profile(app.Parent.FullName))) return app.Parent.FullName;
        if(File.Exists(Pointer))
        {
            string selected=File.ReadAllText(Pointer).Trim();
            if(Path.IsPathRooted(selected) && !selected.StartsWith(@"\\") && Directory.Exists(selected))return Path.GetFullPath(selected);
        }
        return null;
    }
    static Saved ReadProfile(string home)
    {
        var info=new FileInfo(Profile(home));
        if(!info.Exists || info.Length>65536)return null;
        return new JavaScriptSerializer().Deserialize<Saved>(File.ReadAllText(info.FullName));
    }

    public static bool Ready(Plan p,Saved saved,out string why)
    {
        why="";
        if(!Installed && File.Exists(Path.Combine(p.Home,@"Studio\.setup-v31")))why="此数据目录已由安装版管理。请从开始菜单打开，或为免安装版另选空目录。";
        else if (saved==null || saved.Schema!=3 || saved.Revision!=Catalog.Revision)why="需要检查安装清单";
        else if (!p.Hardware.Supported || p.Hardware.Fingerprint!=saved.Fingerprint)why="硬件或驱动环境已改变";
        else if (!Catalog.Compatible(p.Hardware,p.EngineId))why="当前驱动不再支持已保存的运行包，已重新选择兼容方案。";
        else if (!Deploy.Healthy(p) || !Directory.Exists(p.Runtime) || !File.Exists(Path.Combine(p.Runtime,@"python_embeded\python.exe")) ||
            !File.Exists(Path.Combine(p.Runtime,@"ComfyUI\main.py")))why="便携运行环境不完整";
        else if(saved.Size!=512&&saved.Size!=768&&saved.Size!=1024&&saved.Size!=1536&&saved.Size!=2048)why="推荐尺寸记录异常";
        if(why.Length!=0)return false;
        foreach(Asset a in Catalog.Required(p)){
            if(a.Kind=="engine")continue;
            if(a.Kind=="plugin"){
                if(!File.Exists(Path.Combine(p.Runtime,@"ComfyUI\custom_nodes\ComfyUI-GGUF\__init__.py")))why="GGUF 节点缺失";
            }else{
                var file=new FileInfo(ModelFile(p,a));
                long stamp;
                if(!file.Exists||file.Length!=a.Bytes|| (p.Shared && !Deploy.VerifyStamp(saved,a,file.FullName))||!saved.Ticks.TryGetValue(a.Id,out stamp)||file.LastWriteTimeUtc.Ticks!=stamp)
                    why="模型文件缺失或已更改，需要重新校验";
            }
            if(why.Length>0)return false;
        }
        return true;
    }
    public static bool Start(bool manual)
    {
        Rig[] all=Catalog.Devices();
        string home=Locate();
        Saved saved=null;
        string reason="";
        try {saved=ReadProfile(home);} catch(Exception) {reason="配置文件读取失败，请重新验证。";}
        var rig=all.FirstOrDefault(x=>x.Supported&&saved!=null&&x.Fingerprint==saved.Fingerprint)??all[0];
        Plan p=Catalog.Recommend(rig);
        p.Home=home;p.Downloads=DefaultDownloads();
        if(saved!=null && saved.Fingerprint==rig.Fingerprint){
            try{
                p.ModelId=saved.ModelId;p.EncoderId=saved.EncoderId;p.EngineId=saved.EngineId;
                Catalog.Required(p);
                p.Size=saved.Size;p.Shortcut=saved.Shortcut;
                p.SharedRoot=saved.SharedRoot??"";
                p.Sources=saved.Sources??new Dictionary<string,string>();
                if(p.Shared && LocalDisks.Ordinary(p.SharedRoot))p.ImportFrom=p.SharedRoot;
                if(Ready(p,saved,out reason)&&!manual){
                    Active=p;FastDisk=saved.Disk!=null&&saved.Disk.IndexOf("NVMe",StringComparison.OrdinalIgnoreCase)>=0;
                    ApprovedFiles(p,saved);
                    if(Installed)TidyShortcuts(Exe);
                    return true;
                }
                if(!new[]{512,768,1024,1536,2048}.Contains(p.Size))p.Size=Catalog.Recommend(rig).Size;
            }catch(Exception){
                p=Catalog.Recommend(rig);p.Home=home;p.Downloads=DefaultDownloads();
                reason="原来的文件清单不完整，请重新选择。";
            }
        }else if(saved!=null)reason="显卡或内存发生变化，请重新检查配置。";
        if(!manual && reason.Length!=0)MessageBox.Show(reason,"千问画室 · 环境检查",MessageBoxButton.OK,MessageBoxImage.Information);
        p.SharedRoot="";p.Sources.Clear();
        if(!Catalog.Compatible(rig,p.EngineId))p.EngineId=Catalog.Recommend(rig).EngineId;
        p.Calibrate=true;
        Active=p;
        return Wizard.Run(p);
    }

    public static BenchResult ValidateAndSave(Plan p, Action<string,int> progress, CancellationToken token)
    {
        if(!p.Hardware.Supported)throw new InvalidOperationException(p.Hardware.Warning);
        Catalog.RequireCompatible(p);
        Active=p;
        var assets=Catalog.Required(p);
        var disk=Catalog.DiskType(p.Home)??"";
        FastDisk=disk.IndexOf("NVMe",StringComparison.OrdinalIgnoreCase)>=0;
        Directory.CreateDirectory(Config);
        string logs=Path.Combine(Data,"runtime","ComfyUI.log");
        var result=Calibration.Run(p,logs,progress,token);
        token.ThrowIfCancellationRequested();
        p.Size=result.Size;
        progress("保存通过检查的本机推荐方案",96);
        var store=new Saved {SharedRoot=p.SharedRoot,Sources=p.Sources,Size=p.Size,ModelId=p.ModelId,EncoderId=p.EncoderId,EngineId=p.EngineId,
            Revision=Catalog.Revision,Shortcut=p.Shortcut,Disk=disk,Fingerprint=p.Hardware.Fingerprint,
            TiledVae=SmallGpu,EditSize=new[]{512,768,1024}[EditLevel],KvDevice=SmallGpu?"cpu":"auto",KvPrecision="default"};
        try{
            Saved old=ReadProfile(p.Home);
            if(!p.Shared && old!=null && String.IsNullOrEmpty(old.SharedRoot) && old.Revision==Catalog.Revision && old.Fingerprint==p.Hardware.Fingerprint && old.Ticks!=null)
                store.Ticks=old.Ticks;
        }catch(Exception){ /* A missing or unreadable profile will be rebuilt. */ }
        foreach(var a in assets.Where(x=>x.Kind!="plugin"&&x.Kind!="engine"))
        {
            var f=new FileInfo(ModelFile(p,a));
            if(!f.Exists||f.Length!=a.Bytes)throw new IOException("未找到已校验的文件 "+a.FileName);
            store.Ticks[a.Id]=f.LastWriteTimeUtc.Ticks;
            if(p.Shared)store.Stamps[a.Id]=ResourceIndex.Stamp(f.FullName);
        }
        string installed=InstallLauncher(p.Home);
        WriteFile(Path.Combine(Config,"hardware.json"),Json(p.Hardware));
        WriteFile(Path.Combine(Config,"environment.json"),Json(new {
            mode=p.Shared?"shared":"private",runtime=p.Runtime,version=Catalog.ComfyVersion, environment=Catalog.PythonLabel(p.EngineId),disk=disk,
            ramCache=CacheArgs, calibration=result, verified=DateTime.UtcNow.ToString("o") }));
        WriteFile(Path.Combine(Config,"models.json"),Json(assets.Select(a=>new{a.Id,a.Kind,a.FileName,a.Bytes,a.Sha256,a.Url})));
        WriteFile(Profile(p.Home),Json(store));
        Desk.RememberNotice(Path.GetDirectoryName(installed));
        ApprovedFiles(p,store);
        bool testIsolated=TestHomeOverride!=null;
        if(!testIsolated && !Same(installed,Exe)){
            try {WriteFile(Pointer,p.Home);}
            catch(Exception){ result.Summary+="\n请使用安装目录中的 Studio\\QwenDesk.exe 启动。"; }
        }
        if(!testIsolated && p.Shortcut && !Installed){
            try {CreateShortcut(installed);}
            catch(Exception){result.Summary+="\n桌面快捷方式创建失败，可直接打开 "+installed;}
        }
        progress("配置完成",100);
        return result;
    }

    static bool Same(string a,string b){return string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);}
    static string InstallLauncher(string home)
    {
        string folder=Path.Combine(home,"Studio");
        string installed=Path.Combine(folder,"QwenDesk.exe");
        if(Same(installed,Exe))return Exe;
        if(File.Exists(Path.Combine(folder,".setup-v31")))
            throw new IOException("该目录由安装版管理。请使用已安装的程序或选择其他目录。");
        if (File.Exists(installed)&& !File.Exists(Path.Combine(folder,".studio-v3")))throw new IOException("Studio 目录内已有其他程序，请选择新目录。");
        Directory.CreateDirectory(folder);
        var names=new List<string>{"QwenDesk.ico",@"tools\7zr.exe","README.txt","NOTICE.txt","LICENSE.txt"};
        foreach (string key in new[]{"mist","tide","sea","moon","snow","kiln"})names.Add(@"Scenes\"+key+".png");
        names.Add(@"tools\wheels\gguf-0.19.0-py3-none-any.whl");
        names.Add(@"tools\wheels\protobuf-7.37.1-cp310-abi3-win_amd64.whl");
        names.Add("QwenDesk.exe");
        foreach (var name in names)
        {
            string from=Path.Combine(AppDir,name),to=Path.Combine(folder,name);
            if(name.EndsWith(".txt")&&!File.Exists(from))continue;
            if(name=="QwenDesk.exe")from=Exe;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if(File.Exists(to)) {
                string tmp=to+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.Copy(from,tmp);
                File.Replace(tmp,to,null);
            }else File.Copy(from,to);
        }
        WriteFile(Path.Combine(folder,".studio-v3"),"QwenStudio 3");
        return installed;
    }
    static void CreateShortcut(string installed)
    {
        string name=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"千问画室.lnk");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link=shell.CreateShortcut(name);
        if(File.Exists(name) && !Same(link.TargetPath,installed)) {
            name=Path.Combine(Path.GetDirectoryName(name),"千问画室 ("+Active.Hardware.Fingerprint.Substring(0,8)+").lnk");
            link=shell.CreateShortcut(name);
            if(File.Exists(name)&&!Same(link.TargetPath,installed))throw new IOException();
        }
        link.TargetPath=installed;
        link.WorkingDirectory=Path.GetDirectoryName(installed);
        link.IconLocation=Path.Combine(Path.GetDirectoryName(installed),"QwenDesk.ico")+",0";
        link.Description="千问画室 无审查版 · 本地生成与图片编辑";
        link.Save();
        TidyShortcuts(installed);
    }
    // Remove versioned desktop icons left by earlier releases, only when they open this
    // same installation and an unversioned icon for it is already present.
    static void TidyShortcuts(string installed)
    {
        try{
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var old=Directory.GetFiles(desktop,"千问画室 V*.lnk").Where(f=>System.Text.RegularExpressions.Regex.IsMatch(
                Path.GetFileName(f),@"^千问画室 V\d+(\.\d+)*( \([^)]*\))?\.lnk$")).ToArray();
            if(old.Length==0)return;
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            bool current=false;
            foreach(string file in new[]{"千问画室.lnk","千问画室 ("+Active.Hardware.Fingerprint.Substring(0,8)+").lnk"}){
                string path=Path.Combine(desktop,file);
                if(!File.Exists(path))continue;
                string target=(string)shell.CreateShortcut(path).TargetPath;
                if(!String.IsNullOrEmpty(target)&&Same(target,installed))current=true;
            }
            if(!current)return;
            foreach(string file in old){
                string target=(string)shell.CreateShortcut(file).TargetPath;
                if(!String.IsNullOrEmpty(target)&&Same(target,installed))File.Delete(file);
            }
        }catch(Exception ex){Debug.WriteLine(ex.Message);}
    }
}

