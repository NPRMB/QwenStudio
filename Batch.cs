using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class Desk
{
    readonly List<string>[] pages={new List<string>(),new List<string>()};
    readonly int[] selectedPage={0,0};
    string runText;
    string[] runImages;
    int ordinal;
    long firstSeed;
    void UpdatePager()
    {
        int count=pages[Mode].Count;
        At<Border>("pager").Visibility=count>1 && !showingOriginal && job==null && !sending ? Visibility.Visible:Visibility.Collapsed;
        L("pageNo").Text=(selectedPage[Mode]+1)+" / "+count;
        B("prevResult").IsEnabled=selectedPage[Mode]>0;
        B("nextResult").IsEnabled=selectedPage[Mode]<count-1;
    }
    bool BrowseResult(int offset)
    {
        if(sending || job!=null || ProOpen || DirectorOpen || showingOriginal || At<Grid>("scrim").Visibility==Visibility.Visible)return false;
        int next=selectedPage[Mode]+offset;
        if(next<0 || next>=pages[Mode].Count)return false;
        try
        {
            int prior=selectedPage[Mode];
            selectedPage[Mode]=next;
            try { ShowFile(pages[Mode][next]); }
            catch { selectedPage[Mode]=prior; UpdatePager(); throw; }
            if(At<Grid>("zoom").Visibility==Visibility.Visible)
                At<Image>("zoomImage").Source=At<Image>("preview").Source;
            return true;
        }
        catch(Exception ex){Say("图片读取失败  ·  "+ex.Message);return true;}
    }
    void ClearDraft()
    {
        At<Border>("draftLayer").Visibility=Visibility.Collapsed;
        At<Image>("draftImage").Source=null;
    }
    void ReceiveDraft(byte[] data)
    {
        if(win.Dispatcher.HasShutdownStarted)return;
        win.Dispatcher.BeginInvoke(new Action(()=>{
            if(closing || !tune.Preview || job==null || cancelling)return;
            try
            {
                var img=new BitmapImage();
                using(var stream=new MemoryStream(data,false))
                {
                    img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.StreamSource=stream;img.EndInit();
                }
                img.Freeze();
                At<Image>("draftImage").Source=img;
                At<Border>("draftLayer").Visibility=Visibility.Visible;
            }
            catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
        }));
    }
    async Task SubmitPicture()
    {
        idlePolls=0;
        stage="等待执行…";
        actualSeed=firstSeed+ordinal;
        ClearDraft();
        // ComfyUI accepts a canonical UUID chosen by the client, so a lost response can be traced.
        int run=runSerial;
        string id=Guid.NewGuid().ToString();
        pendingJob=id;
        bool lost=false;
        try
        {
            var response=json.Deserialize<Map>(await Post("prompt",Payload(runText,actualSeed,runImages,id),30));
            id=(string)response["prompt_id"];
        }
        catch(OperationCanceledException){lost=true;}
        catch(System.Net.Http.HttpRequestException){lost=true;}
        catch(IOException){lost=true;}
        if(closing || run!=runSerial)return;
        if(lost && launched && !backend.Running)
        {
            Finish("服务已退出，任务中断",false);
            Fault("ComfyUI 已退出，请查看日志或重试");
            return;
        }
        job=id;
        pendingJob=null;
        confirming=lost;
        idlePolls=0;
        Dive(0,true);
        pollDelay=0;
        Say(lost?"提交响应超时，正在核对任务，不会重复提交…":stage);
    }
    async void NextPicture()
    {
        job=null;
        pendingJob="";
        sending=true;
        ordinal++;
        Fill(0);
        Refresh();
        int run=runSerial;
        try { await SubmitPicture(); }
        catch(Exception ex){ if(run==runSerial)Finish("后续任务提交失败，已保存 "+ordinal+" 张  ·  "+ex.Message,false); }
        finally { if(run==runSerial)sending=false; if(!closing)Refresh(); }
    }
    void PictureReady(string path)
    {
        ClearDraft();
        ShowFile(path);
        if(ordinal==0)pages[Mode].Clear();
        pages[Mode].Add(path);
        selectedPage[Mode]=pages[Mode].Count-1;
        if(!cancelling && !closing && ordinal+1<tune.Copies){NextPicture();return;}
        Finish(tune.Copies>1?"已保存 "+(ordinal+1)+" 张   ·   起始种子 "+firstSeed:"生成完成   ·   种子 "+actualSeed,true);
    }
}
