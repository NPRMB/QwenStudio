using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Web.Script.Serialization;
internal sealed partial class Desk {
 static void Log(string s){Console.WriteLine(s);}
 static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);Thread.Sleep(8);}
 void UntilDone(){var sw=System.Diagnostics.Stopwatch.StartNew();while(TextWorking&&sw.ElapsedMilliseconds<15000)Pump();Pump();if(TextWorking)throw new Exception("timeout");}
 static string Reply(string content,string finish){
 var data=new JavaScriptSerializer().Serialize(new{choices=new[]{new{delta=new{content=content},finish_reason=finish}}});
 return "data: "+data+"\n\n"+(finish==null?"":"data: [DONE]\n\n");}
 static string Serve(TcpListener t,string res,int delay){
 using(var c=t.AcceptTcpClient())using(var s=c.GetStream()){
 s.ReadTimeout=6000;var h=new StringBuilder();int n;
 while((n=s.ReadByte())>=0){h.Append((char)n);if(h.ToString().EndsWith("\r\n\r\n"))break;}
 if(h.ToString().Contains("100-continue")){var cont=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");s.Write(cont,0,cont.Length);}
 int bytes=int.Parse(System.Text.RegularExpressions.Regex.Match(h.ToString(),@"(?i)Content-Length: (\d+)").Groups[1].Value);
 var body=new byte[bytes];for(int i=0;i<bytes;){int m=s.Read(body,i,bytes-i);if(m<1)throw new Exception("EOF");i+=m;}
 Thread.Sleep(delay);var resp=Encoding.UTF8.GetBytes(res);
 var header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\nContent-Length: "+resp.Length+"\r\n\r\n");
 s.Write(header,0,header.Length);s.Write(resp,0,resp.Length);
 return h.ToString()+Encoding.UTF8.GetString(body);}
 }
 Task<string> Mock(string data,int delay=20,int count=1){
 var t=new TcpListener(IPAddress.Loopback,0);t.Start();var url="http://127.0.0.1:"+((IPEndPoint)t.LocalEndpoint).Port+"/v1";
 DBox("dirOnlineUrlBox").Text=url;CommitRemoteSettingsFromUi();
 ApproveEndpoint(); modalPrimaryAction(); secretStore.SetSessionKey("sample_only_123");
 return Task.Run(()=>{try{string r="";for(int i=0;i<count;i++)r+=Serve(t,data,delay);return r;}finally{t.Stop();}});}
 void ProbeLayout(int w,int h){
 win.Width=w;win.Height=h;UpdateDirectorLayout();
 var e=(FrameworkElement)win.Content; e.Measure(new Size(w,h));e.Arrange(new Rect(0,0,w,h)); e.UpdateLayout();
 Log("layout "+w+"x"+h+" stage="+D<Border>("dirStagePane").ActualHeight+" feed="+D<ScrollViewer>("dirFeedScroll").ActualHeight+" input="+dirInput.ActualHeight+" candidate="+Box("polishCandidate").ActualHeight+" apply="+B("polishApply").ActualWidth);
 }

 static void CheckBeta(bool condition,string label)
 {
    if (!condition) throw new Exception("Beta3 regression: "+label);
    Console.WriteLine("PASS beta3 "+label);
 }
 public static void RegressionSuite()
 {
    var old = StudioSetup.Active;
    var sync = SynchronizationContext.Current;
    try {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var rig=new Rig{Gpu="NVIDIA GeForce GTX 1070",VramMB=8192,RamMB=24576,CudaVersion=12090,Supported=true,Fingerprint="sim"};
        var p=Catalog.Recommend(rig);
        p.Home=Path.Combine(StudioSetup.AppDir,"qa-"+Guid.NewGuid().ToString("N").Substring(0,8));
        StudioSetup.Active=p;
        Directory.CreateDirectory(StudioSetup.Config);
        using(var d=new Desk()) d.AuditUi();
        using(var d=new Desk()) {
            d.Init(); d.EnsureDirectorLoaded();
            CheckBeta(!d.OnboardingOpen && !d.FeatureGuideOpen,"no duplicate upgrade wizard on restart");
        }
    } finally { StudioSetup.Active=old; SynchronizationContext.SetSynchronizationContext(sync); }
 }
 void AuditUi()
 {
    Init(); EnsureDirectorLoaded();
    CheckBeta(OnboardingOpen,"pre-director home opens introduction");
    CompleteOnboardingOnline();
    CheckBeta(FeatureGuideOpen && !OnboardingOpen,"first activation opens tutorial");
    CloseFeatureGuide();ShowFeatureGuide();CloseFeatureGuide();
    DBox("dirOnlineModelBox").Text="demo";
    var req=Mock(Reply("partial",null));
    dirInput.Text="unique-first"; SendDirectorTurn(DirectorActionKind.Normal,false); UntilDone();
    CheckBeta(dirInput.Text=="unique-first" && directorSession.State.History.Count==0,"05 first EOF retains input");
    req=Mock(Reply("1. 温和\n2. 强烈\n3. 中等","stop"));dirInput.Text="fruit";
    SendDirectorTurn(DirectorActionKind.Proposal,false);UntilDone();
    var st=directorSession.State;
    var prev=st.History.Last().UserText;
    directorSession.ChooseProposal("1");directorSession.ChooseProposal("2");UpdateDirectorActionStates();
    CheckBeta(st.Intensity==3 && st.IntensitySource==IntensitySourceKind.ProposalInherited,"13 reselect auto tier");
    ApplyDirectorDraftToStudio(false);
    CheckBeta(!DB("dirApplyBtn").IsEnabled && Box("prompt").Text=="" && DirectorOpen,"04 no raw proposals in studio");
    ToggleConfirmLatestDraft();
    CheckBeta(st.ConfirmedDraft==st.SelectedProposal && !st.ConfirmedDraft.Contains("1."),"04 only selected proposal confirmed");
    req=Mock(Reply("1. Apple\n2. Pear\n3. Lime","stop"));RetryLastDirectorTurn();UntilDone();
    CheckBeta(st.History.Last().UserText==prev,"10 proposal retry expanded once");
    req=Mock(Reply("final","stop"));dirInput.Text="unique-final-instruction";SendDirectorTurn(DirectorActionKind.FinalDraft,false);UntilDone();
    CheckBeta(req.IsCompleted && req.Result.Contains("unique-final-instruction"),"05 final instruction delivered");
    req=Mock(Reply("answer","stop"),100,2);dirInput.Text="compare now";RunDirectorCompare("系统");dirInput.Text="next question";
    directorSettings.OnlineBaseUrl="http://127.0.0.1:1/v1";
    UntilDone();
    CheckBeta(req.IsCompleted && activeCompareResult.Candidates.All(c=>!c.Incomplete) && !remoteClient.IsReady,"01 comparison pinned to approved endpoint");
    CheckBeta(dirInput.Text=="next question","05 compare preserves next message");
    NewDirectorSession();
    req=Mock(Reply("director draft","stop"),150);Box("prompt").Text="original";dirInput.Text="request";
    SendDirectorTurn(DirectorActionKind.Normal,false);CloseDirector();Box("prompt").Text="new CHANGE";OpenDirector(false);
    ProbeLayout(1180,800);
    CheckBeta(activeDirStreamBox!=null&&activeDirStreamBox.IsDescendantOf(dirView),"12 stream survives reopen");
    UntilDone();ApplyDirectorDraftToStudio(false);
    CheckBeta(DirectorModalOpen && Box("prompt").Text=="new CHANGE","06 stale director requires confirmation");
    CloseDirectorModal();CloseDirector();
    req=Mock(Reply("half","length"));Box("prompt").Text="original-A";RunInlinePolish(false);UntilDone();
    CheckBeta(!B("polishApply").IsEnabled && CanContinuePolish,"09 cut blocked");
    req=Mock(Reply(" joined","stop")); RunInlinePolish(true,true); UntilDone();
    CheckBeta(B("polishApply").IsEnabled && polishCandidateText.Contains("half") && polishCandidateText.Contains("joined"),"09 inline continuation");
    SwitchMode(true); CheckBeta(At<Border>("polishCard").Visibility==Visibility.Collapsed,"06 isolate edit candidate");
    SwitchMode(false); CheckBeta(polishCandidateText.Contains("joined") && At<Border>("polishCard").Visibility==Visibility.Visible,"06 restore text candidate");
    Box("prompt").Text="later-B";req=Mock(Reply("rewritten","stop"));RunInlinePolish(true);UntilDone();
    CheckBeta(polishIsStale && req.IsCompleted && req.Result.Contains("original-A"),"06 retry retains original revision");
    req=Mock(Reply("fresh","stop"));RunInlinePolish(false);UntilDone();ApplyPolishCandidate();
    CheckBeta(Box("prompt").Text=="fresh","06 current polish applies");
    req=Mock(Reply("cut",null));Box("prompt").Text="third-C";RunInlinePolish(false);UntilDone();
    CheckBeta(!B("polishApply").IsEnabled && B("polishRestore").Visibility==Visibility.Collapsed,"09 EOF and old restore blocked");
    OpenDirector(false);
    ShowDirectorBanner("正在准备推理…",false);
    ProbeLayout(928,664);Pump();
    CheckBeta(D<ScrollViewer>("dirFeedScroll").ActualHeight>140 && DB("dirControlsToggle").ActualWidth>30,"07 narrow feed and controls accessible");
    dirInput.Text="one\ntwo\nthree\nfour\nfive\nsix";ProbeLayout(928,664);
    CheckBeta(D<ScrollViewer>("dirFeedScroll").ActualHeight>90,"07 multiline narrow layout");
    DBox("dirOnlineUrlBox").Text="https://demo.invalid/v1?key=EXAMPLE_ONLY";CommitRemoteSettingsFromUi();
    CheckBeta(!File.ReadAllText(DirectorSettings.FilePath(StudioSetup.Config)).Contains("EXAMPLE_ONLY") && !remoteClient.IsReady,"18 url secret rejected");
    var bound = new SecretStore(StudioSetup.Config);
    bound.Bind("https://one.invalid/v1/chat/completions");
    bound.SavePersistedKey("test-credential");
    bound.Bind("https://two.invalid/v1/chat/completions");
    CheckBeta(!bound.HasEffectiveKey,"01 encrypted credential bound to original endpoint");
    bound.Bind("https://one.invalid/v1/chat/completions");
    CheckBeta(bound.GetEffectiveKey()=="test-credential","01 endpoint key restored only on original service");
    bound.ClearAllKeys();
    string fakeDir=Path.Combine(StudioSetup.Home,"invalid");Directory.CreateDirectory(Path.Combine(fakeDir,"cuda"));
    File.WriteAllBytes(Path.Combine(fakeDir,"cuda","llama-server.exe"),new byte[]{0});
    var fakeScan=TextAssets.VerifyFull(StudioSetup.Home,"",fakeDir,fakeDir,null,CancellationToken.None);
    CheckBeta(!fakeScan.AnyRuntimeReady,"08 invalid executable rejected");
    string onlyZip=Path.Combine(fakeDir, TextAssets.LoadManifest().RuntimePacks.First().Name);
    File.WriteAllBytes(onlyZip,new byte[]{1});
    var zipScan=TextAssets.ProbeQuick(StudioSetup.Home,"",fakeDir,fakeDir);
    CheckBeta(!zipScan.AnyRuntimeReady && zipScan.Items.Any(it=>it.Status=="local"),"17 ZIP alone is not a runnable backend");
    var savedScan=cachedTextScan;
    cachedTextScan=new TextEnvironmentScan { WeightsReady=true,ModelsRoot=Path.Combine(fakeDir,"Qwen4"),AnyRuntimeReady=true,RuntimeRoot=Path.Combine(fakeDir,"runtime") };
    CheckBeta(!ScanPickedAsync(fakeDir,StudioSetup.Home,"",true).Result.AnyRuntimeReady,"15 selecting an invalid runtime cannot use global fallback");
    cachedTextScan=savedScan;
    req=Mock(Reply("<think>DEMO</think>text","stop"));dirInput.Text=@"C:\Users\DEMO\image.png sk-SAMPLE0000000";SendDirectorTurn(DirectorActionKind.Normal,false);UntilDone();
    CheckBeta(directorSession.LatestDraftText=="text","20 thought filtered");
    string export=Path.Combine(StudioSetup.Home,"privacy.json");
    DirectorSnapshot.WriteExportJson(export,directorSession.LastRequests,true);
    CheckBeta(!File.ReadAllText(export).Contains("sk-SAMPLE")&&!File.ReadAllText(export).Contains("image.png"),"19 private export");
    directorSession.ConfirmLatest();directorSession.CommitManualContinue(" extra","abc","stop");
    CheckBeta(st.ConfirmedDraftId!=st.History.Last().DraftId && st.ConfirmedDraft=="text","14 continuation has new identity");
    NewDirectorSession();SwitchMode(true);directorSession.SetMode(DirectorMode.TextToImage);directorSession.CommitNormalTurn("x","text-mode-result","id","stop",DirectorActionKind.Normal,false,false);
    job="simulated";SyncDirectorControlsFromSession();ApplyDirectorDraftToStudio(false);
    CheckBeta(!DB("dirApplyBtn").IsEnabled&&Box("prompt").Text!="text-mode-result","06 busy blocks cross mode application");job=null;
    DBox("dirTopPBox").Text="0.001";CommitSamplingFromUi();SyncSamplingBoxes();
    CheckBeta(DBox("dirTopPBox").Text=="0.001"&&CommitSamplingFromUi()=="","23 sampling precision");
    DBox("dirCustomLength").Text="250";DBox("dirCustomLength").Text="2500";
    CheckBeta(!ValidateLength(),"24 bad length rejected");DBox("dirCustomLength").Clear();
    var scan=new TextEnvironmentScan{WeightsReady=true,AnyRuntimeReady=true};
    directorSettings.RepairLora=true;CheckBeta(!LocalReady(scan),"16 missing repair not ready");
    directorSettings.RepairLora=false;CheckBeta(LocalReady(scan),"16 repair optional when disabled");
    directorSettings.Enabled=false;CheckBeta(IsActiveProviderUnconfigured()&&GetCachedOrQuickAssets()==null,"25 disabled");
    directorSettings.Enabled=true;
    online=false;UpdateDirectorActionStates();online=true;Refresh();
    CheckBeta(DB("dirApplyGenBtn").IsEnabled,"21 image state refresh");online=false;
    coordinator.Dispose();
    var local=new FakeTextClient(){IsReady=true};ITextInferenceClient current=local;
    coordinator=new InferenceCoordinator(()=>false,()=>false,null,()=>current,()=>directorSettings);
    coordinator.StateChanged+=OnCoordinatorStateChanged;
    coordinator.RunTextOperationAsync(true,(id,client,ct)=>Task.FromResult(1),CancellationToken.None).GetAwaiter().GetResult();
    current=remoteClient;SwitchProvider(true);req=Mock(Reply("late","stop"),450);dirInput.Text="cancel test";SendDirectorTurn(DirectorActionKind.Normal,false);
    for(int i=0;i<8;i++)Pump();
    CancelActiveTextUi();UntilDone();
    CheckBeta(coordinator.TextState==TextEngineState.Ready && !TextWorking && DB("dirSend").IsEnabled,"03 cancel online while local warm");
 }
}