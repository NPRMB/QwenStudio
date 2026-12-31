using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal static partial class Wizard
{
    sealed partial class Guide
    {
        sealed class WarmSearch
        {
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
            internal Plan Settings;
            internal Task<Item[]> Job;
            internal Item[] Last;
            internal string Status;
            internal int Percent=-1;
        }
        WarmSearch warm;
        bool stopped,changingSource;
        void SetPortable(bool value)
        {
            changingSource=true;
            try{C("usePortable").SelectedIndex=value?0:2;plan.PreferShared=value;}
            finally{changingSource=false;}
        }
        void PortableChanged(object sender,RoutedEventArgs e)
        {
            if(changingSource||Running||step!=1)return;
            plan.PreferShared=C("usePortable").SelectedIndex==0;
            if(C("usePortable").SelectedIndex==2)plan.ImportFrom="";
            if(Ready && C("usePortable").SelectedIndex!=2 && items.Any(i=>i.Asset.Kind=="engine"&&i.Status=="reusable")){
                ShowItems();return;
            }
            SourceChanged();
            Scan(false);
        }
        int skipped;
        static string IndexFile {get{return Path.Combine(StudioSetup.AppDir,"Studio.resources.json");}}
        bool MatchesWarmup()
        {
            if(warm==null)return false;
            var old=warm.Settings;
            return old.AutoEngine==plan.AutoEngine && old.EngineId==plan.EngineId && old.ModelId==plan.ModelId && old.EncoderId==plan.EncoderId &&
                old.Home==Box("home").Text && old.Downloads==Box("downloads").Text && old.ImportFrom==plan.ImportFrom &&
                C("usePortable").SelectedIndex!=2;
        }
        void CancelWarmup()
        {
            var old=warm;warm=null;
            if(old!=null)old.Stop.Cancel();
        }
        void WarmUpdate(WarmSearch w,Item[] snapshot,string status,int percent)
        {
            if(win.Dispatcher.HasShutdownStarted)return;
            win.Dispatcher.BeginInvoke(new Action(()=>{
                if(closed||warm!=w||w.Stop.IsCancellationRequested)return;
                if(snapshot!=null)w.Last=snapshot;
                if(status!=null){w.Status=status;w.Percent=percent;}
                if(step==0){
                    if(status!=null) Footer(status+(percent<0?"":"  "+percent+"%"));
                }else if(step==1&&Running&&!installing&&!operation.IsCancellationRequested){
                    if(snapshot!=null){items=snapshot;ShowItems(true);}
                    if(status!=null)ScanStatus(status,percent);
                }
            }));
        }
        // Start the common-place pass while hardware choices are visible. Work
        // against an immutable plan. A change of profile discards stale updates.
        async void Warmup()
        {
            CancelWarmup();
            if(!String.IsNullOrEmpty(plan.ImportFrom)||C("usePortable").SelectedIndex==2)return;
            var w=new WarmSearch{Settings=new Plan{Hardware=plan.Hardware,AutoEngine=plan.AutoEngine,EngineId=plan.EngineId,ModelId=plan.ModelId,EncoderId=plan.EncoderId,
                Home=Box("home").Text,Downloads=Box("downloads").Text,ImportFrom=plan.ImportFrom}};
            warm=w;
            var scan=new Deploy.Discovery(w.Settings,(s,v)=>WarmUpdate(w,null,s,v),w.Stop.Token);
            w.Job=Task.Run(()=>scan.Run(false,true,false,partial=>WarmUpdate(w,partial,null,-1),IndexFile));
            try{
                var found=await w.Job;
                if(closed||warm!=w||step!=0)return;
                int n=found.Count(x=>x.Ready);
                var selected=found.Single(x=>x.Asset.Kind=="engine");
                if(selected.Ready&&plan.AutoEngine&&selected.Asset.Id!=plan.EngineId&&Catalog.Compatible(plan.Hardware,selected.Asset.Id)){
                    w.Settings.EngineId=plan.EngineId=selected.Asset.Id;
                    UpdateProfile();
                }
                Footer(n==found.Length?"本机已找到全部 "+n+" 项，无需下载。":"常用位置已找到 "+n+" / "+found.Length+" 项，下一步继续查找其余文件。");
            }catch(Exception){if(warm==w && !closed && step==0){warm=null;Footer("下一步将检查安装目录和本机文件。");}}
        }
        void ScanStatus(string message,int percent)
        {
            if(percent>=0)Progress(percent);
            else if(items!=null && items.Length>0)Progress(items.Count(x=>x.Ready)*100.0/items.Length);
            L("watch").Text=message+(percent<0?"":"   "+percent+"%");
            L("watch").ToolTip=L("watch").Text;
            Footer(message.StartsWith("全盘查找")?"停止检测可保留已找到的文件，直接查看其余下载项。":"正在本机查找，不会启动已有的 ComfyUI。");
        }
        async void Scan(bool auto,bool forceHash=false)
        {
            if(Running||step!=1||closed)return;
            StartOperation(false);
            stopped=false;skipped=0;items=null;
            UI<StackPanel>("assets").Children.Clear();
            L("need").Text="正在检查本机文件…";
            ScanStatus("检查下载目录和安装位置…",-1);
            Progress(0);
            try{
                var token=operation.Token;
                int id=attempt;
                plan.Downloads=Normalize(Box("downloads").Text);
                bool portable=C("usePortable").SelectedIndex!=2;
                bool join=MatchesWarmup() && !forceHash && !auto;
                if(!join)CancelWarmup();
                var w=warm;
                var watch=Task.Run(()=>Snapshot(plan.Downloads));
                if(w!=null){
                    if(w.Last!=null){items=w.Last;ShowItems(true);}
                    if(w.Status!=null)ScanStatus(w.Status,w.Percent);
                    using(token.Register(()=>w.Stop.Cancel())){
                        try{items=await w.Job;}
                        catch(Exception){items=null;} // Recheck using the final installation path.
                        finally{warm=null;}
                    }
                }
                lastSnapshot=await watch;
                if(token.IsCancellationRequested&&items!=null){
                    stopped=true;ShowItems();return;
                }
                token.ThrowIfCancellationRequested();
                // A completed preview is just a hint. Recheck paths and stamps
                // after editing settings or waiting on the first page.
                var discovery=new Deploy.Discovery(plan,Updates(id,0,100),token);
                Action<Item[]> refresh=partial=>{
                    if(win.Dispatcher.HasShutdownStarted)return;
                    win.Dispatcher.BeginInvoke(new Action(()=>{
                        if(closed||id!=attempt||!Running||operation.IsCancellationRequested)return;
                        items=partial;ShowItems(true);
                    }));
                };
                items=await Task.Run(()=>discovery.Run(!auto,portable,forceHash,refresh,IndexFile));
                stopped=discovery.Stopped;
                skipped=discovery.Skipped;
                ShowItems();
                RefreshDirectorQuickProbeIfIdle();
            }catch(OperationCanceledException){
                L("need").Text="已停止检测";
                Footer("点击「重新检测」继续。");
            }catch(Exception ex){
                items=null;
                L("need").Text="检测未完成";
                ShowError("请检查目录和文件",ex);
            }finally{CompleteOperation();}
        }
        bool ConfirmSource()
        {
            var engine=items.Single(i=>i.Asset.Kind=="engine");
            plan.BindExternal=Deploy.CanShare(plan,items);
            if(engine.Status!="reusable" || !Directory.Exists(engine.Path)){
                if(plan.PreferShared && engine.Status!="installed")
                    return MessageBox.Show(win,"未找到可直接复用的兼容环境。使用原始压缩包独立部署？","确认独立部署",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
                return true;
            }
            var choice=MessageBox.Show(win,
                (plan.BindExternal?"直接运行下列环境的 Python 和 ComfyUI。模型保留原位，输入、输出和用户数据独立存放。":
                    (plan.PreferShared?"缺少匹配的节点、依赖或标准模型文件名，无法直接复用。确认改为独立部署？\n":"")+"将复制下列环境到画室目录，随后运行副本。")+"\n\n"+engine.Path+
                "\n\n已检查版本，无法验证目录内所有程序。只对你信任的环境选择「是」。"+
                "\n选择「否」可改用原始压缩包，保留已找到的模型。取消则返回列表。",
                "是否信任这个运行环境？",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
            if(choice==MessageBoxResult.No){
                SetPortable(false);plan.ImportFrom="";
                SourceChanged();Scan(false);
            }
            return choice==MessageBoxResult.Yes;
        }
        void ShowEstimate(int done)
        {
            var estimate=InstallSpace.For(plan,items);
            string volume=Path.GetPathRoot(plan.Home);
            L("need").Text=done+" / "+items.Length+"  项已就绪    ·    "+(stopped&&!Ready?"待确认 ":"需下载 ")+Size(estimate.Download);
            L("watch").Text="已省下载 "+Size(estimate.Saved)+"    ·    "+volume+" 安装预计新增 "+Size(estimate.Install)+
                (estimate.Linked>0?"    ·    可硬链接 "+Size(estimate.Linked):"");
            L("watch").ToolTip="安装估算不含下载、生成图片和临时文件。硬链接失败会复制模型，最多再占 "+Size(estimate.Linked)+"。";
            string note=Ready?(estimate.Shared?"直接复用 · 不复制环境或模型，生成结果保存到 Workspace\\output。":
                plan.PreferShared?"未满足直接复用条件，将在确认后独立部署。":"独立部署 · 画室使用独立的运行环境。"):
                (stopped?"已停止检测，保留已找到的文件。":skipped>0?"部分位置无法访问。":"")+
                (items.Any(i=>i.Status=="invalid")?"校验失败的文件会保留。":"")+"下载目录会自动复查。";
            Footer(note);
        }
    }
}

internal sealed class InstallSpace
{
    public long Download,Saved,Install,Linked;
    public bool Shared;
    internal static InstallSpace For(Plan p,Item[] items)
    {
        var result=new InstallSpace();
        if(Deploy.CanShare(p,items)){
            result.Shared=true;result.Saved=items.Sum(i=>i.Asset.Bytes);
            result.Install=15000000L;return result;
        }
        string drive=Path.GetPathRoot(p.Home);
        bool ntfs=false;
        try{ntfs=new DriveInfo(drive).DriveFormat=="NTFS";}catch(IOException){}catch(UnauthorizedAccessException){}
        bool newEngine=items.Any(i=>(i.Asset.Kind=="engine"||i.Asset.Kind=="plugin")&&i.Status!="installed");
        // Rounded up from the portable builds. Third-party runtimes can be larger.
        result.Install=(newEngine?(p.EngineId=="cu126"?6000000000L:8000000000L):0L)+15000000L;
        foreach(var it in items){
            if(it.Ready)result.Saved+=it.Asset.Bytes;
            else result.Download+=it.Asset.Bytes;
            if(it.Asset.Kind=="engine"||it.Asset.Kind=="plugin"||it.Status=="installed")continue;
            if(ntfs&&String.Equals(Path.GetPathRoot(it.Ready?it.Path:p.Downloads),drive,StringComparison.OrdinalIgnoreCase))
                result.Linked+=it.Asset.Bytes;
            else result.Install+=it.Asset.Bytes;
        }
        return result;
    }
}
