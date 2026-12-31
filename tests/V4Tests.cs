using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal sealed partial class Desk
{
    static void CheckV4(bool ok, string label)
    {
        if (!ok) throw new Exception("V4 regression: " + label);
        Console.WriteLine("PASS v4 " + label);
    }

    // Replies in separate parts and returns the request body. Closing the connection ends the reply.
    static string Answer(TcpListener t, string status, int gap, params string[] parts)
    {
        using (var c = t.AcceptTcpClient())
        using (var s = c.GetStream())
        {
            s.ReadTimeout = 6000;
            var head = new StringBuilder();
            int b;
            while ((b = s.ReadByte()) >= 0)
            {
                head.Append((char)b);
                if (head.ToString().EndsWith("\r\n\r\n")) break;
            }
            if (head.ToString().Contains("100-continue"))
            {
                var go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                s.Write(go, 0, go.Length);
            }
            var size=Regex.Match(head.ToString(), @"(?i)Content-Length: (\d+)");
            var body = new byte[size.Success?int.Parse(size.Groups[1].Value):0];
            for (int i = 0; i < body.Length;)
            {
                int n = s.Read(body, i, body.Length - i);
                if (n < 1) throw new Exception("EOF");
                i += n;
            }
            try
            {
                var start = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
                s.Write(start, 0, start.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) Thread.Sleep(gap);
                    var data = Encoding.UTF8.GetBytes(parts[i]);
                    s.Write(data, 0, data.Length);
                }
            }
            catch (IOException) { } // the client cancelled
            return Encoding.UTF8.GetString(body);
        }
    }

    Task<List<string>> Host(params Func<TcpListener, string>[] steps)
    {
        var t = new TcpListener(IPAddress.Loopback, 0);
        t.Start();
        DBox("dirOnlineUrlBox").Text = "http://127.0.0.1:" + ((IPEndPoint)t.LocalEndpoint).Port + "/v1";
        CommitRemoteSettingsFromUi();
        ApproveEndpoint();
        modalPrimaryAction();
        secretStore.SetSessionKey("sample_only_123");
        return Task.Run(() => {
            var bodies = new List<string>();
            try { foreach (var step in steps) bodies.Add(step(t)); }
            finally { t.Stop(); }
            return bodies;
        });
    }

    Task<List<string>> One(string text, string finish) { return Host(t => Answer(t, "200 OK", 0, Reply(text, finish))); }

    static Dictionary<string, object> Wire(string body)
    {
        return (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(body);
    }
    static string Messages(string body) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(Wire(body)["messages"]); }
    static long SeedOf(string body) { return Convert.ToInt64(Wire(body)["seed"]); }

    string Polish(string prompt, string reply, string finish)
    {
        var r = One(reply, finish);
        Box("prompt").Text = prompt;
        RunInlinePolish(false);
        UntilDone();
        return r.Result[0];
    }

    public static void V4Suite()
    {
        var old = StudioSetup.Active;
        var sync = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            TextRules();
            var rig = new Rig { Gpu = "NVIDIA GeForce GTX 1070", VramMB = 8192, RamMB = 24576, CudaVersion = 12090, Supported = true, Fingerprint = "sim" };
            var p = Catalog.Recommend(rig);
            p.Home = Path.Combine(StudioSetup.AppDir, "v4-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            StudioSetup.Active = p;
            Directory.CreateDirectory(StudioSetup.Config);
            using (var d = new Desk()) d.AuditV4();
            using (var d = new Desk()) d.AuditBeta2();
            p.Home=Path.Combine(StudioSetup.AppDir,"wizard-"+Guid.NewGuid().ToString("N").Substring(0,6));
            Directory.CreateDirectory(StudioSetup.Config);
            Wizard.AuditBeta2(p);
        }
        finally { StudioSetup.Active = old; SynchronizationContext.SetSynchronizationContext(sync); }
    }

    static void TextRules()
    {
        CheckV4(PolishText.MissingKeys("招牌写着“夜航”，参考图一", "图1里的招牌写着「夜 航」").Count == 0, "kept lettering and reference accepted");
        CheckV4(PolishText.MissingKeys("招牌写着“夜航”，用图二的光", "a neon sign").Count == 2, "lost lettering and reference reported");
        CheckV4(PolishText.MissingKeys("参考图二", "match the second image").Count == 0, "english reference accepted");
        string a = "雨夜的车站，a red coat", b = "雪夜的旧车站，a blue coat";
        var diff = PolishText.Diff(a, b);
        CheckV4(String.Concat(diff.Where(x => x.Kind <= 0).Select(x => x.Text)) == a
            && String.Concat(diff.Where(x => x.Kind >= 0).Select(x => x.Text)) == b, "comparison rebuilds both versions");
        CheckV4(PolishText.FreshPart("深夜候车室的挂钟", "深夜候车室的挂钟停在午夜") == "停在午夜" && PolishText.FreshPart("开头，雨水打湿的地面", "雨水打湿的地面反着光") == "反着光"
            && PolishText.FreshPart("深夜候车室的挂钟", " 停在午夜的站台") == " 停在午夜的站台", "continuation overlap removed");
        CheckV4(SseParser.CleanReply("plan</think>\nanswer") == "answer", "orphan reasoning removed");
        CheckV4(SseParser.CleanReply("标签 `</think>` 的说明") == "标签 `</think>` 的说明", "quoted tag kept");
        CheckV4(HistoryTurn.FinishBlocked("content_filter") && HistoryTurn.FinishBlocked("length") && !HistoryTurn.FinishBlocked("stop")
            && !HistoryTurn.FinishBlocked(""), "finish reasons classified");
    }

    void AuditV4()
    {
        Init(); EnsureDirectorLoaded(); CompleteOnboardingOnline(); CloseFeatureGuide();
        DBox("dirOnlineModelBox").Text = "demo";
        D<CheckBox>("dirOnlineSendSeedCheck").IsChecked = true;

        string first = Polish("cat", "v1", "stop");
        var r = One("v2", "stop"); RunInlinePolish(true); UntilDone();
        CheckV4(SeedOf(first) == 314 && SeedOf(r.Result[0]) != 314, "rewrite uses a fresh seed");
        CheckV4(Messages(first) == Messages(r.Result[0]), "rewrite keeps every message identical");
        CheckV4(ApplyPolishCandidate() && Box("prompt").Text == "v2", "current version applies");
        One("v3", "stop"); RunInlinePolish(true); UntilDone();
        CheckV4(!polishIsStale && B("polishRestore").Visibility == Visibility.Visible, "rewrite after apply keeps restore");
        SwitchMode(true); SwitchMode(false);
        CheckV4(!polishIsStale && polishCandidateText == "v3", "mode round trip is not stale");
        RestorePolishOriginal();
        CheckV4(Box("prompt").Text == "cat" && CurrentDeck.Versions.Count == 3, "original restored and versions kept");
        CheckV4(!B("polishApplyGen").IsEnabled, "apply and generate needs a ready engine");
        ShowPolishDiff();
        CheckV4(DiffOpen && L("diffText").Inlines.Count > 0, "comparison opens");
        ClosePolishDiff();
        DismissPolishCard();
        CheckV4(At<Border>("polishCard").Visibility == Visibility.Collapsed && B("polishReopen").Visibility == Visibility.Visible, "dismissed versions can be reopened");

        Polish("dog", "FIRSTHALF", "length");
        One("TAIL", null); RunInlinePolish(true, true); UntilDone();
        CheckV4(polishCandidateText == "FIRSTHALFTAIL" && !B("polishApply").IsEnabled && CanContinuePolish, "broken continuation keeps both parts");
        One("END", "stop"); RunInlinePolish(true, true); UntilDone();
        CheckV4(polishCandidateText == "FIRSTHALFTAILEND" && B("polishApply").IsEnabled, "continuation completes the draft");

        Polish("cow", "ALPHA-BRAVO", "length");
        One("ALPHA-BRAVO", "stop"); RunInlinePolish(true, true); UntilDone();
        CheckV4(polishCandidateText == "ALPHA-BRAVO" && !B("polishApply").IsEnabled && CanContinuePolish, "pure repetition does not finish a draft");
        One("ALPHA-BRAVO-CHARLIE", "stop"); RunInlinePolish(true, true); UntilDone();
        CheckV4(polishCandidateText == "ALPHA-BRAVO-CHARLIE" && B("polishApply").IsEnabled, "restarted continuation is not doubled");

        var slow = Host(t => Answer(t, "200 OK", 1200, Reply("VISIBLE", null), Reply("late", "stop")));
        Box("prompt").Text = "fox"; RunInlinePolish(false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!Box("polishCandidate").Text.Contains("VISIBLE") && clock.ElapsedMilliseconds < 5000) Pump();
        CancelActiveTextUi(); UntilDone();
        CheckV4(polishCandidateText == "VISIBLE" && B("polishCopy").IsEnabled && !B("polishApply").IsEnabled, "stopped text can be copied only");
        slow.Wait(5000);

        Polish("owl", "cut by filter", "content_filter");
        CheckV4(!B("polishApply").IsEnabled && B("polishCopy").IsEnabled && L("polishStatus").Text.Contains("被过滤"), "filtered draft blocked");
        Polish("elk", "hidden plan</think>answer", "stop");
        CheckV4(polishCandidateText == "answer", "orphan reasoning never reaches the draft");

        Polish("hen", "base", "stop");
        r = One("closer", "stop"); RunInlinePolish(true, false, -1, 0); UntilDone();
        string tweaked = Messages(r.Result[0]);
        CheckV4(directorSession.State.Creativity == 3, "tweak leaves the sliders alone");
        directorSession.SetCreativity(2); ClearPolishDecks();
        CheckV4(Messages(Polish("hen", "same", "stop")) == tweaked, "tweak equals the existing slider level");
        directorSession.SetCreativity(3);

        directorSession.SetLockedText("LOCK-RED-SCARF");
        CheckV4(!Polish("ram", "x", "stop").Contains("LOCK-RED-SCARF"), "fixed requirement stays off by default");
        D<CheckBox>("dirLockPolish").IsChecked = true;
        CheckV4(Polish("yak", "x", "stop").Contains("LOCK-RED-SCARF"), "fixed requirement joins on request");
        D<CheckBox>("dirLockPolish").IsChecked = false;
        directorSession.SetLockedText("");

        Polish("bee", "n0", "stop");
        for (int i = 1; i <= 9; i++) { One("n" + i, "stop"); RunInlinePolish(true); UntilDone(); }
        CheckV4(CurrentDeck.Versions.Count == MaxPolishVersions && CurrentDeck.Original == "bee" && polishCandidateText == "n9", "version strip is bounded");

        r = Host(t => Answer(t, "400 Bad Request", 0, "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens'. Use 'max_completion_tokens' instead.\"}}"),
            t => Answer(t, "200 OK", 0, Reply("adapted", "stop")));
        Box("prompt").Text = "ant"; RunInlinePolish(false); UntilDone();
        CheckV4(polishCandidateText == "adapted" && Wire(r.Result[1]).ContainsKey("max_completion_tokens") && !Wire(r.Result[1]).ContainsKey("max_tokens"), "rejected parameter renamed once");
        CheckV4(Messages(r.Result[0]) == Messages(r.Result[1]), "compatibility retry keeps messages");
        r = Host(t => Answer(t, "400 Bad Request", 0, "{\"error\":{\"message\":\"bad model\"}}"));
        Box("prompt").Text = "asp"; RunInlinePolish(false); UntilDone();
        CheckV4(r.Result.Count == 1 && CurrentDeck.Versions.Count == 0 && L("polishKeys").Text.Contains("bad model"), "other errors are shown without retry");

        NewDirectorSession();
        r = One("d1", "stop"); dirInput.Text = "request"; SendDirectorTurn(DirectorActionKind.Normal, false); UntilDone();
        string turn = r.Result[0];
        r = One("d2", "stop"); RetryLastDirectorTurn(); UntilDone();
        CheckV4(SeedOf(turn) == 314 && SeedOf(r.Result[0]) != 314 && Messages(turn) == Messages(r.Result[0]), "director retry changes only the seed");

        DBox("dirOnlineTimeoutBox").Text = "10";
        Host(t => Answer(t, "200 OK", 3000, Reply("a", null), Reply("b", null), Reply("c", null), Reply("d", null), Reply("e", "stop")));
        Box("prompt").Text = "slow"; RunInlinePolish(false); UntilDone();
        CheckV4(polishCandidateText == "abcde" && B("polishApply").IsEnabled, "steady slow stream outlives the silence limit");
    }
}
