using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Only Engine under a user-selected private home is managed. An imported
// installation is never a deployment target. Shared mode launches a trusted interpreter with private data paths.
internal static partial class Deploy
{
    const string Marker=".qwen-engine";
    const string Owner="QwenDesk portable engine 3";
    const string DataOwner=".qwen-data-v3";
    const string Node=@"ComfyUI\custom_nodes\ComfyUI-GGUF";
    const string Site=@"python_embeded\Lib\site-packages";
    static readonly string Tools=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools");
    static readonly Dictionary<string,string> cache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string,string> nodeFiles=new Dictionary<string,string>{
        {"__init__.py","7ba473d8254a2867534565bb0b2ae194f1c55d5c2c00e30b6dbaf76be7d7a6b7"},
        {"dequant.py","bb2c7afa93add85589e24c9767a57e9b622f0084a02cc947de6c57c876bcf8ca"},
        {"loader.py","b66b5f39a656b1ada80cc452e18cf1e71323cd52b1a61b6852cf90dbf4842345"},
        {"nodes.py","d7094657ac6b2f85235e2c5d54ce8e54737357f911f921fe7dc17a89d543e472"},
        {"ops.py","e8d8e964305edb03e87fbfd4247e987a8ed8b49ff1d41a91a4266a384fd784b9"}};
    static readonly Dictionary<string,string> wheels=new Dictionary<string,string>{
        {"gguf-0.19.0-py3-none-any.whl","70bcd10edfe697fb2dad6e40af2234b9d8ece9a41a99761405121ebda1c3c1cd"},
        {"protobuf-7.37.1-cp310-abi3-win_amd64.whl","95e9203bdda228df098d4edee78602d00d31939189cddebd488e2c3990834cc8"}};
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string newFile,string existingFile,IntPtr reserved);

    static string Full(string path){return Path.GetFullPath(path).TrimEnd('\\','/');}
    static bool Same(string a,string b){return string.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase);}
    static bool Inside(string path,string root){return Full(path).StartsWith(Full(root)+"\\",StringComparison.OrdinalIgnoreCase);}
    static bool Link(string path){return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
    static void NoLinks(string path)
    {
        for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
            if(d.Exists && Link(d.FullName))throw new IOException("安装位置包含目录链接，请选择普通目录："+d.FullName);
    }
    static bool PlainFile(string file){return File.Exists(file) && !Link(file);}
    static bool Marked(string path,string value)
    {
        return PlainFile(path)&&new FileInfo(path).Length<128&&File.ReadAllText(path).Trim()==value;
    }
    static void CheckPrivate(Plan p,string name)
    {
        string folder=Path.Combine(p.Home,name);
        NoLinks(folder);
        if(File.Exists(folder))throw new IOException(name+" 被文件占用，请选择其他目录。");
        if(!Directory.Exists(folder))return;
        var entries=Directory.GetFileSystemEntries(folder);
        if(entries.Length==0)return;
        if(entries.Any(Link))throw new IOException(name+" 包含重定向路径，请选择普通目录。");
        bool preSetupStudio=false;
        if(name=="Studio"){
            bool allAllowed=true;
            bool hasRuntime=false;
            foreach(string entry in entries){
                string leaf=Path.GetFileName(entry);
                if(leaf=="Studio.notice"){
                    if(!PlainFile(entry)||new FileInfo(entry).Length>=128){allAllowed=false;break;}
                }else if(leaf=="runtime"&&Directory.Exists(entry)&&IsManaged(p.Engine)){
                    hasRuntime=true;
                }else{
                    allAllowed=false;break;
                }
            }
            if(allAllowed&&hasRuntime){
                var runtime=Path.Combine(folder,"runtime");
                allAllowed=Directory.GetFileSystemEntries(runtime).All(x=>!Link(x)&&new[]{
                    "ComfyUI.log","ComfyUI.log.1","sessions","temp","references.list",
                    "llama-server.log","llama-server.log.1","llm-sessions"}.Contains(Path.GetFileName(x)));
            }
            preSetupStudio=allAllowed;
        }
        bool known=Marked(Path.Combine(folder,DataOwner),Owner) ||
            (name=="Studio"&&Marked(Path.Combine(folder,".studio-v3"),"QwenStudio 3"));
        // Compatibility with an already configured private home created before
        // ownership markers were added to the Config directory.
        if(name=="Config" && IsManaged(p.Engine) &&
            Marked(Path.Combine(p.Home,@"Studio\.studio-v3"),"QwenStudio 3") &&
            PlainFile(Path.Combine(folder,"recommended.json")) &&
            entries.All(x=>new[]{"hardware.json","models.json","environment.json","recommended.json",
                "settings.json","director.json","director.secret","DirectorPresets","VerifiedFiles"}.Contains(Path.GetFileName(x))))known=true;
        if(!known&&!preSetupStudio)throw new IOException(name+" 已有其他内容，无法确认属于画室。请选择独立空目录。");
        if(name=="Studio"){
            foreach(string rel in new[]{@"tools\wheels","Scenes",@"runtime\sessions",@"runtime\temp",@"runtime\llm-sessions"}){
                string sub=Path.Combine(folder,rel);
                NoLinks(sub);
                if(Directory.Exists(sub)&&Directory.EnumerateFileSystemEntries(sub).Any(Link))
                    throw new IOException("画室数据目录内包含链接："+sub);
            }
        }
        if(name=="Config"){
            string presets=Path.Combine(folder,"DirectorPresets");
            NoLinks(presets);
            if(Directory.Exists(presets)&&Directory.EnumerateFileSystemEntries(presets).Any(Link))
                throw new IOException("画室预设目录内包含链接："+presets);
        }
        if(name=="TextEngine"){
            foreach(string rel in new[]{"runtime",@"runtime\cuda",@"runtime\vulkan",@"runtime\cpu"}){
                string sub=Path.Combine(folder,rel);
                NoLinks(sub);
                if(Directory.Exists(sub)&&Directory.EnumerateFileSystemEntries(sub).Any(Link))
                    throw new IOException("文字助手运行目录内包含链接："+sub);
            }
        }
    }
    static void ClaimPrivate(Plan p,string name)
    {
        CheckPrivate(p,name);
        string folder=Path.Combine(p.Home,name);
        Directory.CreateDirectory(folder);
        string marker=Path.Combine(folder,DataOwner);
        if(!Marked(marker,Owner)){
            using(var s=new StreamWriter(new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                s.Write(Owner);
        }
    }
    static string Existing(Plan p)
    {
        if(String.IsNullOrWhiteSpace(p.ImportFrom))return null;
        var src=Full(p.ImportFrom);
        if(Path.GetFileName(src).Equals("ComfyUI",StringComparison.OrdinalIgnoreCase)&&File.Exists(Path.Combine(src,"main.py")))src=Path.GetDirectoryName(src);
        if(Directory.Exists(Path.Combine(src,@"Engine\ComfyUI")))src=Path.Combine(src,"Engine");
        return src;
    }
    public static bool IsManaged(string path)
    {
        try{
            string marker=Path.Combine(path,Marker);
            if(!Directory.Exists(path)||Link(path)||!PlainFile(marker)||new FileInfo(marker).Length>256)return false;
            var lines=File.ReadAllLines(marker);
            return lines.Length==2 && lines[1]==Owner && (lines[0]=="cu126"||lines[0]=="cu130");
        }catch{return false;}
    }
    public static string CheckHome(Plan p)
    {
        try{
            if(String.IsNullOrWhiteSpace(p.Home)||!Path.IsPathRooted(p.Home))return "请选择独立的安装目录。";
            string home=Full(p.Home);
            if(home.Length<4||home[1]!=':'||home[2]!='\\'||File.Exists(home))return "请选择本机磁盘下独立的文件夹。";
            if(home.Length>108)return "路径过长，建议选择较短的目录，如 D:\\QwenStudio。";
            NoLinks(p.Engine);
            CheckPrivate(p,"Studio");CheckPrivate(p,"Config");CheckPrivate(p,"TextEngine");
            string source=Existing(p);
            if(source!=null && (Same(home,source)||Inside(home,source)||Same(p.Engine,source)||Inside(source,p.Engine)))
                return "请为副本选择不同于原环境的独立目录。";
            for(var d=new DirectoryInfo(home);d!=null;d=d.Parent)
                if(Directory.Exists(Path.Combine(d.FullName,"python_embeded"))||File.Exists(Path.Combine(d.FullName,"comfyui_version.py")))
                    return "安装目录不能位于现有 ComfyUI 里，请另选目录。";
            if(File.Exists(p.Engine)||(Directory.Exists(p.Engine)&&!IsManaged(p.Engine) && Directory.EnumerateFileSystemEntries(p.Engine).Any()))
                return "此目录的 Engine 并非画室管理，不能覆盖。请选择空目录。";
            foreach(var dir in new[]{@"ComfyUI\input",@"ComfyUI\output",@"ComfyUI\user",@"ComfyUI\models\diffusion_models",
                @"ComfyUI\models\text_encoders",@"ComfyUI\models\vae",Node,Site})NoLinks(Path.Combine(p.Engine,dir));
            return "";
        }catch(Exception e){return e.Message;}
    }
    static bool EngineOk(string root,string id,bool staging=false)
    {
        try{
            if(root==null||!Directory.Exists(root)||Link(root))return false;
            string py=id=="cu126"?"312":"313";
            var version=Path.Combine(root,@"ComfyUI\comfyui_version.py");
            var files=new[]{@"python_embeded\python.exe",@"python_embeded\python"+py+".dll",
                @"ComfyUI\main.py",@"ComfyUI\server.py",@"ComfyUI\comfy_extras\nodes_qwen.py",
                Site+@"\torch\lib\torch_cuda.dll",Site+@"\torch-2.14.1+"+id+@".dist-info\METADATA"};
            foreach(var file in files){
                var path=Path.Combine(root,file);
                if(!LocalDisks.Ordinary(path,staging)||!PlainFile(path)||new FileInfo(path).Length==0)return false;
            }
            return LocalDisks.Ordinary(version,staging)&&PlainFile(version)&&new FileInfo(version).Length<=65536&&
                File.ReadAllText(version).Contains("\""+Catalog.ComfyVersion+"\"");
        }catch{return false;}
    }
    static bool Deps(string root)
    {
        return PlainFile(Path.Combine(root,Site,@"gguf\__init__.py")) &&
            PlainFile(Path.Combine(root,Site,@"gguf-0.19.0.dist-info\METADATA")) &&
            PlainFile(Path.Combine(root,Site,@"google\protobuf\__init__.py"));
    }
    static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
    static bool ValidNode(string path)
    {
        try{
            if(!Directory.Exists(path)||Link(path))return false;
            using(var sha=new SHA256Cng()){
                foreach(var pair in nodeFiles){
                    string f=Path.Combine(path,pair.Key);
                    if(!PlainFile(f)||new FileInfo(f).Length>100000)return false;
                    string normalized=File.ReadAllText(f).Replace("\r\n","\n");
                    if(Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized)))!=pair.Value)return false;
                }
            }
            return true;
        }catch{return false;}
    }
    static string ModelPath(string engine,Asset a)
    {
        string slot=a.Kind=="model"?"diffusion_models":a.Kind=="encoder"?"text_encoders":"vae";
        return Path.Combine(engine,@"ComfyUI\models",slot,a.FileName);
    }
    public static bool Healthy(Plan p)
    {
        try{
            if(p.Shared)return SharedHealthy(p);
        if(CheckHome(p)!=""||!IsManaged(p.Engine)||File.ReadAllLines(Path.Combine(p.Engine,Marker))[0]!=p.EngineId||!EngineOk(p.Engine,p.EngineId))return false;
            foreach(var a in Catalog.Required(p)){
                if(a.Kind=="engine") continue;
                if(a.Kind=="plugin"){if(!ValidNode(Path.Combine(p.Engine,Node))||!Deps(p.Engine))return false;}
                else if(!PlainFile(ModelPath(p.Engine,a))||new FileInfo(ModelPath(p.Engine,a)).Length!=a.Bytes)return false;
            }
            return true;
        }catch{return false;}
    }
    static string Hash(string file,Action<string,int> progress,CancellationToken token)
    {
        var info=new FileInfo(file);
        string digest,key;
        using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
        using(var sha=new SHA256Cng()){
            string stamp=ResourceIndex.Stamp(f);
            key=stamp==""?null:info.FullName+"|"+stamp;
            if(key!=null)lock(cache)if(cache.TryGetValue(key,out digest))return digest;
            var buffer=new byte[2*1024*1024];
            int n,previous=-1;
            while((n=f.Read(buffer,0,buffer.Length))!=0){
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer,0,n,null,0);
                int pct=(int)(100*f.Position/Math.Max(1,f.Length));
                if(pct!=previous && progress!=null){progress("校验 "+info.Name,pct);previous=pct;}
            }
            sha.TransformFinalBlock(buffer,0,0);
            digest=Hex(sha.Hash);
        }
        if(key!=null)lock(cache){if(cache.Count>=256)cache.Clear();cache[key]=digest;}
        return digest;
    }
    static bool Match(Asset a,string f,Action<string,int> progress,CancellationToken token)
    {
        return PlainFile(f)&&new FileInfo(f).Length==a.Bytes && string.Equals(a.Sha256,Hash(f,progress,token),StringComparison.OrdinalIgnoreCase);
    }
    // Explicit-source only. Command-line tests must never silently install
    // a runtime discovered elsewhere on the machine.
    public static Item[] Scan(Plan plan,Action<string,int> progress,CancellationToken token)
    {
        return new Discovery(plan,progress,token).Explicit();
    }
    static void Run(string exe,string args,string cwd,string tmp,CancellationToken token)
    {
        var start=new ProcessStartInfo(exe,args){WorkingDirectory=cwd,CreateNoWindow=true,UseShellExecute=false,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        start.EnvironmentVariables["TEMP"]=start.EnvironmentVariables["TMP"]=tmp;
        start.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        start.EnvironmentVariables["PIP_CONFIG_FILE"]="NUL";
        start.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"]="1";
        using(var process=Process.Start(start)){
            var stdout=process.StandardOutput.ReadToEndAsync();
            var stderr=process.StandardError.ReadToEndAsync();
            while(!process.WaitForExit(250)){
                if(token.IsCancellationRequested){
                    try{process.Kill();process.WaitForExit(5000);}catch(InvalidOperationException){}
                    token.ThrowIfCancellationRequested();
                }
            }
            string details=(stderr.Result+"\n"+stdout.Result).Trim();
            if(process.ExitCode!=0)throw new IOException(Path.GetFileName(exe)+" 返回 "+process.ExitCode+"。"+details.Substring(0,Math.Min(650,details.Length)));
        }
    }
    static string Quote(string s){return "\""+s+"\"";}
    static void RequireTool(string path,string hash,CancellationToken token)
    {
        if(!PlainFile(path)||Hash(path,null,token)!=hash)throw new IOException("工具缺失或校验失败，请重新完整解压画室："+Path.GetFileName(path));
    }
    static void CopyContent(string from,string to,CancellationToken token, bool top=false)
    {
        if(Link(from))throw new IOException("原环境包含链接，建议使用正式压缩包："+from);
        Directory.CreateDirectory(to);
        foreach(var file in Directory.EnumerateFiles(from)){
            token.ThrowIfCancellationRequested();
            string name=Path.GetFileName(file);
            if(Link(file)||name.EndsWith(".pyc")||name.EndsWith(".log"))continue;
            if(top&&!(name.EndsWith(".py")||name=="alembic.ini"||name=="LICENSE"||name=="requirements.txt"||name=="pyproject.toml"))continue;
            File.Copy(file,Path.Combine(to,name));
        }
        foreach(var folder in Directory.EnumerateDirectories(from)){
            var name=Path.GetFileName(folder);
            if(name=="__pycache__"||name==".git"||name==".cache"||name==".venv")continue;
            if(top && !new[]{"alembic_db","api_server","app","blueprints","comfy","comfy_api","comfy_api_nodes","comfy_config","comfy_execution","comfy_extras","middleware","utils"}.Contains(name))continue;
            CopyContent(folder,Path.Combine(to,name),token);
        }
    }
    static void NodeInstall(Item plugin,string stage,string tmp,CancellationToken token)
    {
        string destination=Path.Combine(stage,Node);
        Directory.CreateDirectory(destination);
        if(Directory.Exists(plugin.Path)){
            if(!ValidNode(plugin.Path))throw new IOException("GGUF 节点校验失败。");
            foreach(string name in nodeFiles.Keys.Concat(new[]{"LICENSE","requirements.txt","README.md","pyproject.toml"})){
                string src=Path.Combine(plugin.Path,name);
                if(PlainFile(src))File.Copy(src,Path.Combine(destination,name));
            }
        }else{
            using(var zip=ZipFile.OpenRead(plugin.Path)){
                string prefix="ComfyUI-GGUF-"+Catalog.GgufCommit+"/";
                foreach(var member in zip.Entries){
                    token.ThrowIfCancellationRequested();
                    if(!member.FullName.StartsWith(prefix,StringComparison.Ordinal)||member.Name=="")continue;
                    var path=Path.GetFullPath(Path.Combine(destination,member.FullName.Substring(prefix.Length)));
                    if(!Inside(path,destination)||member.FullName.Contains(":"))throw new IOException("无效节点压缩包。");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    member.ExtractToFile(path);
                }
            }
        }
        if(!ValidNode(destination))throw new IOException("GGUF 节点文件校验失败。");
        if(!Deps(stage)){
            string wheelDir=Path.Combine(Tools,"wheels");
            var paths=new List<string>();
            foreach(var pair in wheels){
                string path=Path.Combine(wheelDir,pair.Key);
                RequireTool(path,pair.Value,token);paths.Add(Quote(path));
            }
            Run(Path.Combine(stage,@"python_embeded\python.exe"),
                "-s -B -m pip install --isolated --no-index --no-cache-dir --no-deps --disable-pip-version-check --no-compile --no-warn-script-location --force-reinstall "+String.Join(" ",paths),stage,tmp,token);
        }
        if(!Deps(stage))throw new IOException("GGUF 运行依赖不完整。");
    }
    static void Model(Item it,string target,Action<string,int> progress,CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        if(Same(it.Path,target))return;
        string path=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool own=false;
        try{
            if(CreateHardLink(path,it.Path,IntPtr.Zero))own=true;
            else{
                using(var source=File.OpenRead(it.Path))
                using(var dest=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    own=true;
                    var buffer=new byte[4*1024*1024];int n,prev=-1;
                    while((n=source.Read(buffer,0,buffer.Length))>0){
                        token.ThrowIfCancellationRequested();
                        dest.Write(buffer,0,n);
                        int pc=(int)(source.Position*100/source.Length);
                        if(progress!=null&&pc!=prev){progress("复制 "+it.Asset.Label,pc);prev=pc;}
                    }
                }
                if(!Match(it.Asset,path,progress,token))throw new IOException("复制后模型校验失败。");
            }
            if(File.Exists(target))File.Replace(path,target,target+".old-"+Guid.NewGuid().ToString("N"));
            else File.Move(path,target);
            own=false;
        }finally{if(own && File.Exists(path))File.Delete(path);}
    }
    static void PurgeStaging(string path,string home)
    {
        if(!Directory.Exists(path)||!Same(Path.GetDirectoryName(path),home)||!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),@"\A\.qwen-stage-[0-9a-f]{12}\z")||Link(path))return;
        NoLinks(path);
        CleanTree(path);
    }
    static void CleanTree(string path)
    {
        if(Link(path))return;
        foreach(var file in Directory.EnumerateFiles(path)){
            try{
                var attrs=File.GetAttributes(file);
                if((attrs&FileAttributes.ReparsePoint)!=0)continue;
                // Git pack files from the verified official archive are read-only.
                // This tree contains only freshly extracted or copied files.
                if((attrs&FileAttributes.ReadOnly)!=0)File.SetAttributes(file,attrs&~FileAttributes.ReadOnly);
                File.Delete(file);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        foreach(var child in Directory.EnumerateDirectories(path))
            try{CleanTree(child);}catch(IOException){}catch(UnauthorizedAccessException){}
        Directory.Delete(path,false);
    }
    static void Swap(string original,string staged)
    {
        if(!Directory.Exists(original)){Directory.Move(staged,original);return;}
        if(!IsManaged(original)&&Directory.EnumerateFileSystemEntries(original).Any())throw new IOException("拒绝覆盖外部运行环境。");
        string backup=original+".previous-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,6);
        Directory.Move(original,backup);
        var moved=new Stack<string>();
        try{
            foreach(string sub in new[]{"input","output","user","models"}){
                string src=Path.Combine(backup,"ComfyUI",sub),dest=Path.Combine(staged,"ComfyUI",sub);
                if(!Directory.Exists(src))continue;
                if(Link(src))throw new IOException("旧目录含链接，无法升级："+sub);
                if(Directory.Exists(dest))Directory.Move(dest,Path.Combine(Path.GetDirectoryName(staged),"factory-"+sub));
                Directory.Move(src,dest);moved.Push(sub);
            }
            Directory.Move(staged,original);
        }catch{
            while(moved.Count>0){
                string s=moved.Pop();
                Directory.Move(Path.Combine(staged,"ComfyUI",s),Path.Combine(backup,"ComfyUI",s));
            }
            Directory.Move(backup,original);
            throw;
        }
    }
    public static void Install(Plan p,Item[] items,Action<string,int> progress,CancellationToken token)
    {
        Catalog.RequireCompatible(p);
        string issue=CheckHome(p);
        if(issue!="")throw new IOException(issue);
        if(progress==null)progress=(m,v)=>{};
        Directory.CreateDirectory(p.Home);
        var all=new List<Item>();
        foreach(var a in Catalog.Required(p)){
            var it=items.Single(i=>i.Asset.Id==a.Id);token.ThrowIfCancellationRequested();
            if(!it.Ready)throw new IOException("还缺少 "+a.Label);
            if(Directory.Exists(it.Path)){
                if(a.Kind=="engine" && !Same(it.Path,p.Engine) &&
                   (Same(it.Path,p.Home)||Inside(p.Home,it.Path)||Inside(it.Path,p.Engine)))
                    throw new IOException("请将画室安装在已有环境之外。");
                if(a.Kind=="engine" ? !EngineOk(it.Path,p.EngineId) : a.Kind!="plugin" || !ValidNode(it.Path))throw new IOException("原环境有变动，请重新扫描。");
            }else if(!Match(a,it.Path,progress,token))throw new IOException("文件已变化，请重新校验："+a.Label);
            all.Add(new Item{Asset=a,Status=it.Status,Path=it.Path});
        }
        if(p.BindExternal){
            Bind(p,all.ToArray(),progress);
            return;
        }
        p.SharedRoot="";p.Sources.Clear();
        var engine=all.Single(i=>i.Asset.Kind=="engine");
        var plugin=all.SingleOrDefault(i=>i.Asset.Kind=="plugin");
        string tmp=Path.Combine(Full(p.Home),".qwen-stage-"+Guid.NewGuid().ToString("N").Substring(0,12));
        if(Directory.Exists(tmp))throw new IOException("临时目录冲突，请重试。");
        Directory.CreateDirectory(tmp);
        bool mayClean=true;
        try{
            if(engine.Status!="installed" || (plugin!=null&&plugin.Status!="installed")){
                string stage=Path.Combine(tmp,"ComfyUI_windows_portable");
                if(Directory.Exists(engine.Path)){
                    progress("导入私有运行环境副本…",-1);
                    CopyContent(Path.Combine(engine.Path,"python_embeded"),Path.Combine(stage,"python_embeded"),token);
                    CopyContent(Path.Combine(engine.Path,"ComfyUI"),Path.Combine(stage,"ComfyUI"),token,true);
                    foreach(var sub in new[]{"input","output","user","models","custom_nodes"})Directory.CreateDirectory(Path.Combine(stage,"ComfyUI",sub));
                }else{
                    progress("解压 ComfyUI 便携环境…",-1);
                    string exe=Path.Combine(Tools,"7zr.exe");
                    RequireTool(exe,"e80db2dad715a6c5adabe292d31ed54e11f4e9b99ca349827b50573b175891bc",token);
                    using(File.Open(engine.Path,FileMode.Open,FileAccess.Read,FileShare.Read))
                        Run(exe,"x -y -bd -bb0 -o"+Quote(tmp)+" "+Quote(Path.GetFullPath(engine.Path)),tmp,tmp,token);
                }
                if(!EngineOk(stage,p.EngineId,true))throw new IOException("解压后环境版本或文件不完整，请检查便携包并重新扫描。");
                if(plugin!=null){progress("安装 GGUF 节点和离线依赖…",-1);NodeInstall(plugin,stage,tmp,token);}
                File.WriteAllLines(Path.Combine(stage,Marker),new[]{p.EngineId,Owner},new UTF8Encoding(false));
                token.ThrowIfCancellationRequested();
                progress("启用专属环境…",-1);
                mayClean=false;
                Swap(p.Engine,stage);
                mayClean=true;
            }
            foreach(var file in all.Where(i=>i.Asset.Kind!="plugin"&&i.Asset.Kind!="engine")){
                token.ThrowIfCancellationRequested();
                string dest=ModelPath(p.Engine,file.Asset);NoLinks(Path.GetDirectoryName(dest));
                progress("整合 "+file.Asset.Label,-1);
                Model(file,dest,progress,token);
            }
            ClaimPrivate(p,"Studio");ClaimPrivate(p,"Config");
            if(!Healthy(p))throw new IOException("部署未完成，请重新扫描并修复。");
            progress("部署完成",100);
        }
        finally{
            if(mayClean)try{PurgeStaging(tmp,p.Home);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
