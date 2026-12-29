using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal sealed class Calibration : IDisposable
{
    readonly Plan plan;
    readonly string log;
    readonly Action<string,int> progress;
    readonly CancellationToken token;
    readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=8388608};
    readonly HttpClient http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
        BaseAddress=new Uri(StudioSetup.PortBase), Timeout=TimeSpan.FromSeconds(12)};
    readonly Backend backend;
    public void Dispose(){http.Dispose();backend.Dispose();}

    Calibration(Plan value,string path,Action<string,int> report,CancellationToken cancel)
    {
        plan=value;log=path;progress=report;token=cancel;
        backend=new Backend(plan.Runtime,log);
    }

    public static BenchResult Run(Plan p,string log,Action<string,int> progress,CancellationToken token)
    {
        using(var test=new Calibration(p,log,progress,token))
        {
            try {return test.Execute();}
            catch(OperationCanceledException) { if(token.IsCancellationRequested)throw; throw new IOException("自检通信超时，请检查显卡驱动和日志\n"+log);}
            catch(Exception ex){throw new IOException(ex.Message+"\n自检日志："+log,ex);}
        }
    }

    void Pause(int milliseconds)
    {
        if(token.WaitHandle.WaitOne(milliseconds))token.ThrowIfCancellationRequested();
    }

    string Request(string path,string data=null)
    {
        token.ThrowIfCancellationRequested();
        if (!backend.OwnsListener)throw new IOException("专用 ComfyUI 后端已退出或端口异常。");
        using(var msg=new HttpRequestMessage(data==null?HttpMethod.Get:HttpMethod.Post,path))
        {
            if(data!=null)msg.Content=new StringContent(data,Encoding.UTF8,"application/json");
            using(var r=http.SendAsync(msg,token).GetAwaiter().GetResult())
            {
                string body=r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if(!r.IsSuccessStatusCode)throw new IOException("ComfyUI "+path+" 返回 "+(int)r.StatusCode+" "+body.Substring(0,Math.Min(380,body.Length)));
                return body;
            }
        }
    }
    Map Read(string path) {return json.Deserialize<Map>(Request(path));}
    static Map M(object v) {return (Map)v;}
    Map Device()
    {
        var stats=Read("system_stats");
        var dev=M(((IList)stats["devices"])[0]);
        if(!String.Equals(Convert.ToString(dev["type"]),"cuda",StringComparison.OrdinalIgnoreCase) ||
           Convert.ToString(dev["name"]).IndexOf("NVIDIA",StringComparison.OrdinalIgnoreCase)<0)
            throw new IOException("未能启用 NVIDIA CUDA，请检查驱动或更换便携包。");
        return dev;
    }
    static int Used(Map dev){return (int)((Convert.ToInt64(dev["vram_total"])-Convert.ToInt64(dev["vram_free"]))/1048576L);}
    void Start()
    {
        progress("启动独立后端，检查 CUDA 与模型节点",0);
        backend.Start();
        var sw=Stopwatch.StartNew();
        while(!backend.OwnsListener)
        {
            if(!backend.Running)throw new IOException("ComfyUI 启动失败。请检查 NVIDIA 驱动、便携包及 Microsoft VC++ x64 运行库。");
            if(sw.Elapsed.TotalSeconds>180)throw new IOException("后端启动超时。");
            progress("正在加载本地引擎 · "+(int)sw.Elapsed.TotalSeconds+" 秒",Math.Min(11,1+(int)sw.Elapsed.TotalSeconds/3));
            Pause(500);
        }
        var dev=Device();
        string detected=Convert.ToString(dev["name"]);
        if(detected.IndexOf(plan.Hardware.Gpu,StringComparison.OrdinalIgnoreCase)<0)
            throw new IOException("实际 GPU "+detected+" 与向导选择不匹配。请重新选择显卡。");
        var graph=Defaults.TestGraph(plan,512);
        var nodes=graph.Values.Select(v=>(string)M(v)["class_type"]).Concat(
            new[]{"LoadImage","TextEncodeQwenImage21","QwenImage21Cache","CFGGuider","VAEDecodeTiled","SaveImage"}).Distinct().ToArray();
        for(int i=0;i<nodes.Length;i++){
            string n=nodes[i];
            progress("检查节点 · "+n,12+8*i/nodes.Length);
            var result=Read("object_info/"+n);
            if(!result.ContainsKey(n))throw new IOException("节点未加载："+n+"，请从向导修复环境。");
            string wanted = (n=="UnetLoaderGGUF"||n=="UNETLoader") ? StudioSetup.MainModel :
                n=="CLIPLoader"?StudioSetup.TextModel:n=="VAELoader"?Catalog.Get("vae").FileName:null;
            if (wanted!=null && !json.Serialize(M(result[n])["input"]).Contains("\""+wanted+"\""))
                throw new IOException("节点未识别文件 "+wanted);
        }
    }

    static bool NoMemory(string detail){
        string s=detail.ToLowerInvariant();
        return s.Contains("out of memory")||s.Contains("outofmemory")||s.Contains("allocation on device")||
            s.Contains("not enough memory")||s.Contains("memoryerror")||s.Contains("cuda error: memory allocation")||s.Contains("显存不足");
    }
    sealed class CapacityException:Exception { public CapacityException(string why):base(why){} }

    BenchResult Test(int px,int start,int end)
    {
        string text=JsonJob(px);
        string id=(string)json.Deserialize<Map>(Request("prompt",text))["prompt_id"];
        var timer=Stopwatch.StartNew();
        int peak=0;
        while(timer.Elapsed.TotalMinutes<35)
        {
            Pause(900);
            Map h;
            try {h=Read("history/"+id);}
            catch(TaskCanceledException){token.ThrowIfCancellationRequested();continue;}
            if(h.ContainsKey(id)){
                var item=M(h[id]);
                var status=M(item["status"]);var records=(IList)status["messages"];
                if(!"success".Equals(status["status_str"])){
                    foreach(IList msg in records){
                        if(!"execution_error".Equals(msg[0]))continue;
                        Map detail=M(msg[1]);
                        string why=Convert.ToString(detail["exception_message"]);
                        if(NoMemory(why+" "+detail["exception_type"]))throw new CapacityException(why);
                        throw new IOException("推理失败 · "+detail["node_type"]+" "+why.Substring(0,Math.Min(320,why.Length)));
                    }
                    throw new IOException("校准任务被中止。");
                }
                var outputs=M(item["outputs"]);
                if(!outputs.ContainsKey("12")) throw new IOException("测试图没有输出。");
                var file=M(((IList)M(outputs["12"])["images"])[0]);
                if(!"temp".Equals(file["type"]))throw new IOException("测试预览位置异常。");
                var first=M(((IList)records[0])[1]);var last=M(((IList)records[records.Count-1])[1]);
                double seconds=(Convert.ToInt64(last["timestamp"])-Convert.ToInt64(first["timestamp"]))/1000.0;
                progress(px+" × "+px+" 测试通过 · "+seconds.ToString("0.0")+" 秒",end);
                return new BenchResult{Size=px,Seconds=seconds,PeakMB=peak};
            }
            try {peak=Math.Max(peak,Used(Device()));}catch(TaskCanceledException){token.ThrowIfCancellationRequested();}
            progress("实机校准 "+px+" × "+px+" · "+(int)timer.Elapsed.TotalSeconds+" 秒 · 峰值显存约 "+peak+" MiB",
                Math.Min(end-1,start+(int)((end-start)*timer.Elapsed.TotalSeconds/(timer.Elapsed.TotalSeconds+36))));
        }
        throw new IOException("校准超时，请选择较小尺寸或取消跑图校准。");
    }

    string JsonJob(int px){
        return json.Serialize(new {prompt=Defaults.TestGraph(plan,px),client_id=Guid.NewGuid().ToString("N")});
    }

    BenchResult Execute()
    {
        Start();
        if(!plan.Calibrate)return new BenchResult{Size=plan.Size,Summary="CUDA 和节点检查通过 · 未试跑模型。推荐尺寸 "+plan.Size+"。"};
        var sizes=new[]{512,Math.Min(plan.Size,1024),plan.Size}.Distinct().ToArray();
        BenchResult best=null;
        var report=new List<string>();
        for(int i=0;i<sizes.Length;i++){
            int px=sizes[i];
            try{
                var r=Test(px,20+i*74/sizes.Length,20+(i+1)*74/sizes.Length);
                report.Add(px+" · "+r.Seconds.ToString("0.0")+" 秒");
                best=r;
            }
            catch(CapacityException) {
                if(best==null)throw new IOException("512 测试已达显存或内存上限，关闭占用程序后重试，或改选更小的量化模型。");
                report.Add(px+" 内存不足，回退至 "+best.Size);
                break;
            }
        }
        best.Summary=String.Join("  /  ",report)+"\n已保存 "+best.Size+" × "+best.Size+" · 显存峰值约 "+best.PeakMB+" MiB";
        return best;
    }
}


