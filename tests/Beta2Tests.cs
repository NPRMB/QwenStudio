using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed partial class Desk
{
    public static void OnlyBeta2()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var p=Catalog.Recommend(new Rig{Gpu="NVIDIA GeForce GTX 1070",VramMB=8192,RamMB=24576,CudaVersion=12090,Supported=true,Fingerprint="sim"});
        p.Home=Path.Combine(StudioSetup.AppDir,"beta2-"+Guid.NewGuid().ToString("N").Substring(0,6));
        StudioSetup.Active=p;
        Directory.CreateDirectory(StudioSetup.Config);
        Wizard.AuditBeta2(p);
        using(var d=new Desk())d.AuditBeta2();
    }

    void AuditBeta2()
    {
        Init(); EnsureDirectorLoaded(); CompleteOnboardingOnline(); CloseFeatureGuide();
        DBox("dirOnlineModelBox").Text="test";
        string shortText="雨夜车站";
        var parser=new SseParser();
        var heartbeat=System.Text.Encoding.UTF8.GetBytes(": keepalive\n\n");
        parser.Feed(heartbeat,0,heartbeat.Length);
        CheckV4(parser.ProgressFrames==0,"heartbeats cannot mask a stalled gateway");
        var thinking=System.Text.Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"hidden\"}}]}\n\n");
        var chunks=parser.Feed(thinking,0,thinking.Length);
        CheckV4(parser.ProgressFrames==1 && chunks.All(c=>String.IsNullOrEmpty(c.Delta)),"slow reasoning counts as progress without disclosure");
        var journal=new DraftStream();
        journal.Append("站台上的红衣旅人");
        journal.Next();
        journal.Append("plan</think> 站台上的红衣旅人从雨中走来");
        CheckV4(journal.CleanText()=="站台上的红衣旅人从雨中走来","multiple interrupted streams keep the first part once");
        CheckV4(PolishText.FreshPart(shortText,shortText)=="","short exact echo rejected");
        CheckV4(PolishText.FreshPart("red"," door")==" door","short English boundary preserved");
        CheckV4(SseParser.CleanReply("plan</think> answer")=="answer" && SseParser.CleanReply("plan </think>answer")=="answer","orphan space variants");
        CheckV4(SseParser.CleanReply("标签 </think> 的说明")=="标签 </think> 的说明","literal mention preserved");
        CheckV4(PolishText.Review("图二","**摄影参数**：35mm，").Contains("额外说明"),"local review hints");
        One("original","stop"); dirInput.Text="request"; SendDirectorTurn(DirectorActionKind.Normal,false); UntilDone();
        ToggleConfirmLatestDraft();
        var state=directorSession.State;
        string pinned=state.ConfirmedDraftId;
        One("filtered","content_filter"); RetryLastDirectorTurn(); UntilDone();
        CheckV4(state.ConfirmedDraftId==pinned && state.History.Count==1 && state.History[0].AssistantText=="original","filter preserves confirmed original");
        CheckV4(directorSession.Displayed.AssistantText=="filtered" && !DB("dirApplyBtn").IsEnabled && !DB("dirContinueBtn").IsEnabled,"filtered card cannot apply or continue");
        directorSession.DropFragment();
        One(shortText,"length"); RetryLastDirectorTurn(); UntilDone();
        CheckV4(directorSession.Fragment!=null && state.ConfirmedDraftId==pinned && DB("dirContinueBtn").IsEnabled,"cut retry isolated");
        One(shortText,"stop"); SendDirectorTurn(DirectorActionKind.ManualContinue,false); UntilDone();
        CheckV4(directorSession.Fragment!=null && directorSession.Fragment.AssistantText==shortText && !DB("dirApplyBtn").IsEnabled,"echo keeps incomplete state");
        One("，灯光昏黄。","stop"); SendDirectorTurn(DirectorActionKind.ManualContinue,false); UntilDone();
        CheckV4(directorSession.Fragment==null && state.History.Count==1 && state.History[0].AssistantText=="雨夜车站，灯光昏黄。","continuation replaces intended draft");
        CheckV4(state.History.Last().Alternatives.Single().DraftId==pinned,"former draft recoverable");
        One("new fragment",null);dirInput.Text="second";SendDirectorTurn(DirectorActionKind.Normal,false);UntilDone();
        CheckV4(state.History.Count==1 && directorSession.Displayed.AssistantText=="new fragment" && !DB("dirApplyGenBtn").IsEnabled,"EOF does not target old draft");
        var wire=One(" end","stop"); SendDirectorTurn(DirectorActionKind.ManualContinue,false);UntilDone();
        CheckV4(state.History.Last().AssistantText=="new fragment end" && wire.Result[0].Contains("new fragment") && !wire.Result[0].Contains("original"),"resume only chosen draft");
        string name=directorSession.ChooseVersion(0,pinned,promptCatalog.CaptureSnapshot(true).Hashes);
        CheckV4(name!="" && state.History.Count==1 && state.History[0].DraftId==pinned,"earlier version forks");
        CheckV4(directorSession.RestoreBranch(name,promptCatalog.CaptureSnapshot(true).Hashes).Restored && state.History.Count==2,"later conversation restorable");
        for(int i=0;i<10;i++)directorSession.CommitNormalTurn("input","v"+i,"id","stop",DirectorActionKind.Normal,false,true);
        CheckV4(state.History.Last().Alternatives.Count==7,"eight versions max");
        CloseDirector();
        Polish("draft","candidate","stop");
        Host(t=>Answer(t,"400 Bad Request",0,"{\"error\":{\"message\":\"bad model\"}}"));
        Box("prompt").Text="something different";RunInlinePolish(false);UntilDone();
        CheckV4(B("previousDeck").Visibility==Visibility.Visible,"failed new group retains previous");
        B("previousDeck").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckV4(polishCandidateText=="candidate" && polishIsStale,"return never replaces typed text");
        ShowPolishDiff();bool prior=editing;SwitchMode(!editing);
        CheckV4(DiffOpen && editing==prior && At<Grid>("diffOverlay").GetValue(Grid.RowSpanProperty).Equals(3),"modal shields mode switch");
        B("diffToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string lhs=String.Concat(L("leftText").Inlines.OfType<System.Windows.Documents.Run>().Select(x=>x.Text));
        string rhs=String.Concat(L("rightText").Inlines.OfType<System.Windows.Documents.Run>().Select(x=>x.Text));
        Console.WriteLine("Diff UI: ["+lhs+"] ["+rhs+"] "+splitDiff);
        CheckV4(rhs=="candidate" && lhs=="draft" && splitDiff,"side-by-side text preserved");
        ClosePolishDiff();
        var responses=Host(t=>Answer(t,"405 Method Not Allowed",0,"{}"),
            t=>Answer(t,"400 Bad Request",0,"{\"error\":{\"message\":\"Unsupported parameter: max_tokens. Use max_completion_tokens\"}}"),
            t=>Answer(t,"200 OK",0,"{}"),t=>Answer(t,"200 OK",0,Reply("cached","stop")));
        var test=remoteClient.TestConnectionAsync(CancellationToken.None).GetAwaiter().GetResult();
        CheckV4(test.Success,"probe adapts max completion tokens");
        Box("prompt").Text="test";RunInlinePolish(false);UntilDone();
        CheckV4(responses.Result[3].Contains("max_completion_tokens") && polishCandidateText=="cached","endpoint compatibility shared across clients");
        var clean=Polish("another service","ok","stop");
        CheckV4(!clean.Contains("max_completion_tokens"),"endpoint isolation");
        NewDirectorSession();
        var hold=Host(t=>Answer(t,"200 OK",800,Reply("visible-part",null),Reply("late-part","stop")));
        dirInput.Text="slow reply";
        SendDirectorTurn(DirectorActionKind.Normal,false);
        var sw=System.Diagnostics.Stopwatch.StartNew();
        while(TextWorking && (activeDirStreamBox==null || !activeDirStreamBox.Text.Contains("visible-part")) && sw.ElapsedMilliseconds<3000)Pump();
        CancelActiveTextUi();UntilDone();
        CheckV4(directorSession.Fragment!=null && directorSession.Fragment.AssistantText=="visible-part" && !DB("dirApplyBtn").IsEnabled,"stop saves only the visible fragment");
        directorSession.DropFragment();
        var compare=Host(t=>Answer(t,"200 OK",0,Reply("cut-a",null)),t=>Answer(t,"200 OK",0,Reply("full-b","stop")));
        dirInput.Text="compare"; RunDirectorCompare("系统"); UntilDone();
        CheckV4(compare.IsCompleted && activeCompareResult.Candidates[0].Incomplete && activeCompareResult.Candidates[0].Text=="cut-a" && !DB("dirApplyBtn").IsEnabled,"interrupted comparison safe");
        directorSession.HoldCompare(activeCompareResult,activeCompareResult.Candidates[0]);
        activeCompareResult=null;
        One("-continued","stop"); SendDirectorTurn(DirectorActionKind.ManualContinue,false);UntilDone();
        CheckV4(directorSession.LatestDraftText=="cut-a-continued","continue one comparison candidate");
        hold.Wait(2000);
    }
}

internal static partial class Wizard
{
    internal static void AuditBeta2(Plan plan)
    {
        new Guide(plan).AuditPage();
    }

    sealed partial class Guide
    {
        void Expect(bool ok,string label)
        {
            if(!ok)throw new Exception("Wizard: "+label);
            Console.WriteLine("PASS wizard "+label);
        }

        void PageShot(string name,int width,int height)
        {
            win.Width=width; win.Height=height;
            var content=(FrameworkElement)win.Content;
            for(int i=0;i<3;i++) {
                win.UpdateLayout();
                var frame=new DispatcherFrame();
                win.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(12);
            }
            Expect(UI<Grid>("directorPage").ActualHeight>200 && B("chooseLater").ActualWidth>120 && B("next").ActualHeight>20,name+" visible choices and navigation");
            string output=Environment.GetEnvironmentVariable("QWENSTUDIO_QA_SHOTS");
            if(String.IsNullOrWhiteSpace(output))return;
            foreach(int scale in new[]{100,125,150}){
                int w=(int)Math.Ceiling(content.ActualWidth*scale/100),h=(int)Math.Ceiling(content.ActualHeight*scale/100);
                var image=new RenderTargetBitmap(w,h,96*scale/100,96*scale/100,PixelFormats.Pbgra32);
                image.Render(content);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                using(var file=File.Create(Path.Combine(output,name+"-"+scale+".png")))encoder.Save(file);
            }
        }

        internal void AuditPage()
        {
            win.ShowActivated=false;win.ShowInTaskbar=false;win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=-8000;win.Top=-8000;
            SetStep(2);win.Show();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(directorScanning && watch.Elapsed.TotalSeconds<25) {
                var frame=new DispatcherFrame();
                win.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                Dispatcher.PushFrame(frame);Thread.Sleep(15);
            }
            Expect(directorScan!=null && stages.Length==5 && UI<ScrollViewer>("body").Visibility==Visibility.Collapsed,"independent stage");
            PageShot("local",996,738); PageShot("small",835,564);
            string isolated=Path.Combine(plan.Home,"empty");
            Directory.CreateDirectory(isolated);
            var emptyScan=TextAssets.ProbeQuick(plan.Home,isolated,isolated,isolated);
            editingPage=true;
            Box("directorFolder").Text="";
            Box("runtimeFolder").Text="";
            editingPage=false;
            RenderDirectorScan(emptyScan,false);
            Expect(Recommended(emptyScan).Count()==5 && L("directorEstimate").Text.Contains("25.02 GB"),"missing size includes matching CUDA pair");
            PageShot("missing",996,738);
            SelectSetup(1);PageShot("online",996,738);
            Box("wizardUrl").Text="http://127.0.0.1:8123/v1";
            UI<CheckBox>("wizardConsent").IsChecked=true;UpdateConsent();
            UI<PasswordBox>("wizardKey").Password="testonly";
            Box("wizardUrl").Text="http://127.0.0.1:8124/v1";
            Expect(UI<PasswordBox>("wizardKey").Password=="" && !UI<PasswordBox>("wizardKey").IsEnabled,"changing host clears approval and key");
            SelectSetup(0); SelectSetup(2);PageShot("later",835,564);
            Expect(!directorScanning && B("next").IsEnabled,"skipping cancels scan without blocking");
            ApplyOptionalDirectorSetupAsync(CancellationToken.None).GetAwaiter().GetResult();
            var saved=DirectorSettings.Load(Path.Combine(plan.Home,"Config"));
            Expect(!saved.Enabled && saved.OnboardingCompleted,"defer does not reopen on startup");
            SetStep(4);
            L("readyGpu").Text="NVIDIA GeForce GTX 1070";
            L("readyModel").Text="Qwen-Image 2.1 Turbo   ·   Q4_K_M   ·   1024 × 1024";
            L("directorSummary").Text="已跳过，可在画室内随时启用。";
            B("quickHelp").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(L("quickGuide").Visibility==Visibility.Visible && B("next").Content.ToString()=="进入画室","ready screen guide");
            var existing=DirectorSettings.Load(Path.Combine(plan.Home,"Config"));
            existing.Provider="remote";
            existing.Enabled=true;
            existing.OnlineModel="saved-model";
            DirectorSettings.Save(Path.Combine(plan.Home,"Config"),existing);
            directorHome=null;
            SetStep(2);
            Expect(directorChoice==1 && Box("wizardModel").Text=="saved-model","upgrade retains selected remote provider");
            win.Close();
        }
    }
}
