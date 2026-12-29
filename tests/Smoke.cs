// Compiled only by build.ps1 -Test. Never included in the preview assembly.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Collections;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
internal static partial class Smoke
{
    static void Assert(bool value,string label)
    {
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
    static int previous;
    static string last;
    static void Progress(string message,int percent)
    {
        if(message==last)return;
        last=message;
        if(percent<0||percent>=100||percent==0||Math.Abs(percent-previous)>3){
            previous=percent;Console.WriteLine(DateTime.Now.ToString("HH:mm:ss")+" "+percent+" "+message);
        }
    }

    static void Simulate(bool modern)
    {
        var rig=new Rig{Gpu=modern?"NVIDIA GeForce RTX 4080":"NVIDIA GeForce GTX 1070",VramMB=modern?16376:8192,
            RamMB=modern?32768:24576, Supported=true, Fingerprint=modern?"sm89-simulation":"sm61-simulation"};
        var p=Catalog.Recommend(rig);
        p.Home=Path.Combine(StudioSetup.AppDir,"test-only");
        StudioSetup.Active=p;
        Assert((modern?"int8":"q4km")==p.ModelId && p.EncoderId=="te8","recommended weights "+rig.Gpu);
        Assert(p.EngineId==(modern?"cu130":"cu126"),"runtime "+p.EngineId);
        Assert(Catalog.Required(p).Length==(modern?4:5),"asset count");
        var job=Defaults.TestGraph(p,512);
        string loader=modern?"UNETLoader":"UnetLoaderGGUF";
        Assert(((Map)job["1"])["class_type"].Equals(loader),"calibration loader "+loader);
        using(var desk=new Desk())desk.VerifyProgram(p,loader);
    }

    [STAThread] public static int Main(string[] args)
    {
        try {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            if(args.Length==0){
                Assert(Catalog.All.Select(a=>a.Id).Distinct().Count()==Catalog.All.Length,"unique IDs");
                Assert(Catalog.All.Where(a=>a.Kind=="model"||a.Kind=="encoder"||a.Kind=="vae")
                    .All(a=>a.Url.StartsWith(Catalog.ModelRepo+"/resolve/"+Catalog.Revision+"/")&&a.Sha256.Length==64&&a.Bytes>0),"single pinned model repository");
                Simulate(false); Simulate(true);
                DiscoveryTests(); ImportSmoke();
                return 0;
            }
            if(args[0]=="--discover" || args[0]=="--discover-modern"){
                var hw=args[0]=="--discover"?Catalog.Detect():new Rig{Gpu="RTX 4080 simulated",VramMB=16376,RamMB=32768,Supported=true,Fingerprint="sm89-simulation"};
                var d=Catalog.Recommend(hw);
                d.Home=Path.Combine(StudioSetup.AppDir,"discovery-TEST-ONLY");
                d.Downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                var sw=System.Diagnostics.Stopwatch.StartNew();
                var search=new Deploy.Discovery(d,(m,v)=>{if(!m.StartsWith("全盘")||sw.ElapsedMilliseconds%10000<360)Progress(m,v);},CancellationToken.None);
                var hits=search.Run(true,true,false,null,Path.Combine(StudioSetup.AppDir,"test.index"));
                foreach(var it in hits)Console.WriteLine("{0} {1} {2} {3}",it.Asset.Id,it.Status,it.Indexed?"indexed":"checked",it.Path);
                Console.WriteLine("{0}/{1} deep={2} folders={3} skipped={4} hashes={5} time={6:F2}s missing={7}",
                    hits.Count(i=>i.Ready),hits.Length,search.Deep,search.Folders,search.Skipped,search.Hashed,
                    sw.Elapsed.TotalSeconds,hits.Where(i=>!i.Ready).Sum(i=>i.Asset.Bytes));
                return 0;
            }
            if(args.Length<3||!(args[0]=="--install" ||args[0]=="--scan" || args[0]=="--validate"))throw new ArgumentException("Provide a test home and archive directory.");
            var r=Catalog.Detect();Assert(r.Supported,"CUDA "+r.Gpu);
            var plan=Catalog.Recommend(r);
            plan.Home=Path.GetFullPath(args[1]);plan.Downloads=Path.GetFullPath(args[2]);
            if(args.Length>=4)plan.Size=int.Parse(args[3]);
            plan.Calibrate=args.Length>=4;plan.Shortcut=false;
            if(args.Length>=5)plan.ImportFrom=Path.GetFullPath(args[4]);
            if(!plan.Home.EndsWith("TEST-ONLY",StringComparison.OrdinalIgnoreCase))throw new Exception("Use an isolated test directory ending in TEST-ONLY");
            StudioSetup.Active=plan;
            if(args[0]!="--validate"){
                var items=Deploy.Scan(plan,Progress,CancellationToken.None);
                foreach(var item in items)Console.WriteLine("{0} {1} {2}",item.Asset.Id,item.Status,item.Detail);
                if(args[0]=="--scan")return 0;
                Assert(items.All(i=>i.Ready),"files verified");
                Deploy.Install(plan,items,Progress,CancellationToken.None);
            }
            var result=StudioSetup.ValidateAndSave(plan,Progress,CancellationToken.None);
            Console.WriteLine(result.Summary);
            Assert(StudioSetup.Start(false),"quick start");
            Console.WriteLine("Selected "+StudioSetup.MainModel);
            return 0;
        } catch(Exception e){Console.Error.WriteLine(e.ToString());return 1;}
    }
}
internal sealed partial class Desk
{
    internal void VerifyProgram(Plan p,string loader)
    {
        Init();
        if(ProOpen || tune.Pro || Box("prompt").Text.Length!=0 || W!=p.Size)throw new Exception("Initial state invalid");
        foreach(bool edit in new[]{false,true}){
            SwitchMode(edit);
            var body=new JavaScriptSerializer().Deserialize<Map>(Payload("smoke",42,edit?new[]{"sample.png"}:null));
            var g=(Map)body["prompt"];
            if(!((Map)g["1"])["class_type"].Equals(loader) ||
               !Inputs(g,"1")["unet_name"].Equals(Catalog.Get(p.ModelId).FileName) ||
               !Inputs(g,"2")["clip_name"].Equals(Catalog.Get(p.EncoderId).FileName))
                throw new Exception("Recommended workflow mismatch");
            var ui=(Map)((Map)((Map)body["extra_data"])["extra_pnginfo"])["workflow"];
            foreach(Map n in (IList)ui["nodes"]){
                if(!((Map)g[n["id"].ToString()])["class_type"].Equals(n["type"]))throw new Exception("Editor mismatch");
            }
            Console.WriteLine("PASS "+(edit?"edit":"text")+" workflow and editor metadata "+loader);
        }
    }
}
