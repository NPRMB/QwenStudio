using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

// L1 inline polish. Every result becomes a version next to the pinned original.
// Versions live in memory only and are never sent back to the model as history.
internal sealed partial class Desk
{
    const int MaxPolishVersions = 8;

    sealed class PolishVersion
    {
        public int Number, Reference, Creativity, LengthLevel, CustomLength;
        public string Text = "", Source = "", Status = "", Problem = "", Tweak = "", Key = "";
        public bool Complete;
        public long Seed = -1;              // -1 = the service did not receive a seed
        public double Speed;
        public DirectorSession Session;
    }

    sealed class PolishDeck
    {
        public bool Edit, Hidden;
        public string Original = "", Problem = "", Status = "";
        public int Next = 1;
        public PolishVersion Selected;      // null = the pinned original
        public readonly List<PolishVersion> Versions = new List<PolishVersion>();
    }

    readonly PolishDeck[] priorDecks=new PolishDeck[2];
    readonly PolishDeck[] polishDecks = new PolishDeck[2];
    string polishCandidateText = "";
    string polishStripMark = "";
    bool polishStartEditMode, polishIsStale;

    PolishDeck CurrentDeck
    {
        get { return polishDecks[(inlinePolishActive ? polishStartEditMode : editing) ? 1 : 0]; }
    }

    bool CanContinuePolish
    {
        get
        {
            var deck = CurrentDeck;
            if (deck == null || deck.Selected == null || deck.Selected.Session == null) return false;
            var last = deck.Selected.Session.State.History.LastOrDefault();
            return last != null && (HistoryTurn.FinishCut(last.FinishReason) || last.FinishReason == HistoryTurn.Interrupted);
        }
    }

    bool DiffOpen { get { var o = At<Grid>("diffOverlay"); return o != null && o.Visibility == Visibility.Visible; } }

    static bool SameText(string a, string b)
    {
        return String.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.Ordinal);
    }

    static bool DeckKnows(PolishDeck deck, string text)
    {
        return deck != null && (SameText(deck.Original, text) || deck.Versions.Any(v => SameText(v.Text, text)));
    }

    static long FreshSeed(long avoid)
    {
        long seed;
        do seed = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0); while (seed == avoid || seed > 4294967294L);
        return seed;
    }

    void WirePolishCard()
    {
        B("aiPolish").Click += delegate { RunInlinePolish(false); };
        B("polishContinue").Click += delegate { if (CanContinuePolish) RunInlinePolish(true, true); };
        B("polishStop").Click += delegate { CancelActiveTextUi(); };
        B("polishDismiss").Click += delegate { DismissPolishCard(); };
        B("polishReopen").Click += delegate { if (CurrentDeck != null) { CurrentDeck.Hidden = false; RefreshPolishCard(); } };
        B("previousDeck").Click += delegate {
            if(inlinePolishActive || priorDecks[Mode]==null)return;
            polishDecks[Mode]=priorDecks[Mode];
            priorDecks[Mode]=null; CurrentDeck.Hidden=false;
            RefreshPolishCard();
        };
        B("polishRestore").Click += delegate { RestorePolishOriginal(); };
        B("polishRetry").Click += delegate { RunInlinePolish(true); };
        B("polishCopy").Click += delegate { CopyToClipboard(polishCandidateText, "已复制当前版本"); };
        B("polishToDirector").Click += delegate { SendPolishToDirector(); };
        B("polishApply").Click += delegate { ApplyPolishCandidate(); };
        B("polishApplyGen").Click += delegate { ApplyPolishAndGenerate(); };
        B("polishTweak").Click += delegate {
            var row = At<WrapPanel>("polishTweaks");
            row.Visibility = row.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        };
        B("tweakFaithful").Click += delegate { RunInlinePolish(true, false, -1, 0); };
        B("tweakBold").Click += delegate { RunInlinePolish(true, false, 1, 0); };
        B("tweakShort").Click += delegate { RunInlinePolish(true, false, 0, -1); };
        B("tweakLong").Click += delegate { RunInlinePolish(true, false, 0, 1); };
        B("polishDiff").Click += delegate { ShowPolishDiff(); };
        B("copyLeft").Click+=delegate { CopyToClipboard(DiffSource(At<ComboBox>("diffLeft").SelectedIndex),"已复制左侧原文"); };
        B("copyRight").Click+=delegate { CopyToClipboard(DiffSource(At<ComboBox>("diffRight").SelectedIndex),"已复制右侧原文"); };
        B("diffToggle").Click+=delegate { splitDiff=!splitDiff; RenderPolishDiff(); };
        B("diffClose").Click += delegate { ClosePolishDiff(); };
        At<ComboBox>("diffLeft").SelectionChanged += delegate { RenderPolishDiff(); };
        At<ComboBox>("diffRight").SelectionChanged += delegate { RenderPolishDiff(); };
        At<Grid>("diffOverlay").MouseDown += (s, e) => {
            if (e.OriginalSource == s) { ClosePolishDiff(); e.Handled = true; }
        };
    }

    void OnMainPromptMutated() { UpdatePolishStale(); RefreshPolishActions(); }
    void OnStudioModeSwitched(bool edit) { RefreshPolishCard(); }
    void OnStudioReferencesChanged() { UpdatePolishStale(); }

    // Compares what is really in the prompt box, so switching modes and back is not reported as a change.
    void UpdatePolishStale()
    {
        var deck = CurrentDeck;
        var label = L("polishStale");
        if (label == null) return;
        string reason = "";
        if (deck != null)
        {
            string current = Box("prompt").Text;
            if (editing != deck.Edit) reason = "已切换画室模式，稿件会保留在原模式。";
            else if (!String.IsNullOrWhiteSpace(current) && !DeckKnows(deck, current)
                && !(deck.Selected != null && SameText(deck.Selected.Source, current)))
                reason = "画室提示词已修改，应用前会先确认。";
            else if (deck.Edit && deck.Selected != null && deck.Selected.Reference != referenceRevision)
                reason = "参考图已变更，应用前会先确认。";
        }
        polishIsStale = reason.Length > 0;
        label.Text = reason;
        label.Visibility = polishIsStale ? Visibility.Visible : Visibility.Collapsed;
    }

    void RefreshPolishCard()
    {
        var panel = At<Border>("polishCard");
        if (panel == null) return;
        var deck = CurrentDeck;
        bool show = deck != null && !deck.Hidden;
        panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        B("polishReopen").Visibility = deck != null && deck.Hidden && (deck.Versions.Count > 0 || priorDecks[Mode]!=null) ? Visibility.Visible : Visibility.Collapsed;
        if (deck != null) B("polishReopen").Content = "候选 " + deck.Versions.Count;
        UpdatePolishStale();
        if (deck == null) { polishCandidateText = ""; return; }
        L("polishTitle").Text = deck.Edit ? "图生图候选" : "文生图候选";
        L("polishNotice").Visibility = deck.Edit ? Visibility.Visible : Visibility.Collapsed;
        if (inlinePolishActive) { RefreshPolishActions(); return; }

        var v = deck.Selected;
        polishCandidateText = v != null ? v.Text : deck.Original;
        if (Box("polishCandidate").Text != polishCandidateText) Box("polishCandidate").Text = polishCandidateText;
        string status = deck.Status;
        if (status.Length == 0)
            status = v == null ? "原文" : v.Status + (v.Tweak.Length > 0 ? " · " + v.Tweak : "")
                + (v.Seed >= 0 ? " · 种子 " + v.Seed.ToString(CultureInfo.InvariantCulture) : "");
        L("polishStatus").Text = status;
        L("polishStatus").ToolTip = v != null && v.Speed > 0
            ? status + " · " + v.Speed.ToString("0.0", CultureInfo.InvariantCulture) + " t/s" : status;

        string note = deck.Problem;
        if (note.Length == 0 && v != null)
        {
            note = v.Problem;
            if (note.Length == 0)
            {
                note=PolishText.Review(v.Source,v.Text);
            }
        }
        L("polishKeys").Text = note;
        L("polishKeys").Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshPolishActions();
    }

    // Small windows scroll the left column, so bring the whole card into view once its layout is ready.
    void RevealPolishCard()
    {
        win.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => {
            var card = At<Border>("polishCard");
            if (!closing && card.Visibility == Visibility.Visible) card.BringIntoView();
        }));
    }

    void RefreshPolishActions()
    {
        var deck = CurrentDeck;
        if (deck == null || At<Border>("polishCard") == null) return;
        bool idle = !inlinePolishActive;
        B("previousDeck").Visibility=idle && priorDecks[Mode]!=null ? Visibility.Visible:Visibility.Collapsed;
        string current = Box("prompt").Text;
        bool ready = idle && (deck.Selected != null ? deck.Selected.Complete : !SameText(current, deck.Original));
        B("polishStop").Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        B("polishApply").IsEnabled = ready;
        B("polishApplyGen").IsEnabled = ready && online && !Busy && !loadingRefs && !imageHandoffPending;
        B("polishCopy").IsEnabled = idle && polishCandidateText.Length > 0;
        B("polishToDirector").IsEnabled = idle;
        B("polishRetry").IsEnabled = idle;
        B("polishDiff").IsEnabled = idle && deck.Versions.Count > 0;
        B("polishTweak").IsEnabled = idle;
        At<WrapPanel>("polishTweaks").IsEnabled = idle;
        B("polishContinue").Visibility = idle && CanContinuePolish ? Visibility.Visible : Visibility.Collapsed;
        // Restoring only replaces text this card produced. Hand-edited text goes through version 0 with a confirmation.
        B("polishRestore").Visibility = idle && !SameText(current, deck.Original) && DeckKnows(deck, current)
            ? Visibility.Visible : Visibility.Collapsed;
        RenderPolishStrip(deck, idle);
    }

    void RenderPolishStrip(PolishDeck deck, bool idle)
    {
        var strip = At<WrapPanel>("polishStrip");
        strip.IsEnabled = idle;
        string current = Box("prompt").Text;
        string mark = (deck.Edit ? "e" : "t") + "|" + (deck.Selected == null ? 0 : deck.Selected.Number) + "|" + SameText(deck.Original, current)
            + "|" + String.Join(",", deck.Versions.Select(v => v.Number + (v.Complete ? "c" : "i") + (SameText(v.Text, current) ? "*" : "")));
        if (mark == polishStripMark && strip.Children.Count == deck.Versions.Count + 1) return;
        polishStripMark = mark;
        strip.Children.Clear();
        strip.Children.Add(PolishChip(deck, null, SameText(deck.Original, current)));
        foreach (var v in deck.Versions) strip.Children.Add(PolishChip(deck, v, SameText(v.Text, current)));
    }

    Button PolishChip(PolishDeck deck, PolishVersion version, bool inUse)
    {
        string name = version == null ? "原文" : version.Number.ToString(CultureInfo.InvariantCulture);
        var chip = new Button {
            Content = name + (inUse ? " ✓" : ""), FontSize = 11, Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 4, 2),
            Opacity = version == null || version.Complete ? 1 : 0.65,
            ToolTip = (version == null ? "润色前的原文" : "第 " + name + " 版 · " + version.Status
                + (version.Tweak.Length > 0 ? " · " + version.Tweak : "")
                + (version.Seed >= 0 ? " · 种子 " + version.Seed.ToString(CultureInfo.InvariantCulture) : "")) + (inUse ? " · 画室正在使用" : "")
        };
        AutomationProperties.SetName(chip, version == null ? "查看原文" : "查看第 " + name + " 版");
        ApplyPillActive(chip, deck.Selected == version);
        chip.Click += delegate { SelectPolishVersion(version); };
        return chip;
    }

    void SelectPolishVersion(PolishVersion version)
    {
        var deck = CurrentDeck;
        if (deck == null || inlinePolishActive) return;
        deck.Selected = version;
        deck.Problem = deck.Status = "";
        RefreshPolishCard();
        Box("polishCandidate").ScrollToHome();
    }

    void DismissPolishCard()
    {
        var deck = CurrentDeck;
        if (inlinePolishActive) CancelActiveTextUi();
        if (deck != null) deck.Hidden = true;
        RefreshPolishCard();
    }

    void ClearPolishDecks()
    {
        Array.Clear(priorDecks,0,priorDecks.Length);
        Array.Clear(polishDecks, 0, polishDecks.Length);
        RefreshPolishCard();
    }

    void RestorePolishOriginal()
    {
        var deck = CurrentDeck;
        if (deck == null || Busy || loadingRefs || inlinePolishActive) return;
        if (!DeckKnows(deck, Box("prompt").Text)) { Say("提示词已手动修改，请选择「原文」再应用"); return; }
        ApplyPromptFromDirector(deck.Original, null);
        SelectPolishVersion(null);
        Say("已恢复润色前原文，其他版本仍保留");
    }

    bool ApplyPolishCandidate()
    {
        var deck = CurrentDeck;
        if (deck == null || Busy || loadingRefs || inlinePolishActive || !B("polishApply").IsEnabled) return false;
        string text = (polishCandidateText ?? "").Trim();
        if (text.Length == 0) return false;
        UpdatePolishStale();
        if (polishIsStale && MessageBox.Show(win, "画室提示词或参考图在润色后有变化。仍要用当前版本替换画室提示词吗？",
            "确认应用", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        ApplyPromptFromDirector(deck.Selected == null ? deck.Original : text, null);
        Say("已应用至画室，可随时恢复原文");
        return true;
    }

    void ApplyPolishAndGenerate()
    {
        if (Busy || imageHandoffPending || !online || !B("generate").IsEnabled) { Say("画室尚未就绪，请稍后再试"); return; }
        if (editing && refs[0] == null) { Say("请先添加原图，再应用并生成"); return; }
        if (ApplyPolishCandidate()) Generate();
    }

    void SendPolishToDirector()
    {
        string seedText = !string.IsNullOrWhiteSpace(polishCandidateText) ? polishCandidateText : Box("prompt").Text;
        DirectorMode targetMode = editing ? DirectorMode.ImageToImage : DirectorMode.TextToImage;
        if (directorSession.State.History.Count == 0 && directorSession.State.Mode != targetMode && directorSession.State.LockedText.Length == 0)
            directorSession.SetMode(targetMode);
        OpenDirector(false);
        if (dirInput == null || string.IsNullOrWhiteSpace(seedText)) return;
        if (dirInput.Text.Length > 0 && dirInput.Text != seedText.Trim())
        {
            ShowDirectorModal("保留未发送的输入", "当前输入框已有文字，可将润色内容追加到末尾。", seedText, null, null, "追加内容",
                () => { dirInput.AppendText(Environment.NewLine + seedText.Trim()); CloseDirectorModal(); }, "取消", CloseDirectorModal);
            return;
        }
        dirInput.Text = seedText.Trim();
        dirInput.CaretIndex = dirInput.Text.Length;
        dirInput.Focus();
    }

    // Writes to the main prompt box and its mode slot. Never submits an image by itself.
    void ApplyPromptFromDirector(string text, bool? switchToEdit)
    {
        if (Busy || loadingRefs) return;
        if (switchToEdit.HasValue && switchToEdit.Value != editing) SwitchMode(switchToEdit.Value);
        applyingProgrammaticPrompt = true;
        try
        {
            Box("prompt").Text = text ?? "";
            prompts[Mode] = Box("prompt").Text;
            promptRevision++;
        }
        finally { applyingProgrammaticPrompt = false; }
        RefreshPolishCard();
        Box("prompt").Focus();
        Box("prompt").CaretIndex = Box("prompt").Text.Length;
    }

    static string PolishKey(DirectorState s, string source)
    {
        var p = s.Params;
        return String.Join("|", new object[] { s.Preset, s.SystemLanguage, s.OutputLanguage, s.Style, s.Creativity, s.LengthLevel, s.CustomLength,
            s.Intensity, s.LockedText, p.Temperature, p.TopP, p.TopK, p.MinP, p.RepeatPenalty, p.Seed, (source ?? "").Trim() });
    }

    // Moves existing slider positions for one request only. The rules themselves are never edited or extended.
    static bool StepPolish(DirectorState s, int creativityStep, int lengthStep)
    {
        int creativity = Math.Max(1, Math.Min(4, s.Creativity + creativityStep));
        int level = s.LengthLevel, custom = s.CustomLength;
        if (lengthStep != 0 && custom > 0) custom = Math.Max(1, Math.Min(2000, (int)Math.Round(custom * (lengthStep < 0 ? 0.7 : 1.4))));
        else level = Math.Max(1, Math.Min(4, level + lengthStep));
        bool changed = creativity != s.Creativity || level != s.LengthLevel || custom != s.CustomLength;
        s.Creativity = creativity;
        s.LengthLevel = level;
        s.CustomLength = custom;
        return changed;
    }

    async void RunInlinePolish(bool isRetry, bool continuing = false, int creativityStep = 0, int lengthStep = 0)
    {
        if (closing) return;
        if (!directorSettings.Enabled) { ShowDirectorOnboarding(); return; }
        if (!ValidateLength()) { OpenDirector(true); return; }
        if (TextWorking) { Say("文字助手正在处理中，请稍候或先停止当前任务"); return; }
        EnsureDirectorInitializedOnDisk();

        var deck = polishDecks[Mode];
        if (deck == null) isRetry = continuing = false;
        PolishVersion from = isRetry ? deck.Selected : null;
        if (continuing && !CanContinuePolish) return;
        string source = isRetry ? (from != null ? from.Source : deck.Original) : Box("prompt").Text;
        if (string.IsNullOrWhiteSpace(source))
        {
            Say(editing ? "请先填写简要修改要求，再点击 AI 润色" : "请先填写简要画面想法，再点击 AI 润色");
            Box("prompt").Focus();
            return;
        }
        if (IsActiveProviderUnconfigured())
        {
            OpenDirector(true);
            ShowDirectorBanner("尚未配置可用的文字引擎。请扫描本机 Qwen4 权重与 llama.cpp 运行包，或切换到在线 OpenAI API。", true);
            return;
        }

        // Isolated state: quick polish never touches an open Director conversation.
        DirectorState oneShot = directorSession.State.DeepClone();
        var lockSwitch = D<CheckBox>("dirLockPolish");
        oneShot.Mode = editing ? DirectorMode.ImageToImage : DirectorMode.TextToImage;
        oneShot.History.Clear();
        if (lockSwitch == null || lockSwitch.IsChecked != true) oneShot.LockedText = "";
        oneShot.ConfirmedDraft = null;
        oneShot.ConfirmedDraftId = "";
        oneShot.SelectedProposal = "";
        oneShot.SelectedProposalTurnId = "";
        if (oneShot.IntensitySource == IntensitySourceKind.ProposalInherited)
        {
            oneShot.Intensity = 0;
            oneShot.IntensitySource = IntensitySourceKind.Auto;
        }
        bool stepping = creativityStep != 0 || lengthStep != 0;
        if (from != null && (stepping || from.Tweak.Length > 0))
        {
            oneShot.Creativity = from.Creativity;
            oneShot.LengthLevel = from.LengthLevel;
            oneShot.CustomLength = from.CustomLength;
        }
        if (stepping && !StepPolish(oneShot, creativityStep, lengthStep)) { Say("这个方向已经到最后一档"); return; }
        string tweak = creativityStep < 0 ? "更忠实" : creativityStep > 0 ? "更大胆" : lengthStep < 0 ? "更短" : lengthStep > 0 ? "更长"
            : from != null ? from.Tweak : "";

        if (!isRetry && !DeckKnows(deck, source)){
            if(deck!=null && deck.Versions.Count>0)priorDecks[Mode]=deck;
            deck=new PolishDeck { Edit=editing,Original=source };
        }
        polishDecks[Mode] = deck;
        deck.Hidden = false;
        deck.Problem = deck.Status = "";

        PresetSnapshot snap = promptCatalog.CaptureSnapshot(true);
        if (!snap.IsValid)
        {
            deck.Status = "预设检查失败";
            deck.Problem = string.Join("；", snap.Errors);
            RefreshPolishCard();
            return;
        }

        // The first draft uses the configured seed. An identical request gets a new one, otherwise it would repeat itself.
        string key = PolishKey(oneShot, source);
        if ((isRetry && !stepping) || deck.Versions.Any(v => v.Key == key)) oneShot.Params.Seed = FreshSeed(oneShot.Params.Seed);
        bool sendsSeed = !IsRemoteProvider() || directorSettings.OnlineSendSeed;

        PolishVersion version = continuing ? from : new PolishVersion {
            Source = source, Reference = referenceRevision, Tweak = tweak, Key = key, Seed = sendsSeed ? oneShot.Params.Seed : -1,
            Creativity = oneShot.Creativity, LengthLevel = oneShot.LengthLevel, CustomLength = oneShot.CustomLength,
            Session = new DirectorSession(oneShot)
        };
        DirectorSession session = version.Session;
        int startPrompt = promptRevision, startReference = referenceRevision;
        var received = new DraftStream();

        polishStartEditMode = editing;
        inlinePolishActive = true;
        var cts = new CancellationTokenSource();
        activeTextUiCts = cts;
        polishCandidateText = "";
        Box("polishCandidate").Text = continuing ? session.LatestDraftText : "";
        L("polishStatus").Text = "准备中…";
        L("polishKeys").Visibility = Visibility.Collapsed;
        RefreshPolishCard();
        RevealPolishCard();
        ClearStreamBuffer();
        streamFlushTimer.Start();
        UpdateDirectorStatusUI();
        SetAmbient();

        TurnExecutionResult res = null;
        string error = "";
        try
        {
            res = await coordinator.RunTextOperationAsync<TurnExecutionResult>(true, async (serial, client, token) => {
                Action<string> onStage = message => {
                    received.Stage(message);
                    PostToUi(() => { if (activeTextUiCts == cts) L("polishStatus").Text = message; });
                };
                Action<string> onDelta = delta => { received.Append(delta); AppendStreamDelta(delta); };
                return await session.ExecuteTurnAsync(snap, continuing ? DirectorActionKind.ManualContinue : DirectorActionKind.Normal,
                    source.Trim(), false, client, directorSettings.OnlineSendSeed, startPrompt, startReference, onDelta, onStage, token).ConfigureAwait(false);
            }, cts.Token);
            error = res.ErrorMessage ?? "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }

        bool stopped = cts.IsCancellationRequested;
        streamFlushTimer.Stop();
        FlushStreamBuffer();
        inlinePolishActive = false;
        if (activeTextUiCts == cts) activeTextUiCts = null;
        cts.Dispose();
        if (closing) return;

        if (res != null)
        {
            directorSession.LastRequests.Clear();
            directorSession.LastRequests.AddRange(res.Records);
        }
        bool committed = res != null && res.Committed, kept = committed;
        if (!committed)
        {
            string partial;
            partial=received.CleanText();
            kept = !String.IsNullOrWhiteSpace(partial);
            session.CommitPartial(source.Trim(), partial, continuing, startPrompt, startReference, version.Seed);
        }
        error = stopped ? "" : SecretStore.Mask(error, secretStore.GetEffectiveKey());
        if (kept) FinishPolishVersion(deck, version, res, committed, stopped, error, continuing);
        else
        {
            deck.Status = stopped ? "已停止" : "未生成";
            deck.Problem = error;
        }
        RefreshPolishCard();
        if (!Box("prompt").IsKeyboardFocusWithin) RevealPolishCard();
        UpdateDirectorStatusUI();
        SetAmbient();
    }

    void FinishPolishVersion(PolishDeck deck, PolishVersion version, TurnExecutionResult res, bool committed, bool stopped, string error, bool continuing)
    {
        var last = version.Session.State.History.Last();
        version.Text = (last.AssistantText ?? "").Trim();
        version.Complete = committed && last.CanApply(version.Session.State.Mode);
        version.Problem = "";
        if (version.Complete)
        {
            priorDecks[deck.Edit?1:0]=null;
            version.Status = String.Format(CultureInfo.InvariantCulture, "完成 · {0:0.0}s", res.Records.Sum(r => r.TotalSeconds));
            version.Speed = res.Records.Last().TokensPerSecond;
        }
        else if (HistoryTurn.FinishFiltered(last.FinishReason))
        {
            version.Status = "被过滤";
            version.Problem = "服务端过滤了部分内容，稿件不完整，不能应用。可重写或复制。";
        }
        else if (HistoryTurn.FinishCut(last.FinishReason))
        {
            version.Status = "已达长度上限";
            version.Problem = "稿件还没写完，点「续写」补全后即可应用。";
        }
        else if (last.FinishReason == HistoryTurn.Interrupted)
        {
            version.Status = stopped ? "已停止" : "连接中断";
            version.Problem = (error.Length > 0 ? error + " " : "") + "已保留收到的内容，可复制或续写。";
        }
        else
        {
            version.Status = "未成稿";
            version.Problem = "返回内容不是一段完整成稿，可重写或进入精修。";
        }
        if (!continuing)
        {
            version.Number = deck.Next++;
            deck.Versions.Add(version);
            string current = Box("prompt").Text;
            while (deck.Versions.Count > MaxPolishVersions)
                deck.Versions.Remove(deck.Versions.First(v => v == deck.Versions[1] || !SameText(v.Text, current)));
        }
        deck.Selected = version;
    }

    // ---- Version comparison ----

    string[] diffValues=new string[0];
    bool splitDiff;
    System.Windows.IInputElement diffFocus;
    string DiffSource(int index)
    {
        return index>=0 && index<diffValues.Length ? diffValues[index] : "";
    }

    void ShowPolishDiff()
    {
        var deck = CurrentDeck;
        if (deck == null || deck.Versions.Count == 0 || inlinePolishActive) return;
        HideMenus();
        var names = new[] { "原文" }.Concat(deck.Versions.Select(v => "第 " + v.Number + " 版" + (v.Tweak.Length > 0 ? " · " + v.Tweak : ""))).ToArray();
        int right = deck.Selected == null ? deck.Versions.Count : deck.Versions.IndexOf(deck.Selected) + 1;
        OpenDiff(names,new[]{deck.Original}.Concat(deck.Versions.Select(v=>v.Text)).ToArray(),0,right);
    }

    void OpenDiff(string[] names,string[] values,int left,int right)
    {
        HideMenus();
        diffValues=values;
        diffFocus=System.Windows.Input.Keyboard.FocusedElement;
        splitDiff=false;
        At<ComboBox>("diffLeft").ItemsSource = names;
        At<ComboBox>("diffRight").ItemsSource = names;
        At<ComboBox>("diffLeft").SelectedIndex = left;
        At<ComboBox>("diffRight").SelectedIndex = right;
        RenderPolishDiff();
        At<Grid>("diffOverlay").Visibility = Visibility.Visible;
        if (Animate) Reveal(At<Grid>("diffOverlay"));
        B("diffClose").Focus();
    }

    void ClosePolishDiff()
    {
        At<Grid>("diffOverlay").Visibility = Visibility.Collapsed;
        diffValues=new string[0];
        if(diffFocus!=null)System.Windows.Input.Keyboard.Focus(diffFocus);
        diffFocus=null;
    }

    static Run DifferenceRun(DiffPiece piece)
    {
        var run=new Run(piece.Text);
        if(piece.Kind==0)return run;
        run.Foreground=new System.Windows.Media.SolidColorBrush(piece.Kind>0 ?
            System.Windows.Media.Color.FromRgb(8,79,64):System.Windows.Media.Color.FromRgb(130,30,46));
        run.Background=new System.Windows.Media.SolidColorBrush(piece.Kind>0 ?
            System.Windows.Media.Color.FromRgb(179,246,220):System.Windows.Media.Color.FromRgb(255,210,213));
        if(piece.Kind<0)run.TextDecorations=TextDecorations.Strikethrough;
        return run;
    }

    void RenderPolishDiff()
    {
        int left = At<ComboBox>("diffLeft").SelectedIndex, right = At<ComboBox>("diffRight").SelectedIndex;
        var view = L("diffText");
        view.Inlines.Clear();
        if (left < 0 || right < 0) return;
        var a=L("leftText"); var b=L("rightText");
        a.Inlines.Clear(); b.Inlines.Clear();
        At<Grid>("diffSplit").Visibility=splitDiff?Visibility.Visible:Visibility.Collapsed;
        At<ScrollViewer>("diffScroll").Visibility=splitDiff?Visibility.Collapsed:Visibility.Visible;
        At<Border>("diffWindow").Width=splitDiff?Math.Min(950,Math.Max(710,win.ActualWidth-60)):720;
        B("diffToggle").Content=splitDiff?"行内查看":"并排查看";
        int added = 0, removed = 0, previous=0;
        foreach (var piece in PolishText.Diff(DiffSource(left), DiffSource(right)))
        {
            if(piece.Kind>0)added+=piece.Text.Length;
            if(piece.Kind<0)removed+=piece.Text.Length;
            if(previous*piece.Kind<0)view.Inlines.Add(new Run(" → "));
            previous=piece.Kind;
            view.Inlines.Add(DifferenceRun(piece));
            if(piece.Kind<=0)a.Inlines.Add(DifferenceRun(piece));
            if(piece.Kind>=0)b.Inlines.Add(DifferenceRun(piece));
        }
        L("diffSummary").Text = added + removed == 0 ? "两版文字完全相同" : "新增 " + added + " 字 · 删去 " + removed + " 字";
        At<ScrollViewer>("diffScroll").ScrollToHome();
    }
}
