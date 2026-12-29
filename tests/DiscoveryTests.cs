// Only linked into -Test. No machine-wide enumeration and no real weights.
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Collections.Generic;

internal static partial class Smoke
{
    static string Digest(byte[] data)
    {
        using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(data)).Replace("-","").ToLowerInvariant();
    }
    // Exercise the real staging/copy/swap/asset code with inert fixtures.
    // No Python or ComfyUI process is started.
    static void ImportSmoke()
    {
        string root=Path.Combine(StudioSetup.AppDir,"i-"+Guid.NewGuid().ToString("N").Substring(0,8));
        var p=new Plan{EngineId="cu130",EncoderId="te8",ModelId="int8",
            Home=Path.Combine(root,"home"),Downloads=Path.Combine(root,"empty")};
        var source=Path.Combine(root,@"深层目录\portable");
        var weights=Catalog.Required(p).Where(a=>a.Kind!="engine").ToArray();
        var saved=weights.ToDictionary(a=>a.Id,a=>new{a.Bytes,a.Sha256});
        var fixtures=new[]{@"python_embeded\python.exe",@"python_embeded\python313.dll",
            @"ComfyUI\main.py",@"ComfyUI\server.py",@"ComfyUI\comfy_extras\nodes_qwen.py",
            @"python_embeded\Lib\site-packages\torch\lib\torch_cuda.dll",
            @"python_embeded\Lib\site-packages\torch-2.14.1+cu130.dist-info\METADATA",
            @"ComfyUI\comfyui_version.py"};
        var files=new List<string>();
        try{
            foreach(var relative in fixtures){
                string path=Path.Combine(source,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,"\""+Catalog.ComfyVersion+"\"");
                files.Add(path);files.Add(Path.Combine(p.Engine,relative));
            }
            int n=0;
            foreach(var a in weights){
                byte[] sample=Encoding.UTF8.GetBytes("test fixture "+new string('x',n++));
                a.Bytes=sample.Length;a.Sha256=Digest(sample);
                string path=Path.Combine(source,a.FileName);
                File.WriteAllBytes(path,sample);files.Add(path);
                string slot=a.Kind=="encoder"?"text_encoders":a.Kind=="vae"?"vae":"diffusion_models";
                files.Add(Path.Combine(p.Engine,@"ComfyUI\models",slot,a.FileName));
            }
            var noRuntime=new Deploy.Discovery(p,null,CancellationToken.None);
            var scan=noRuntime.Run(true,false,false,null,null,new[]{root});
            Assert(!scan[0].Ready&&scan.Skip(1).All(i=>i.Ready),"archive-only setting still finds weights");
            var yes=new Deploy.Discovery(p,null,CancellationToken.None);
            var items=yes.Run(true,true,false,null,null,new[]{root});
            Assert(items.All(i=>i.Ready)&&items[0].Path==source,"nonstandard portable found in deep search");
            Assert(Deploy.CanShare(p,items)&&InstallSpace.For(p,items).Install==15000000L,"default shared estimate excludes engine and weights");
            p.BindExternal=true;
            Deploy.Install(p,items,null,CancellationToken.None);
            files.Add(Path.Combine(p.Work,".qwen-data-v3"));
            Assert(Deploy.Healthy(p)&&p.Runtime==source&&!Directory.Exists(p.Engine),"shared mode never creates Engine");
            var args=Deploy.SharedArgs(p,root);
            files.Add(Path.Combine(root,"paths.yaml"));
            Assert(args.Contains(p.Work)&&args.Contains("--user-directory")&&args.Contains("--output-directory"),"dedicated work paths");
            string archive=Path.Combine(root,Catalog.Get("cu130").FileName);
            var spec=Catalog.Get("cu130");
            long bytes=spec.Bytes;string sha=spec.Sha256;
            string idx=Path.Combine(root,"prefer.index");
            files.Add(archive);files.Add(idx);
            try{
                var sample=Encoding.UTF8.GetBytes("archive placeholder");
                File.WriteAllBytes(archive,sample);spec.Bytes=sample.Length;spec.Sha256=Digest(sample);
                var hint=new ResourceIndex(idx);
                hint.Remember(new Item{Asset=spec,Path=archive},ResourceIndex.Stamp(archive));hint.Save();
                var env=Path.Combine(root,"ComfyUI_windows_portable");
                Directory.Move(source,env);
                try{
                    var preferred=new Deploy.Discovery(p,null,CancellationToken.None).Run(false,true,false,null,idx,new[]{root});
                    Assert(preferred[0].Path==env,"existing environment beats cached archive");
                }finally{Directory.Move(env,source);}
            }finally{spec.Bytes=bytes;spec.Sha256=sha;}
            var old=p.Sources["vae"];
            p.Sources["vae"]=Path.Combine(source,"missing.safetensors");
            Assert(!Deploy.Healthy(p),"shared file disappeared");
            p.Sources["vae"]=old;
            p.PreferShared=false;p.BindExternal=false;
            Assert(!Deploy.CanShare(p,items)&&InstallSpace.For(p,items).Install>6000000000L,"explicit private deployment");
            Deploy.Install(p,items,null,CancellationToken.None);
            Assert(Deploy.Healthy(p)&&!File.Exists(Path.Combine(source,".qwen-engine")),"stage and activate private engine without changing source");
            var final=new Deploy.Discovery(p,null,CancellationToken.None);
            Assert(final.Run(true,true,false,null,null,new[]{root}).All(i=>i.Status=="installed")&&!final.Deep,"managed installation wins without disk scan");
        }finally{
            foreach(var a in weights){a.Bytes=saved[a.Id].Bytes;a.Sha256=saved[a.Id].Sha256;}
            files.Add(Path.Combine(p.Engine,".qwen-engine"));
            files.Add(Path.Combine(p.Home,@"Studio\.qwen-data-v3"));
            files.Add(Path.Combine(p.Home,@"Config\.qwen-data-v3"));
            foreach(var path in files)if(File.Exists(path))File.Delete(path);
            if(Directory.Exists(root)){
                var dirs=Directory.GetDirectories(root,"*",SearchOption.AllDirectories);
                foreach(string dir in dirs.OrderByDescending(d=>d.Length).Concat(new[]{root}))
                    if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
            }
        }
    }
    static void DiscoveryTests()
    {
        var root=Path.Combine(StudioSetup.AppDir,"d-"+Guid.NewGuid().ToString("N").Substring(0,8));
        var disks=new[]{root};
        var p=new Plan{EngineId="cu126",EncoderId="te8",ModelId="q4km",
            Home=Path.Combine(root,"home"),Downloads=Path.Combine(root,"Downloads")};
        var required=Catalog.Required(p);
        var saved=required.ToDictionary(a=>a.Id,a=>new {a.Bytes,a.Sha256});
        var index=Path.Combine(root,"tests.index");
        var custom=Path.Combine(root,@"旧 文件\非标准目录\不同层级");
        var paths=new List<string>();
        var data=new Dictionary<string,byte[]>();
        try{
            Directory.CreateDirectory(custom);
            Directory.CreateDirectory(p.Downloads);
            foreach(var a in required){
                byte[] sample=Encoding.UTF8.GetBytes("fixture-"+new string('x',data.Count*3)+a.Id);
                a.Bytes=sample.Length;a.Sha256=Digest(sample);data[a.Id]=sample;
            }
            var before=new Deploy.Discovery(p,null,CancellationToken.None);
            Assert(before.Run(true,true,false,null,index,disks).All(i=>!i.Ready)&&before.Deep,"empty device reports missing assets");
            foreach(var a in required){
                var dest=(a.Kind=="engine"||a.Kind=="model")?p.Downloads:custom;
                string file=Path.Combine(dest,a.Kind=="encoder"?"renamed (1).safetensors":a.FileName);
                File.WriteAllBytes(file,data[a.Id]);paths.Add(file);
            }
            string bad=Path.Combine(p.Downloads,Catalog.Get("vae").FileName);
            File.WriteAllBytes(bad,new byte[data["vae"].Length]);paths.Add(bad);
            var quick=new Deploy.Discovery(p,null,CancellationToken.None);
            var partial=quick.Run(false,true,false,null,index,disks);
            Assert(!quick.Deep && partial.Count(i=>i.Ready)==2 && partial.Single(i=>i.Asset.Id=="vae").Status=="invalid","watcher stays local and rejects wrong SHA at exact size");
            using(var cancel=new CancellationTokenSource()){
                var stop=new Deploy.Discovery(p,(m,v)=>{if(m.StartsWith("全盘"))cancel.Cancel();},cancel.Token);
                var incomplete=stop.Run(true,true,false,null,index,disks);
                Assert(stop.Stopped&&incomplete.Count(i=>i.Ready)==2,"stop preserves partial hits");
            }
            var deep=new Deploy.Discovery(p,null,CancellationToken.None);
            var hits=deep.Run(true,true,false,null,index,disks);
            Assert(deep.Deep&&deep.Folders>0&&hits.All(i=>i.Ready)&&hits.Any(i=>i.Path.Contains("renamed")),"deep scan finds renamed nested files and replaces bad candidates");
            Assert(InstallSpace.For(p,hits).Download==0,"no duplicate download total");
            var fresh=new Deploy.Discovery(p,null,CancellationToken.None);
            var again=fresh.Run(true,true,false,null,index,disks);
            Assert(!fresh.Deep&&again.All(i=>i.Ready)&&again.Any(i=>i.Indexed),"warm index avoids traversal");
            string zip=hits[0].Path;
            var time=File.GetLastWriteTimeUtc(zip);
            System.Threading.Thread.Sleep(35);
            File.WriteAllBytes(zip,new byte[data[hits[0].Asset.Id].Length]);
            File.SetLastWriteTimeUtc(zip,time);
            var stale=new Deploy.Discovery(p,null,CancellationToken.None);
            Assert(!stale.Run(true,true,false,null,index,disks)[0].Ready,"same size and write time cannot hide changed bytes on NTFS");
            bool rejected=false;
            try{Deploy.Install(p,again,null,CancellationToken.None);}
            catch(IOException e){rejected=e.Message.Contains("文件已变化");}
            Assert(rejected,"deployment revalidates a changed archive");
            var folder=Path.Combine(root,@"ComfyUI_windows_portable\ComfyUI");
            Directory.CreateDirectory(folder);
            string yaml=Path.Combine(folder,"extra_model_paths.yaml");
            File.WriteAllText(yaml,"custom:\n  base_path: "+root+"\n  vae: |\n    旧 文件\\非标准目录\\不同层级\n");paths.Add(yaml);
            var extra=new Deploy.Discovery(p,null,CancellationToken.None);
            Assert(extra.Run(false,true,false,null,null,disks).Single(i=>i.Asset.Id=="vae").Ready,"additional ComfyUI model paths");
        }finally{
            foreach(var a in required){a.Bytes=saved[a.Id].Bytes;a.Sha256=saved[a.Id].Sha256;}
            foreach(var file in paths.Concat(new[]{index}))if(File.Exists(file))File.Delete(file);
            foreach(var sub in new[]{@"ComfyUI_windows_portable\ComfyUI","ComfyUI_windows_portable",
                @"旧 文件\非标准目录\不同层级",@"旧 文件\非标准目录","旧 文件","Downloads","home",""}){
                string dir=Path.Combine(root,sub);
                if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
            }
        }
    }
}
