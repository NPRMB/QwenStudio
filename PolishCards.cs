using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class Desk
{
    sealed class PolishCard
    {
        public string Input, Output, Status;
        public int Prompt, Reference;
        public bool Complete;
        public DirectorSession Session;
    }

    readonly PolishCard[] polishCards = new PolishCard[2];
    DirectorSession polishSession;
    bool CanContinuePolish
    {
        get {
            return polishSession != null && polishSession.State.History.Count > 0
                && polishSession.State.History.Last().FinishReason == "length";
        }
    }

    void SwitchPolishCard(bool edit)
    {
        var panel = At<Border>("polishCard");
        if (panel == null || panel.Visibility == Visibility.Visible && polishStartEditMode == edit) return;
        if (panel.Visibility == Visibility.Visible && !String.IsNullOrEmpty(polishCandidateText))
            polishCards[polishStartEditMode ? 1 : 0] = new PolishCard {
                Input = polishOriginalPrompt, Output = polishCandidateText, Prompt = polishStartPromptRev,
                Reference = polishStartRefRev, Complete = B("polishApply").IsEnabled,
                Session = polishSession, Status = L("polishStatus").Text
            };
        panel.Visibility = Visibility.Collapsed;
        var card = polishCards[edit ? 1 : 0];
        if (card == null) return;
        polishSession = card.Session;
        polishOriginalPrompt = card.Input;
        polishCandidateText = card.Output;
        polishStartPromptRev = card.Prompt;
        polishStartRefRev = card.Reference;
        polishStartEditMode = edit;
        polishIsStale = true;
        L("polishTitle").Text = edit ? "AI 润色候选（图生图）" : "AI 润色候选（文生图）";
        Box("polishCandidate").Text = card.Output;
        L("polishStatus").Text = card.Status;
        L("polishNotice").Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        L("polishStale").Text = "已切换模式，应用前请核对来源。";
        L("polishStale").Visibility = Visibility.Visible;
        B("polishRestore").Visibility = Visibility.Collapsed;
        B("polishContinue").Visibility = CanContinuePolish ? Visibility.Visible : Visibility.Collapsed;
        B("polishApply").IsEnabled = card.Complete;
        B("polishCopy").IsEnabled = true;
        B("polishToDirector").IsEnabled = true;
        panel.Visibility = Visibility.Visible;
    }
}