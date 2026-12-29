using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

internal static partial class Deploy
{
    internal sealed class Discovery
    {
        readonly Plan plan;
        readonly Action<string,int> progress;
        readonly CancellationToken token;
        readonly Item[] items;
        readonly Item engine, plugin;
        readonly Asset alternate;
        readonly Dictionary<long,Item> lengths=new Dictionary<long,Item>();
        readonly Dictionary<string,Item> names=new Dictionary<string,Item>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> checkedFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> environments=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Stopwatch clock=Stopwatch.StartNew();
        bool useEngine=true, force;
        volatile int remaining;
        ResourceIndex index=new ResourceIndex(null);
        Action<Item[]> changed;
        public int Folders, Skipped, Hashed;
        public bool Deep, Stopped;
        public Item[] Items {get{return items.Select(i=>i.Snapshot()).ToArray();}}
        public Discovery(Plan p,Action<string,int> notify,CancellationToken cancel)
        {
            plan=p; progress=notify??delegate{};token=cancel;
            items=Catalog.Required(p).Select(a=>new Item{Asset=a}).ToArray();
            engine=items.Single(i=>i.Asset.Kind=="engine");
            plugin=items.SingleOrDefault(i=>i.Asset.Kind=="plugin");
            foreach(var it in items){lengths[it.Asset.Bytes]=it;names[it.Asset.FileName]=it;}
            var other=Catalog.Alternate(p);
            if(other!=null){
                alternate=Catalog.Get(other);
                lengths[alternate.Bytes]=engine;
            }
            remaining=items.Length;
        }
        static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        bool Complete {get{return remaining==0;}}
        void Report(Item it,string path,string status,string note,string stamp=null)
        {
            if(it.Ready)return;
            it.Path=path;it.Status=status;it.Detail=note;
            if(it.Ready){remaining--;index.Remember(it,stamp);}
            if(changed!=null)changed(Items);
        }
        void TryFile(Item it,string path)
        {
            if(it.Ready||!checkedFiles.Add(path))return;
            token.ThrowIfCancellationRequested();
            try{
                var a=it.Asset;
                if(!LocalDisks.Ordinary(path)||!PlainFile(path))return;
                long length=new FileInfo(path).Length;
                // Never change the plan on an unverified archive or on its name alone.
                if(it==engine&&alternate!=null&&length==alternate.Bytes){
                    Hashed++;
                    if(Match(alternate,path,progress,token)){
                        it.Asset=alternate;
                        Report(it,path,"local","已匹配兼容的本地运行包，SHA-256 一致",ResourceIndex.Stamp(path));
                    }
                    return;
                }
                if(length!=a.Bytes){
                    if(Eq(Path.GetFileName(path),a.FileName))Report(it,path,"invalid","文件大小与清单不同");
                    return;
                }
                bool installed=it!=engine && it!=plugin && Same(path,ModelPath(plan.Engine,a));
                if(!force && index.Unchanged(a,path)){
                    it.Indexed=true;
                    Report(it,path,installed?"installed":"reusable","文件标识、大小和时间均未变，部署时复核 SHA-256",index.Get(a).Stamp);
                    return;
                }
                Hashed++;
                string before=ResourceIndex.Stamp(path);
                if(Match(a,path,progress,token)){
                    string now=ResourceIndex.Stamp(path);
                    if(before!=now){Report(it,path,"invalid","文件已变化，请重新检测");return;}
                    Report(it,path,installed?"installed":"local","SHA-256 一致",now);
                }else if(Eq(Path.GetFileName(path),a.FileName)){
                    Report(it,path,"invalid","SHA-256 与发布清单不同");
                }
            }catch(Exception e){
                if(!LocalDisks.FileError(e))throw;
                Skipped++;
                if(!it.Ready && Eq(Path.GetFileName(path),it.Asset.FileName))
                    Report(it,path,"invalid","文件被占用或无权读取，请稍后重试");
            }
        }
        void TryPlugin(string path)
        {
            if(plugin==null || plugin.Ready || !LocalDisks.Ordinary(path))return;
            if(ValidNode(path)){
                bool here=Same(path,Path.Combine(plan.Engine,Node))&&Deps(plan.Engine);
                Report(plugin,path,here?"installed":"reusable","GGUF 节点源码已核对，缺少的依赖由离线包补齐");
            }else if(Directory.Exists(path)&&plugin.Status=="missing")
                Report(plugin,path,"incompatible","已有节点与指定版本不符");
        }
        void TryEngine(string root)
        {
            if(Complete||String.IsNullOrEmpty(root)||!environments.Add(root))return;
            token.ThrowIfCancellationRequested();
            if(!LocalDisks.Ordinary(root))return;
            bool installed=Same(root,plan.Engine);
            if(!engine.Ready && (installed||useEngine) &&
                LocalDisks.Ordinary(Path.Combine(root,"ComfyUI")) && LocalDisks.Ordinary(Path.Combine(root,"python_embeded"))){
                bool safe=installed?IsManaged(root):!Inside(root,plan.Engine)&&!Inside(plan.Home,root)&&!Same(root,plan.Home);
                bool matches=safe && EngineOk(root,engine.Asset.Id);
                if(safe&&!matches&&alternate!=null&&EngineOk(root,alternate.Id)){
                    engine.Asset=alternate;
                    matches=true;
                }
                if(matches){
                    Report(engine,root,installed?"installed":"reusable",installed?"专用环境已就绪":"环境版本匹配，需确认来源");
                }else if(engine.Status=="missing")
                    Report(engine,root,"incompatible","缺少文件或 Python、PyTorch、CUDA、ComfyUI 版本不匹配");
            }
            TryPlugin(Path.Combine(root,Node));
        }
        bool Visit(string dir,string name,long size)
        {
            try{
                if(size<0){
                    if(Eq(name,"python_embeded"))TryEngine(dir);
                    else if(plugin!=null && !plugin.Ready && name.StartsWith("ComfyUI-GGUF",StringComparison.OrdinalIgnoreCase))
                        TryPlugin(Path.Combine(dir,name));
                }else{
                    Item it;
                    if(lengths.TryGetValue(size,out it)&&!it.Ready && name.EndsWith(Path.GetExtension(it.Asset.FileName),StringComparison.OrdinalIgnoreCase))
                        TryFile(it,Path.Combine(dir,name));
                    else if((name.EndsWith(".7z",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)
                        ||name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))
                        && names.TryGetValue(name,out it)&&!it.Ready && it.Status!="invalid")
                        TryFile(it,Path.Combine(dir,name));
                    else if(plugin!=null&&!plugin.Ready && Eq(name,"dequant.py") && File.Exists(Path.Combine(dir,"nodes.py")))
                        TryPlugin(dir);
                }
            }catch(Exception e){if(!LocalDisks.FileError(e))throw;Skipped++;}
            return Complete;
        }
        void Folder(string dir)
        {
            if(Complete||String.IsNullOrWhiteSpace(dir)||!folders.Add(dir))return;
            token.ThrowIfCancellationRequested();
            LocalDisks.Walk(dir,false,Visit,null,()=>Skipped++,token);
        }
        void Models(string dir)
        {
            if(Complete||!LocalDisks.Ordinary(dir))return;
            foreach(var sub in new[]{"","diffusion_models","unet","text_encoders","clip","vae","checkpoints"})
                Folder(Path.Combine(dir,sub));
        }
        void Portable(string dir)
        {
            if(Complete||!LocalDisks.Ordinary(dir))return;
            TryEngine(dir);
            var app=Path.Combine(dir,"ComfyUI");
            if(!LocalDisks.Ordinary(app))return;
            Models(Path.Combine(app,"models"));
            Folder(Path.Combine(app,"custom_nodes"));
            if(!Complete)ExtraPaths(Path.Combine(app,"extra_model_paths.yaml"));
        }
        // Parse only simple local paths, not YAML objects, tags or expressions.
        // Other layouts are covered by the ordinary full-disk search.
        void ExtraPaths(string config)
        {
            try{
                if(!LocalDisks.Ordinary(config)||new FileInfo(config).Length>65536)return;
                string parent=Path.GetDirectoryName(config),basePath=parent,key="";
                foreach(var raw in File.ReadAllLines(config)){
                    if(Complete)break;
                    token.ThrowIfCancellationRequested();
                    string row=raw.Trim();
                    if(row.Length==0||row.StartsWith("#"))continue;
                    int colon=row.IndexOf(':');
                    if(colon>=0 && colon!=1){
                        if(!Char.IsWhiteSpace(raw[0]))basePath=parent;
                        key=row.Substring(0,colon).Trim();
                        row=row.Substring(colon+1).Trim();
                    }
                    row=row.Split('#')[0].Trim().Trim('"','\'');
                    if(row==""||row=="|"||row.StartsWith("!")||row.StartsWith("\\")||row.StartsWith("/"))continue;
                    if(!new[]{"base_path","diffusion_models","unet","text_encoders","clip","vae","checkpoints","custom_nodes"}.Contains(key))continue;
                    if(Path.IsPathRooted(row)&&!LocalDisks.Local(row))continue;
                    var full=Path.GetFullPath(Path.Combine(key=="base_path"?parent:basePath,row));
                    if(new DriveInfo(Path.GetPathRoot(full)).DriveType!=DriveType.Fixed)continue;
                    if(key=="base_path")basePath=full;
                    else Folder(full);
                }
            }catch(Exception e){if(!LocalDisks.FileError(e))throw;Skipped++;}
        }
        void Loose(string dir)
        {
            if(Complete||!LocalDisks.Ordinary(dir))return;
            Models(dir);
            Models(Path.Combine(dir,"models"));
            Portable(dir);
            Portable(Path.Combine(dir,"ComfyUI_windows_portable"));
            Portable(Path.Combine(dir,"Engine"));
        }
        void Sources()
        {
            token.ThrowIfCancellationRequested();
            string err=CheckHome(plan);
            if(err!="")throw new IOException(err);
            if(changed!=null)changed(Items);
            progress("正在检查安装目录和指定来源…",-1);
            string src=Existing(plan);
            if(useEngine&&plan.PreferShared&&!String.IsNullOrEmpty(src))Portable(src);
            Portable(plan.Engine);
            if(!String.IsNullOrEmpty(src))Loose(src);
            if(useEngine&&plan.PreferShared&&!engine.Ready){
                var h=index.Get(engine.Asset);
                if(h!=null&&LocalDisks.Ordinary(h.Path)&&Directory.Exists(h.Path))Portable(h.Path);
                if(!engine.Ready&&alternate!=null){
                    var prior=index.Get(alternate);
                    if(prior!=null&&LocalDisks.Ordinary(prior.Path)&&Directory.Exists(prior.Path))Portable(prior.Path);
                }
            }
            if(!useEngine||!plan.PreferShared)Loose(plan.Downloads);
        }
        public Item[] Explicit()
        {
            Sources();
            Loose(plan.Downloads);
            return Items;
        }
        void Hints()
        {
            foreach(var it in items){
                if(it.Ready)continue;
                var h=index.Get(it.Asset);
                if(h==null || !LocalDisks.Ordinary(h.Path))continue;
                try{
                    if(Directory.Exists(h.Path)){
                        if(it==engine)Portable(h.Path);
                        else if(it==plugin)TryPlugin(h.Path);
                    }else if(Eq(Path.GetExtension(h.Path),Path.GetExtension(it.Asset.FileName)))TryFile(it,h.Path);
                }catch(Exception e){if(!LocalDisks.FileError(e))throw;Skipped++;}
            }
        }
        void Common(string[] roots,bool includeUser)
        {
            progress("正在查找各盘常用目录…",-1);
            if(includeUser){
                Loose(StudioSetup.AppDir);
                string user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                Loose(Path.Combine(user,"Downloads"));
                Loose(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                Portable(Path.Combine(user,"ComfyUI_windows_portable"));
                Loose(Path.Combine(user,"ComfyUI"));
                Loose(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"ComfyUI"));
            }
            foreach(var root in roots){
                if(Complete)break;
                Portable(Path.Combine(root,"ComfyUI_windows_portable"));
                Portable(Path.Combine(root,@"QwenStudioData\Engine"));
                Portable(Path.Combine(root,@"AI\ComfyUI_windows_portable"));
                Loose(Path.Combine(root,"ComfyUI"));
                Models(Path.Combine(root,"models"));
                Loose(Path.Combine(root,"Downloads"));
                Loose(Path.Combine(root,"下载"));
                Loose(Path.Combine(root,"qw2.1image"));
                Folder(root);
            }
        }
        readonly object candidates=new object();
        int drivesFinished;
        public int DrivesFinished {get{return drivesFinished;}}
        bool ParallelVisit(string dir,string name,long size)
        {
            // Only matching names, sizes or runtime markers need serialization.
            if(Complete)return true;
            if(size<0){
                if(!Eq(name,"python_embeded") && !(plugin!=null&&name.StartsWith("ComfyUI-GGUF",StringComparison.OrdinalIgnoreCase)))return false;
            }else if(!lengths.ContainsKey(size)&&!names.ContainsKey(name)&&!(plugin!=null&&Eq(name,"dequant.py")))return false;
            lock(candidates){
                token.ThrowIfCancellationRequested();
                return Complete || Visit(dir,name,size);
            }
        }
        void AllDrives(string[] roots)
        {
            Deep=true;
            progress("全盘查找  ·  正在识别本地磁盘…",-1);
            var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long lastTick=0;
            Action show=()=>{
                lock(active){
                    lastTick=clock.ElapsedMilliseconds;
                    progress("全盘查找  ·  已完成 "+drivesFinished+" / "+roots.Length+" 盘   "+
                        String.Join(" ",active)+"   ·   "+Folders.ToString("N0")+" 个目录   ·   还差 "+remaining+" 项",-1);
                }
            };
            var options=new System.Threading.Tasks.ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=4};
            System.Threading.Tasks.Parallel.ForEach(LocalDisks.Devices(roots),options,group=>{
                foreach(var root in group){
                    token.ThrowIfCancellationRequested();
                    if(Complete)return;
                    string volume=Path.GetPathRoot(root);
                    lock(active){active.Add(volume);show();}
                    try{
                        LocalDisks.Walk(root,true,ParallelVisit,dir=>{
                            Interlocked.Increment(ref Folders);
                            if(clock.ElapsedMilliseconds-Interlocked.Read(ref lastTick)>=350)show();
                        },()=>Interlocked.Increment(ref Skipped),token);
                    }catch(Exception e){if(!LocalDisks.FileError(e))throw;Interlocked.Increment(ref Skipped);}
                    finally{lock(active){active.Remove(volume);if(!Complete&&!token.IsCancellationRequested)drivesFinished++;}}
                }
            });
        }
        // Tests can supply isolated roots. The wizard uses all ready local fixed volumes.
        internal Item[] Run(bool deep,bool allowPortable,bool forceHash,Action<Item[]> notify,
            string indexFile,string[] isolatedRoots=null)
        {
            changed=notify;useEngine=allowPortable;force=forceHash;
            index=new ResourceIndex(indexFile);
            try{
                Sources();
                if(!Complete){
                    var roots=isolatedRoots??LocalDisks.FixedRoots(plan.Home);
                    // A cached .7z or a complete Downloads folder shouldn't
                    // take precedence over an already unpacked environment.
                    if(useEngine&&plan.PreferShared&&!engine.Ready){
                        foreach(var root in roots){
                            if(engine.Ready)break;
                            Portable(Path.Combine(root,"ComfyUI_windows_portable"));
                            Portable(Path.Combine(root,@"QwenStudioData\Engine"));
                            Portable(Path.Combine(root,@"AI\ComfyUI_windows_portable"));
                        }
                    }
                    if(!Complete)Hints();
                    if(!engine.Ready&&alternate!=null){
                        var prior=index.Get(alternate);
                        if(prior!=null&&LocalDisks.Ordinary(prior.Path)&&Eq(Path.GetExtension(prior.Path),".7z"))
                            TryFile(engine,prior.Path);
                    }
                    if(!Complete)Common(roots,isolatedRoots==null);
                    if(!Complete)Loose(plan.Downloads);
                    if(!Complete && deep)AllDrives(roots);
                }
                token.ThrowIfCancellationRequested();
            }catch(OperationCanceledException){Stopped=true;}
            index.Save();
            return Items;
        }
    }
}
