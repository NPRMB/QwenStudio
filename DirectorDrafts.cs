using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Only accepted turns are sent as history. A failed attempt can be resumed in isolation.
internal sealed partial class DirectorSession
{
    public HistoryTurn Fragment { get; private set; }
    bool replacesLast;
    DirectorState fragmentContext;
    DirectorProviderKind? fragmentProvider;
    string fragmentModel;
    int autoBranch;
    public HistoryTurn Displayed { get { return Fragment ?? State.History.LastOrDefault(); } }

    public void DropFragment()
    {
        Fragment=null;
        replacesLast=false;
        fragmentContext=null;fragmentProvider=null;fragmentModel=null;
    }

    static void KeepVersions(HistoryTurn next,HistoryTurn previous,string pinned)
    {
        var versions=previous.Alternatives.Select(v=>v.SingleVersion()).ToList();
        versions.Add(previous.SingleVersion());
        versions.Sort((a,b)=>a.Version.CompareTo(b.Version));
        next.Version=versions.Last().Version+1;
        while(versions.Count>7)versions.Remove(versions.First(v=>v.DraftId!=pinned && v.DraftId!=previous.DraftId));
        next.Alternatives=versions;
    }

    public string ChooseVersion(int index,string draftId,Dictionary<string,string> hashes)
    {
        if(Fragment!=null || index<0 || index>=State.History.Count)return "";
        var turn=State.History[index];
        var found=turn.Alternatives.FirstOrDefault(v=>v.DraftId==draftId);
        if(found==null)return "";
        string branch="";
        if(index<State.History.Count-1 || turn.DraftId==State.ConfirmedDraftId || turn.DraftId==State.SelectedProposalTurnId)
        {
            do branch="切换前 · "+(++autoBranch); while(Branches.ContainsKey(branch));
            string original=State.BranchName;
            SaveBranch(branch,hashes);
            State.BranchName=original;
        }
        while(State.History.Count>index+1)
        {
            InvalidateTurnBindings(State.History.Last());
            State.History.RemoveAt(State.History.Count-1);
        }
        InvalidateTurnBindings(turn);
        var chosen=found.SingleVersion();
        chosen.Alternatives=turn.Alternatives.Where(v=>v!=found).Select(v=>v.SingleVersion()).ToList();
        chosen.Alternatives.Add(turn.SingleVersion());
        State.History[index]=chosen;
        Revision++;
        LastRequests.Clear();
        return branch;
    }

    public void HoldCompare(CompareExecutionResult comparison,CompareCandidate candidate)
    {
        if(!candidate.Incomplete || String.IsNullOrWhiteSpace(candidate.Text))return;
        var plan=candidate.Record==null?null:candidate.Record.Plan;
        var context=State.DeepClone();
        fragmentProvider=plan==null?(DirectorProviderKind?)null:plan.Provider;
        fragmentModel=plan==null?null:plan.ProviderModelName;
        if(comparison.Dimension=="输出")context.OutputLanguage=candidate.Key;
        else context.SystemLanguage=candidate.Key;
        Hold(new HistoryTurn {
            UserText=comparison.ExpandedUserText, AssistantText=candidate.Text,
            OriginAction=comparison.OriginAction, WasProposalTurn=comparison.WasProposalTurn,
            FinishReason=HistoryTurn.FinishFiltered(candidate.FinishReason)?candidate.FinishReason:HistoryTurn.Interrupted,
            SourceEdit=comparison.SourceEdit, PromptVersion=plan==null?-1:plan.PromptRevision,
            ReferenceVersion=plan==null?-1:plan.ReferenceRevision, DraftId=Guid.NewGuid().ToString("N")
        },comparison.ReplaceLastTurn,context);
    }

    void Hold(HistoryTurn turn,bool replace,DirectorState context)
    {
        Fragment=turn.SingleVersion();
        replacesLast=replace;
        fragmentContext=context.DeepClone();
    }

    public async Task<TurnExecutionResult> ExecuteStudioAsync(
        PresetSnapshot snap,DirectorActionKind action,string raw,bool retry,ITextInferenceClient client,
        bool sendSeed,int prompt,int refs,bool sourceEdit,Action<string> delta,Action<string> stage,
        CancellationToken token,long? seed)
    {
        bool manual=action==DirectorActionKind.ManualContinue;
        bool resume=Fragment!=null && (manual || retry);
        bool replace=resume?replacesLast:(manual || retry);
        if(manual && Displayed!=null && HistoryTurn.FinishFiltered(Displayed.FinishReason))
            return new TurnExecutionResult {ErrorMessage="该片段已被服务过滤，请重新生成。"};
        var context=(resume?fragmentContext:State).DeepClone();
        if(resume && fragmentProvider!=null && (fragmentProvider!=client.ProviderKind ||
            !String.Equals(fragmentModel,client.DisplayModelName,StringComparison.Ordinal)))
            return new TurnExecutionResult{ErrorMessage="文字服务或模型已更改。请切回原服务续写，或放弃片段后重新发送。"};
        var scratch=new DirectorSession(context);
        if(resume)
        {
            if(replace && scratch.State.History.Count>0)scratch.State.History.RemoveAt(scratch.State.History.Count-1);
            scratch.State.History.Add(Fragment.SingleVersion());
            prompt=Fragment.PromptVersion; refs=Fragment.ReferenceVersion;
            sourceEdit=Fragment.SourceEdit??sourceEdit;
        }
        var incoming=new DraftStream();
        Action<string> receive=part=>{incoming.Append(part); if(delta!=null)delta(part);};
        var result=await scratch.ExecuteCoreAsync(snap,action,raw,retry,client,sendSeed,prompt,refs,receive,
            label=>{incoming.Stage(label);if(stage!=null)stage(label);},token,seed).ConfigureAwait(false);
        LastRequests.Clear();
        LastRequests.AddRange(scratch.LastRequests);
        HistoryTurn candidate;
        if(result.Committed)
        {
            candidate=scratch.State.History.Last().SingleVersion();
            if(!manual)candidate.SourceEdit=sourceEdit;
            if(!HistoryTurn.FinishBlocked(candidate.FinishReason))
            {
                if(replace && State.History.Count>0)
                {
                    var previous=State.History.Last();
                    if(previous.DraftId==candidate.DraftId)
                    {
                        result.Committed=false;
                        result.ErrorMessage="没有新增文字，已保留原稿。";
                        return result;
                    }
                    KeepVersions(candidate,previous,State.ConfirmedDraftId);
                    if(!manual || resume)InvalidateTurnBindings(previous);
                    else if(State.SelectedProposalTurnId==previous.DraftId)ClearSelectedProposal();
                    State.History.RemoveAt(State.History.Count-1);
                }
                if(resume) { State.OutputLanguage=context.OutputLanguage; State.SystemLanguage=context.SystemLanguage; }
                State.History.Add(candidate);
                Revision++;
                DropFragment();
                return result;
            }
        }
        else
        {
            string text;
            text=incoming.CleanText();
            if(String.IsNullOrWhiteSpace(text))return result;
            if(manual)
            {
                candidate=scratch.State.History.Last().SingleVersion();
                string fresh=PolishText.FreshPart(candidate.AssistantText,text);
                if(String.IsNullOrWhiteSpace(fresh))return result;
                candidate.AssistantText=PromptComposer.JoinContinuation(candidate.AssistantText,fresh);
                candidate.DraftId=Guid.NewGuid().ToString("N");
            }
            else
            {
                List<HistoryTurn> past;
                DirectorActionKind resolved;
                string expanded;
                ResolveTurnInputs(snap,scratch.State,action,raw,retry,out past,out resolved,out expanded);
                candidate=new HistoryTurn { DraftId=Guid.NewGuid().ToString("N"), UserText=expanded,
                    AssistantText=text,OriginAction=resolved,WasProposalTurn=PromptComposer.IsProposalTurn(context,resolved,past.Count),
                    PromptVersion=prompt,ReferenceVersion=refs,SourceEdit=sourceEdit,
                    Seed=client.IsLocal||sendSeed?seed??context.Params.Seed:-1 };
            }
            candidate.FinishReason=HistoryTurn.Interrupted;
        }
        Hold(candidate,replace,context);
        fragmentProvider=client.ProviderKind;fragmentModel=client.DisplayModelName;
        result.Committed=false;
        result.Incomplete=true;
        result.AssistantText=candidate.AssistantText;
        return result;
    }
}

// Preserve completion boundaries. A stray closing tag in a continuation cannot erase an earlier reply.
internal sealed class DraftStream
{
    readonly StringBuilder part=new StringBuilder();
    string preceding="";
    internal void Append(string value) { lock(part)part.Append(value); }
    internal void Stage(string label)
    {
        if(label!=null && label.StartsWith("自动续写 #",StringComparison.Ordinal))Next();
    }
    internal void Next()
    {
        lock(part){ preceding=CleanText();part.Clear(); }
    }
    internal string CleanText()
    {
        lock(part){
            string next=SseParser.CleanReply(part.ToString());
            return PromptComposer.JoinContinuation(preceding,PolishText.FreshPart(preceding,next));
        }
    }
}
