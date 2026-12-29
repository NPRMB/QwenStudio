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
    void BrowseResult(int offset)
    {
        if(Busy)return;
        int next=selectedPage[Mode]+offset;
        if(next<0 || next>=pages[Mode].Count)return;
        try
        {
            ShowFile(pages[Mode][next]);
            selectedPage[Mode]=next;
            UpdatePager();
        }
        catch(Exception ex){Say("图片读取失败  ·  "+ex.Message);}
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
        var response=json.Deserialize<Map>(await Post("prompt",Payload(runText,actualSeed,runImages)));
        job=(string)response["prompt_id"];
        Dive(0,true);
        pollDelay=0;
        Say(stage);
    }
    async void NextPicture()
    {
        job=null;
        sending=true;
        ordinal++;
        Fill(0);
        Refresh();
        try { await SubmitPicture(); }
        catch(Exception ex){ Finish("后续任务提交失败，已保存 "+ordinal+" 张  ·  "+ex.Message,false); }
        finally { sending=false; if(!closing)Refresh(); }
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
