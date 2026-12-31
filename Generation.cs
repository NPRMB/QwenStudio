using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal sealed partial class Desk
{
    readonly string clientId = Guid.NewGuid().ToString("N");
    readonly string template = ReadResource("workflow.json");
    readonly string editable = ReadResource("workflow-ui.json");
    readonly HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(StudioSetup.PortBase), Timeout = TimeSpan.FromSeconds(30)
    };
    readonly Stopwatch elapsed = new Stopwatch(), startup = new Stopwatch();
    LiveProgress live;
    bool online, owned, waiting, polling, sending, cancelling, failed, launched, imageHandoffPending;
    CancellationTokenSource handoffCts;
    int queue, idlePolls, pollDelay, faults;
    string job, pendingJob, stage;
    long actualSeed;

    bool ImageBusyForCoordinator { get { return sending || job != null || queue > 0 || cancelling || confirming; } }
    bool IsComfyOwnedAndIdle { get { return online && owned && backend.OwnsListener && !ImageBusyForCoordinator; } }

    async Task TryFreeComfyVramAsync(CancellationToken token)
    {
        if (!IsComfyOwnedAndIdle) return;
        try
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                linked.CancelAfter(TimeSpan.FromSeconds(3));
                using (var data = new StringContent("{\"unload_models\":true,\"free_memory\":true}", Encoding.UTF8, "application/json"))
                using (var r = await http.PostAsync("free", data, linked.Token).ConfigureAwait(false))
                {
                    // Best-effort VRAM release on owned ComfyUI only; never kills ComfyUI.
                }
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine("TryFreeComfyVram: " + ex.Message); }
    }

    static Map M(object x) { return (Map)x; }
    static Map Inputs(Map graph, string id) { return M(M(graph[id])["inputs"]); }
    static string Clock(TimeSpan time) { return ((int)time.TotalMinutes).ToString("00") + ":" + time.Seconds.ToString("00"); }
    async Task<Map> Get(string path)
    {
        using (var limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(7)))
        using (var r = await http.GetAsync(path, limit.Token))
        {
            r.EnsureSuccessStatusCode();
            return json.Deserialize<Map>(await r.Content.ReadAsStringAsync());
        }
    }

    async Task<string> Post(string path, string body, int seconds = 7)
    {
        using (var data = new StringContent(body, Encoding.UTF8, "application/json"))
        using (var limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
        using (var r = await http.PostAsync(path, data, limit.Token))
        {
            string result = await r.Content.ReadAsStringAsync();
            if (!r.IsSuccessStatusCode)
                throw new InvalidOperationException("HTTP " + (int)r.StatusCode + "  " + result.Substring(0, Math.Min(800, result.Length)));
            return result;
        }
    }

    void Boot()
    {
        if (polling || closing || sending || job != null) return;
        failed = online = owned = false;
        waiting = true;
        faults = queue = pollDelay = 0;
        elapsed.Reset();
        startup.Restart();
        Fill(0);
        L("gpu").Text = "正在准备本机服务";
        try
        {
            if (!backend.Running) backend.Start();
            launched = backend.Running;
            Say(launched ? "正在加载 ComfyUI 和模型节点…" : "正在连接已有的本机服务…");
        }
        catch (Exception ex) { Fault(ex.Message); }
        Tick();
    }

    void Fault(string error)
    {
        failed = true;
        online = waiting = false;
        startup.Stop();
        L("gpu").Text = "本机端口 "+Backend.Port;
        Say(error);
        Refresh();
    }

    void Refresh()
    {
        bool active = sending || job != null;
        LayoutTheme();
        SetAmbient();
        SetDigits(Clock(elapsed.Elapsed));
        L("state").Text = online ? (owned ? "●  本机服务已就绪" : "●  已连接外部服务")
            : failed ? "●  连接失败" : (waiting ? "●  启动中" : "●  正在重连");
        L("state").ToolTip = online && !owned ? "退出画室时会保留独立启动的 ComfyUI" : "关闭画室时自动退出自有服务";
        L("state").Foreground = Tone(online ? "mint" : "warning");
        L("emptyTitle").Text = active ? "正在生成…" : "等待生成";
        if (!online) At<System.Windows.Controls.Border>("vramRail").Visibility = Visibility.Collapsed;
        B("retry").Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        B("logs").Visibility = failed && File.Exists(log) ? Visibility.Visible : Visibility.Collapsed;
        UpdatePager();
        B("advanced").IsEnabled=B("changeCustom").IsEnabled=!active && !imageHandoffPending;
        B("manage").IsEnabled=!active && !imageHandoffPending && !TextWorking;
        B("generate").IsEnabled = online && !active && !imageHandoffPending && !closing && !loadingRefs;
        B("generate").Content = imageHandoffPending ? "释放显存…" : sending ? "正在提交…" : job != null ? (cancelling ? "正在取消…" : (Animate ? "生成中…" : "生成中   " + Clock(elapsed.Elapsed)))
            : waiting ? "正在启动…" : loadingRefs ? "正在读取图片…" : editing ? "开始编辑" : "生成图片";
        At<System.Windows.Controls.StackPanel>("modes").IsEnabled = !active && !imageHandoffPending && !DirectorOpen && At<System.Windows.Controls.Grid>("zoom").Visibility != Visibility.Visible;
        At<System.Windows.Controls.StackPanel>("refs").IsEnabled = !active && !imageHandoffPending && !loadingRefs;
        B("again").IsEnabled = !active && !imageHandoffPending;
        At<System.Windows.Controls.CheckBox>("follow").IsEnabled = !active && !imageHandoffPending;
        At<System.Windows.Controls.Panel>("resolutions").IsEnabled = !active && !imageHandoffPending;
        At<System.Windows.Controls.Panel>("sizes").IsEnabled = !active && !imageHandoffPending;
        if(tune.Copies>1 && active) B("generate").Content=Convert.ToString(B("generate").Content)+"   "+(ordinal+1)+"/"+tune.Copies;
        B("cancel").Visibility = job != null ? Visibility.Visible : Visibility.Collapsed;
        B("cancel").IsEnabled = !cancelling;
        ShowOutage();
        UpdateTaskbar();
        RefreshDirectorImageStatus();
        L("time").Text = waiting ? "启动  " + Clock(startup.Elapsed)
            : active ? "种子  " + actualSeed : elapsed.ElapsedMilliseconds > 0 ? "耗时  " + Clock(elapsed.Elapsed)
            : SamplingLabel();
    }

    void Tick()
    {
        if (closing) return;
        Refresh();
        if (restartPending)
        {
            if (polling || sending || job != null) return;
            restartPending = false;
            Boot();
            return;
        }
        if (polling || failed) return;
        if (launched && !backend.Running)
        {
            if (job != null || sending) Finish("服务已退出，任务中断", false);
            Fault("ComfyUI 已退出，请查看日志或重试");
            return;
        }
        if (pollDelay-- > 0) return;
        if (waiting && !backend.OwnsListener)
        {
            if (startup.Elapsed.TotalSeconds > 100)
                Fault("启动时间较长，请查看日志后重试");
            return;
        }
        Poll();
    }

    async void Poll()
    {
        polling = true;
        try
        {
            if (!backend.OwnsListener) throw new IOException("画室专用端口不可用");
            var stats = await Get("system_stats");
            var status = await Get("prompt");
            if (closing) return;
            if (!M(stats["system"]).ContainsKey("comfyui_version")) throw new Exception("无法识别 ComfyUI 版本");
            queue = Convert.ToInt32(M(status["exec_info"])["queue_remaining"]);
            var device = M(((IList)stats["devices"])[0]);
            double free = Convert.ToDouble(device["vram_free"]) / 1073741824;
            double total = Convert.ToDouble(device["vram_total"]) / 1073741824;
            string name = device["name"].ToString().Replace("cuda:0 NVIDIA GeForce ","").Split(':')[0].Trim();
            DisplayMemory(name, free, total);
            if (!online)
            {
                owned = backend.OwnsListener;
                if (live == null) { live = new LiveProgress(clientId, Progress); live.Preview=ReceiveDraft; live.Start(); }
                startup.Stop();
                waiting = false;
                online = true;
                EndOutage();
                Say(job != null ? stage : "准备就绪");
            }
            faults = 0;
            if (job != null)
            {
                string id = job;
                if (cancelPending) { cancelPending = false; await SendCancel(id); }
                var history = await Get("history/" + id);
                if (closing || job != id) return;
                if (history.ContainsKey(id)) { confirming = false; ReadResult(M(history[id])); }
                else if (confirming) await ConfirmJob(id);
                else if (queue == 0 && elapsed.Elapsed.TotalSeconds > 2)
                {
                    if (++idlePolls >= 3) Finish(cancelling ? "已取消" : "队列已清空，未找到结果", false);
                }
                else idlePolls = 0;
            }
        }
        catch (Exception ex)
        {
            if (closing) return;
            faults++;
            if (waiting && startup.Elapsed.TotalSeconds < 20 && faults < 6) return;
            if (online) { online = false; Say("服务连接中断，正在重连…"); }
            if (sending || job != null)
            {
                // Keep the task while the process lives. Tick handles a dead process.
                if (!outage.IsRunning) BeginOutage();
                return;
            }
            if (faults >= 4)
            {
                Fault( "请检查端口 "+Backend.Port+" 和本机服务  ·  " + ex.Message);
            }
        }
        finally
        {
            polling = false;
            // Ticks are 500 ms. A lost connection with a task retries after about 1, 2, then 5 seconds.
            pollDelay = online && job == null ? 3 : !online && job != null && faults > 1 ? (faults == 2 ? 3 : 9) : 1;
            if (!closing) Refresh();
        }
    }

    // Keep API node IDs stable for ComfyUI's cache. Include the editable graph
    // in PNG metadata so drag-and-drop reconstructs the actual prompt and seed.
    string Payload(string text, long seed, string[] names = null, string id = null)
    {
        var graph = json.Deserialize<Map>(template);
        Inputs(graph,"4")["text"] = text;
        Inputs(graph,"5")["width"] = W;
        Inputs(graph,"5")["height"] = H;
        Inputs(graph,"9")["noise_seed"] = seed;
        var workflow = json.Deserialize<Map>(editable);
        foreach (Map node in (IList)workflow["nodes"])
        {
            switch (Convert.ToInt32(node["id"]))
            {
                case 4: node["widgets_values"] = new object[] { text }; break;
                case 5: node["widgets_values"] = new object[] { W, H, 1 }; break;
                case 9: node["widgets_values"] = new object[] { seed, "fixed" }; break;
            }
        }
        if (names != null) MakeEditGraph(graph, workflow, text, names);
        Customize(graph, workflow, names!=null);
        var extra=new Map {{"extra_pnginfo",new { workflow=workflow }}};
        if(tune.Preview) extra["preview_method"]="latent2rgb";
        return json.Serialize(new {
            prompt_id = id, prompt = graph, client_id = clientId,
            extra_data = extra
        });
    }

    async void Generate()
    {
        if (ProOpen || !B("generate").IsEnabled || Busy || imageHandoffPending || closing) return;
        if (!backend.OwnsListener) { Say("本地引擎已经退出，请重试"); return; }
        if (editing && refs[0]==null) { Say("请先添加原图，可拖入文件或按 Ctrl + V"); return; }
        string text = Box("prompt").Text.Trim();
        if (text.Length == 0) { Say(editing ? "请先填写修改要求" : "请先填写画面描述"); Box("prompt").Focus(); return; }
        if (RandomSeed.IsChecked == true) Box("seed").Text = dice.Next().ToString();
        if (!long.TryParse(Box("seed").Text, out actualSeed) || actualSeed < 0 || actualSeed > 9007199254740991L)
        { Say("种子请输入 0 到 9007199254740991 的整数"); return; }
        if(actualSeed>9007199254740991L-(tune.Copies-1)){Say("起始种子过大，请为后续图片预留种子值");return;}

        bool cancelText = false;
        if (LocalTextBusy)
        {
            int decision = PromptImageHandoffChoice();
            if (decision == 2) return;
            cancelText = decision == 1;
        }
        if (ProOpen || Busy || imageHandoffPending || closing) return;

        imageHandoffPending = true;
        bool acquiredGpu = false, handedOffToRun = false;
        var cts = new CancellationTokenSource();
        handoffCts = cts;
        Refresh();
        try
        {
            if (coordinator != null)
            {
                var owner = coordinator.OwnerState;
                if (owner == GpuOwnerState.TextWarm || owner == GpuOwnerState.TextLoading || owner == GpuOwnerState.TextGenerating || owner == GpuOwnerState.HandingOffToText)
                    Say(cancelText ? "正在停止本地文字助手并释放显存…" : "正在等待本地文字助手完成并释放显存…");
                acquiredGpu = await coordinator.AcquireForImageAsync(cancelText, cts.Token);
                if (!acquiredGpu) { if (!closing) Say("已取消生图"); return; }
            }
            if (closing || !backend.OwnsListener) { if (!closing) Say("本地引擎已经退出，请重试"); return; }
            if (editing && refs[0] == null) { Say("请先添加原图，可拖入文件或按 Ctrl + V"); return; }
            text = Box("prompt").Text.Trim();
            if (text.Length == 0) { Say(editing ? "请先填写修改要求" : "请先填写画面描述"); Box("prompt").Focus(); return; }
            if (!long.TryParse(Box("seed").Text, out actualSeed) || actualSeed < 0 || actualSeed > 9007199254740991L)
            { Say("种子请输入 0 到 9007199254740991 的整数"); return; }
            if (actualSeed > 9007199254740991L - (tune.Copies - 1)) { Say("起始种子过大，请为后续图片预留种子值"); return; }

            firstSeed=actualSeed;ordinal=0;runText=text;
            Save();
            sending = true;
            pendingJob = "";
            cancelling = false;
            idlePolls = 0;
            int run = ++runSerial;
            confirming = cancelPending = taskError = false;
            handedOffToRun = true;
            elapsed.Restart();
            stage = "等待执行…";
            Fill(0);
            Say("正在提交本机任务…");
            Refresh();
            try
            {
                string[] names = null;
                if (editing)
                {
                    Say("正在本机准备参考图…");
                    Picture[] pictures = refs[1]==null ? new[]{refs[0]} : new[]{refs[0],refs[1]};
                    names = await Task.Run(() => Array.ConvertAll(pictures,StageReference));
                    if (run != runSerial) return;
                    if (closing) return;
                }
                runImages=names;
                await SubmitPicture();
            }
            catch (OperationCanceledException) { if (run == runSerial) Finish("提交已中止，请重试", false); }
            catch (Exception ex) { if (run == runSerial) Finish("提交失败  ·  " + ex.Message, false); }
            finally { if (run == runSerial) sending = false; if (!closing) Refresh(); }
        }
        catch (OperationCanceledException)
        {
            if (!closing) Say("已取消生图");
        }
        catch (Exception ex)
        {
            if (!closing) Say("显存切换失败  ·  " + ex.Message);
        }
        finally
        {
            imageHandoffPending = false;
            if (handoffCts == cts) handoffCts = null;
            cts.Dispose();
            if (acquiredGpu && !handedOffToRun && coordinator != null) coordinator.ReleaseImage();
            if (!closing) Refresh();
        }
    }

    void Progress(string id, string node, int step, int max)
    {
        if (String.IsNullOrEmpty(node) || win.Dispatcher.HasShutdownStarted) return;
        win.Dispatcher.BeginInvoke(new Action(() => {
            if (closing || cancelling || (job == null && !sending)) return;
            string expected = job ?? pendingJob;
            if (!String.IsNullOrEmpty(id) && expected != null && id != expected) return;
            if (node == "10" && max > 0)
            {
                stage = "扩散采样   " + step + " / " + max + " 步   ·   " + (100 * step / max) + "%";
                Fill((double)step / max);
            }
            else
            {
                switch (node)
                {
                    case "1": case "2": case "3": stage = "加载模型…"; break;
                    case "4": stage = editing ? "编码参考图片和修改要求…" : "编码提示词…"; break;
                    case "13": stage = "准备参考图缓存…"; break;
                    case "14": case "15": stage = "读取参考图…"; break;
                    case "5": case "6": case "7": case "8": case "9": stage = "准备采样…"; break;
                    case "10": stage = "扩散采样   ·   等待下一步"; break;
                    case "11": stage = "VAE 解码…"; Fill(1); break;
                    case "12": stage = "保存图片…"; Fill(1); break;
                    default: return;
                }
            }
            Say(stage);
        }));
    }

    async void CancelJob()
    {
        string id = job;
        if (id == null || cancelling) return;
        cancelling = true;
        if (!online)
        {
            cancelPending = true;
            Say("已记录取消，恢复连接后立即执行…");
            Refresh();
            return;
        }
        Say("正在取消本次任务…");
        Refresh();
        await SendCancel(id);
    }

    void ReadResult(Map record)
    {
        try
        {
            var outs = M(record["outputs"]);
            if (outs.ContainsKey("12"))
            {
                var file = M(((IList)M(outs["12"])["images"])[0]);
                PictureReady(Path.Combine(output,Path.GetFileName((string)file["filename"])));
                return;
            }
            string reason = "请检查 ComfyUI 日志";
            foreach (IList item in (IList)M(record["status"])["messages"])
            {
                if ((string)item[0] == "execution_interrupted") cancelling = true;
                if ((string)item[0] == "execution_error")
                {
                    var detail = M(item[1]);
                    reason = Convert.ToString(detail["exception_message"]);
                }
            }
            Finish(cancelling ? "已取消" : "生成失败  ·  " + reason, false);
        }
        catch (Exception e) { Finish("读取生成结果失败  ·  " + e.Message, false); }
    }

    void Finish(string message, bool ok)
    {
        bool notify = !cancelling && !closing;
        EndRun(message, ok);
        taskError = notify && !ok && !win.IsActive;
        UpdateTaskbar();
        if (notify) FlashTaskbar();
    }

    void EndRun(string message, bool ok)
    {
        job = pendingJob = null;
        sending = false;
        cancelling = false;
        ClearDraft();
        runText=null;runImages=null;
        runSerial++;
        confirming=cancelPending=false;
        EndOutage();
        elapsed.Stop();
        if (coordinator != null) coordinator.ReleaseImage();
        Say(message);
        Fill(ok ? 1 : 0);
    }
}
