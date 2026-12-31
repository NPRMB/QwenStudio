using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class Program
{
    [STAThread] static int Main(string[] args)
    {
        bool first;
        using (var mutex=new Mutex(true,StudioSetup.MutexName,out first))
        {
            if(!first){
                try { Desk.ActivateExisting(); } catch (Exception) { }
                MessageBox.Show("画室已在运行。请从右上角主题菜单进入「环境管理」。","千问画室 V3.2.0 beta3 无审查版");
                return 0;
            }
            try {
                var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                if(!Desk.FirstNotice()){app.Shutdown();return 0;}
                bool manual=Array.Exists(args,s=>s=="--setup"||s=="--repair"||s=="--calibrate");
                while(StudioSetup.Start(manual)){
                    if(!RunDesk()) break;
                    manual=true;
                }
                app.Shutdown();
                return 0;
            }catch(Exception e){
                string log=Path.Combine(StudioSetup.TestHomeOverride??StudioSetup.AppDir,"startup-error.log");
                try { File.WriteAllText(log,e.ToString()); } catch(Exception){log="当前目录不可写";}
                MessageBox.Show(e.GetBaseException().Message+"\n\n启动日志  "+log,"千问画室 V3.2.0 beta3 无审查版",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }finally {mutex.ReleaseMutex();}
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool RunDesk()
    {
        using(var d=new Desk())return d.Run();
    }
}

internal static class Defaults
{
    public static int[] Sizes(int size,bool vertical)
    {
        int[] src=vertical ? new int[]{1024,1152,896,1344,768} : new int[]{1024,896,1152,768,1344};
        return Array.ConvertAll(src,n=>32*(int)Math.Round(n*size/32768.0));
    }
    public static Map TestGraph(Plan p,int size)
    {
        Map g;
        using(var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("workflow.json")))
            g=new JavaScriptSerializer().Deserialize<Map>(r.ReadToEnd());
        string model=Catalog.Get(p.ModelId).FileName;
        var loader=(Map)g["1"];
        if(!model.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)){
            loader["class_type"]="UNETLoader";
            loader["inputs"]=new Map{{"weight_dtype","default"},{"unet_name",model}};
        }else ((Map)loader["inputs"])["unet_name"]=model;
        ((Map)((Map)g["2"])["inputs"])["clip_name"]=Catalog.Get(p.EncoderId).FileName;
        ((Map)((Map)g["3"])["inputs"])["vae_name"]=Catalog.Get("vae").FileName;
        ((Map)((Map)g["4"])["inputs"])["text"]="a small ceramic teapot by the window in morning light";
        var dimensions=(Map)((Map)g["5"])["inputs"];
        dimensions["width"]=dimensions["height"]=size;
        if(p.Hardware.VramMB<7680){
            var vae=(Map)g["11"];
            vae["class_type"]="VAEDecodeTiled";
            var v=(Map)vae["inputs"];
            v["tile_size"]=512;v["overlap"]=64;v["temporal_size"]=64;v["temporal_overlap"]=8;
            g["13"]=new Map{{"class_type","QwenImage21Cache"},{"inputs",new Map{{"model",new object[]{"1",0}},{"device","cpu"},{"dtype","default"}}}};
            ((Map)((Map)g["6"])["inputs"])["model"]=new object[]{"13",0};
        }
        g["12"]=new Map{{"class_type","PreviewImage"},{"inputs",new Map{{"images",new object[]{"11",0}}}}};
        return g;
    }
}
