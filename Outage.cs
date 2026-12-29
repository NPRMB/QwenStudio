using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map = System.Collections.Generic.Dictionary<string, object>;

// A slow or silent server does not end a task. Only a result, an error, a user
// decision, a dead process or a confirmed absence from queue and history does.
internal sealed partial class Desk
{
    readonly Stopwatch outage = new Stopwatch();
    double outageNotice = 60;
    bool confirming, cancelPending, restartPending;
    int runSerial;

    void SetupOutage()
    {
        B("keepWaiting").Click += delegate {
            outageNotice = outage.Elapsed.TotalSeconds + 120;
            pollDelay = 0;
            Say("继续等待，任务仍保留，正在重连…");
            ShowOutage();
        };
        B("forceStop").Click += delegate { ForceStop(); };
        B("outageLogs").Click += delegate { Open(log); };
    }

    void BeginOutage()
    {
        outageNotice = 60;
        outage.Restart();
        Say("后台暂时没有响应，任务已保留，正在重连…");
    }

    void EndOutage()
    {
        outage.Reset();
        outageNotice = 60;
        ShowOutage();
    }

    void ShowOutage()
    {
        bool show = outage.IsRunning && (sending || job != null) && outage.Elapsed.TotalSeconds >= outageNotice;
        At<Border>("outagePanel").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        L("outageText").Text = "已等待 " + Clock(outage.Elapsed) + "。任务仍保留，恢复连接后会继续读取结果。";
        B("outageLogs").IsEnabled = File.Exists(log);
    }

    void ForceStop()
    {
        if (job == null && !sending) return;
        if (MessageBox.Show(win, "强制停止会重启画室自己的后台，未完成的图片会丢失。已保存的图片不受影响。确定停止吗？",
            "千问画室", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        // The dialog pumps messages, so the task may have finished meanwhile.
        if (job == null && !sending) return;
        cancelling = true;
        Finish("已强制停止，正在重启后台…", false);
        launched = online = false;
        queue = 0;
        restartPending = true;
        backend.Stop();
        Refresh();
    }

    internal static bool Queued(Map data, string key, string id)
    {
        object value;
        if (data == null || !data.TryGetValue(key, out value)) return false;
        var rows = value as IList;
        if (rows == null) return false;
        foreach (object row in rows)
        {
            var item = row as IList;
            if (item != null && item.Count > 1 && Convert.ToString(item[1]) == id) return true;
        }
        return false;
    }

    // The submit response was lost. Look the task up by its own ID and never resubmit it.
    async Task ConfirmJob(string id)
    {
        var state = await Get("queue");
        if (closing || job != id) return;
        if (Queued(state, "queue_running", id) || Queued(state, "queue_pending", id))
        {
            confirming = false;
            idlePolls = 0;
            if (!cancelling) Say(stage);
            return;
        }
        if (++idlePolls < (cancelling ? 2 : 8)) return;
        Finish(cancelling ? "已取消" : "后台没有收到本次任务，请重新生成" + (ordinal > 0 ? "  ·  已保存 " + ordinal + " 张" : ""), false);
    }

    async Task SendCancel(string id)
    {
        try
        {
            await Post("queue", json.Serialize(new { delete = new[] { id } }));
            if (job == id) await Post("interrupt", json.Serialize(new { prompt_id = id }));
            pollDelay = 0;
        }
        catch (InvalidOperationException ex)
        {
            if (job == id && !closing) { cancelling = false; Say("取消失败  ·  " + ex.Message); }
        }
        catch (Exception)
        {
            // Not delivered. Poll sends it again after the connection returns.
            if (job == id && !closing) { cancelPending = true; Say("取消尚未送达，恢复连接后会重试…"); }
        }
    }
}
