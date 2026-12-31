using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class Desk
{
    Button DraftButton(string label,Action action)
    {
        var b=new Button{Content=label,Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,6,5,0),FontSize=12};
        b.Click+=delegate { if(!TextWorking)action(); };
        return b;
    }

    void AddVersionControls(StackPanel parent,HistoryTurn turn,int index)
    {
        if(turn.Alternatives.Count==0)return;
        var versions=turn.Alternatives.Concat(new[]{turn}).OrderBy(t=>t.Version).ToList();
        var row=new WrapPanel();
        foreach(var item in versions)
        {
            var v=item;
            var button=DraftButton(v.Version.ToString()+(v==turn?" ✓":""),()=>{
                if(directorSession.Fragment!=null || activeCompareResult!=null){
                    ShowDirectorBanner("请先处理当前片段或对比结果。",true);return;
                }
                string branch=directorSession.ChooseVersion(index,v.DraftId,promptCatalog.CaptureSnapshot(true).Hashes);
                SyncDirectorControlsFromSession();
                RebuildDirectorFeed();
                UpdateDirectorActionStates();
                ShowDirectorBanner(branch==""?"已切换版本。":"后续对话与确认状态已保存到分支「"+branch+"」。",false);
            });
            button.IsEnabled=v!=turn;
            button.ToolTip=FirstLineSnippet(v.AssistantText,64);
            row.Children.Add(button);
        }
        row.Children.Add(DraftButton("版本对比",()=>{
            int current=versions.IndexOf(turn);
            OpenDiff(versions.Select(v=>"第 "+v.Version+" 版").ToArray(),versions.Select(v=>v.AssistantText).ToArray(),
                current==0?1:current-1,current);
        }));
        parent.Children.Add(row);
    }

    void AddFragmentCard(StackPanel feed,HistoryTurn draft)
    {
        bool filtered=HistoryTurn.FinishFiltered(draft.FinishReason);
        var stack=new StackPanel();
        var title=new TextBlock{ Text=(filtered?"服务端过滤":HistoryTurn.FinishCut(draft.FinishReason)?"达到长度上限":"生成中断")+"  ·  已保留 "+draft.AssistantText.Length+" 字，未写入对话", FontSize=12,TextWrapping=TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty,"warning");
        stack.Children.Add(title);
        var text=new TextBox{Text=draft.AssistantText,IsReadOnly=true,Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            Margin=new Thickness(0,8,0,0),Padding=new Thickness(0),TextWrapping=TextWrapping.Wrap};
        text.SetResourceReference(TextBox.ForegroundProperty,"text");
        stack.Children.Add(text);
        var row=new WrapPanel();
        if(!filtered)row.Children.Add(DraftButton("继续生成",()=>SendDirectorTurn(DirectorActionKind.ManualContinue,false)));
        row.Children.Add(DraftButton("重新生成",RetryLastDirectorTurn));
        row.Children.Add(DraftButton("复制片段",()=>CopyToClipboard(draft.AssistantText,"已复制片段")));
        row.Children.Add(DraftButton("放弃片段并返回",()=>{
            directorSession.DropFragment(); RebuildDirectorFeed(); UpdateDirectorActionStates();
            ShowDirectorBanner("已返回原对话。",false);
        }));
        stack.Children.Add(row);
        var card=new Border{Child=stack,Padding=new Thickness(12),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1)};
        card.SetResourceReference(Border.BackgroundProperty,"panel");
        card.SetResourceReference(Border.BorderBrushProperty,"warning");
        feed.Children.Add(card);
    }

    void AddDraftNotes(StackPanel parent,string source,string text)
    {
        string note=PolishText.Review(source,text);
        if(note.Length==0)return;
        var hint=new TextBlock{Text=note,FontSize=12,Margin=new Thickness(0,7,0,0),TextWrapping=TextWrapping.Wrap};
        hint.SetResourceReference(TextBlock.ForegroundProperty,"warning");
        parent.Children.Add(hint);
    }
}
