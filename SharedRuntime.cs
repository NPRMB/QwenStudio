using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

internal static partial class Deploy
{
    internal static bool VerifyStamp(StudioSetup.Saved s,Asset a,string file)
    {
        string stamp;
        return s.Stamps!=null && s.Stamps.TryGetValue(a.Id,out stamp) &&
            !String.IsNullOrEmpty(stamp) && stamp==ResourceIndex.Stamp(file);
    }
    static bool Usable(Plan p,string root)
    {
        if(!LocalDisks.Ordinary(root)||Same(root,p.Home)||Inside(root,p.Home)||Inside(p.Home,root)
            ||!EngineOk(root,p.EngineId))return false;
        if(!Catalog.Required(p).Any(x=>x.Kind=="plugin"))return true;
        string plugin=Path.Combine(root,Node);
        return LocalDisks.Ordinary(plugin)&&ValidNode(plugin)&&Deps(root);
    }
    internal static bool CanShare(Plan p,Item[] items)
    {
        if(!p.PreferShared||items==null || items.Any(i=>!i.Ready))return false;
        var engine=items.Single(i=>i.Asset.Kind=="engine");
        if(engine.Status!="reusable"||!Usable(p,engine.Path))return false;
        return items.Where(i=>i.Asset.Kind!="engine"&&i.Asset.Kind!="plugin")
            .All(i=>String.Equals(Path.GetFileName(i.Path),i.Asset.FileName,StringComparison.Ordinal));
    }
    static void Workspace(Plan p,bool create)
    {
        CheckPrivate(p,"Workspace");
        if(create)ClaimPrivate(p,"Workspace");
        if(!Marked(Path.Combine(p.Work,DataOwner),Owner))throw new IOException("工作目录缺少画室标识。");
        foreach(var name in new[]{"input","output","user","custom_nodes","models"}){
            var dir=Path.Combine(p.Work,name);
            NoLinks(dir);
            if(create)Directory.CreateDirectory(dir);
            if(!Directory.Exists(dir))throw new IOException("工作目录缺失，请重新配置。");
        }
        NoLinks(Path.Combine(p.Work,@"input\QwenDesk"));
        if(Directory.EnumerateFileSystemEntries(Path.Combine(p.Work,"custom_nodes")).Any())
            throw new IOException("画室独立工作目录不能包含额外插件。");
    }
    static bool SharedHealthy(Plan p)
    {
        if(CheckHome(p)!=""||!Usable(p,p.SharedRoot))return false;
        Workspace(p,false);
        foreach(var a in Catalog.Required(p).Where(a=>a.Kind!="engine"&&a.Kind!="plugin")){
            string path;
            if(!p.Sources.TryGetValue(a.Id,out path)||!LocalDisks.Ordinary(path)||Path.GetFileName(path)!=a.FileName||
                !PlainFile(path)||new FileInfo(path).Length!=a.Bytes)return false;
        }
        return true;
    }
    static void Bind(Plan p,Item[] files,Action<string,int> progress)
    {
        if(!CanShare(p,files))throw new IOException("复用条件已变化，请重新检测或选择独立部署。");
        progress("连接现有环境，创建画室的独立数据目录…",85);
        p.SharedRoot=files.Single(x=>x.Asset.Kind=="engine").Path;
        p.Sources=files.Where(i=>i.Asset.Kind!="engine"&&i.Asset.Kind!="plugin")
            .ToDictionary(i=>i.Asset.Id,i=>i.Path);
        ClaimPrivate(p,"Studio");ClaimPrivate(p,"Config");
        Workspace(p,true);
        if(!SharedHealthy(p))throw new IOException("现有环境未通过检查。请重新检测。");
        progress("已复用现有环境",100);
    }
    // JSON is also valid YAML. Only the temporary, owned session gets a path map.
    internal static string SharedArgs(Plan p,string temp)
    {
        if(!SharedHealthy(p))throw new IOException("复用环境已变更，请在环境管理中重新检测。");
        var map=new Dictionary<string,object>{{"is_default",true}};
        foreach(var a in Catalog.Required(p)){
            if(a.Kind=="engine")continue;
            if(a.Kind=="plugin"){map["custom_nodes"]=Path.Combine(p.Runtime,@"ComfyUI\custom_nodes");continue;}
            var key=a.Kind=="model"?"diffusion_models":a.Kind=="encoder"?"text_encoders":"vae";
            map[key]=Path.GetDirectoryName(p.Sources[a.Id]);
        }
        var file=Path.Combine(temp,"paths.yaml");
        File.WriteAllText(file,new JavaScriptSerializer().Serialize(new {studio=map}));
        return " --base-directory "+Quote(p.Work)+" --extra-model-paths-config "+Quote(file)
            +" --input-directory "+Quote(Path.Combine(p.Work,"input"))
            +" --output-directory "+Quote(Path.Combine(p.Work,"output"))
            +" --user-directory "+Quote(Path.Combine(p.Work,"user"));
    }
}
