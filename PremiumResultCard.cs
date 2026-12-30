using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace LocalDesk;

internal enum PremiumResultKind { Writing, Evidence, Code }

internal sealed record PremiumResultPresentation(PremiumResultKind Kind,string Title,string Status,string Fact,string Next)
{
    internal static PremiumResultKind? Classify(ChatMessage message)
    {
        if(message.Role!="assistant"||message.Summary is null)return null;
        if(!message.ReadOnlyAudit&&(message.ExpectedEdits||message.VerifiedFiles.Count>0||message.BuildCheck!=null||
            message.Focused!=null||message.CheckSetup!=null||message.CodeVerification!=null||message.TestVerification!=null))
            return PremiumResultKind.Code;
        if(message.WritingQualityStatus is not null)return PremiumResultKind.Writing;
        if(message.ReadOnlyAudit||message.ArchiveCompletion is not null||message.DocumentEvidence.Count>0||
            message.DocumentSources.Count>0||message.ArchiveCoverage.Count>0||message.ArchiveEvidence.Count>0)
            return PremiumResultKind.Evidence;
        return null;
    }

    internal static PremiumResultPresentation? Create(ChatMessage message)
    {
        if(Classify(message) is not { } kind)return null;
        var active=message.VerifiedFiles.Where(f=>!f.Undone).ToArray();
        int copies=active.Count(f=>f.ArchiveMatch!=null);
        bool concerns=!message.Successful||message.PauseReason!=null||message.BuildCheck is { ExitCode: not 0 }||
            message.Focused is { Passed: false }||message.CodeVerification?.ErrorCount>0||message.TestVerification?.ErrorCount>0||
            message.PeerReviewRequired&&message.PeerReviewVerdict!="pass"||message.TestReviewRequired&&message.TestReviewVerdict!="pass"||
            message.WritingQualityStatus=="Needs attention"||message.AnswerQualityStatus=="Needs attention"||
            message.ArchiveCompletion=="Needs attention"||message.CollaborationState is "Round limit reached; unresolved concerns" or
                "Repeated concerns; stopped" or "Review needs attention" or "Discussion agreed; original concerns require verified follow-up" or
                "Interrupted; review required" or "Local Ollama required"||
            message.CollaborationState?.StartsWith("Discussion failed:",StringComparison.Ordinal)==true||
            message.ExpectedEdits&&active.Length==copies;
        bool pendingChecks=message.CheckSetup?.BuildTarget!=null&&message.BuildCheck==null||
            message.CheckSetup?.FocusedCheck!=null&&message.Focused==null;
        string status=concerns||pendingChecks?"Needs attention":"Completed";
        string title,fact,next;
        switch(kind)
        {
            case PremiumResultKind.Code:
                title=message.ProjectUsed!=null?"Project result":"Code answer";
                var recorded=new List<string>();
                if(message.BuildCheck!=null)recorded.Add(message.BuildCheck.ExitCode==0?"Build passed":"Build failed");
                if(message.Focused!=null)recorded.Add(message.Focused.Passed?"Focused check passed":"Focused check failed");
                if(message.ProjectUsed!=null||message.ExpectedEdits)
                    recorded.Add(active.Length==0?"No verified file changes":$"{active.Length} verified file change(s)");
                if(copies>0)recorded.Add($"{copies} archive match(es), not proof of implementation");
                if(message.CodeVerification is {Status:"Compiled"})recorded.Add("Source compiled");
                if(message.TestVerification is {Status:"Test code compiled"})recorded.Add("Test code compiled; not run by this check");
                if(pendingChecks)recorded.Add("Configured check not recorded");
                if(recorded.Count==0)recorded.Add("No independent build or focused check recorded");
                fact=string.Join(" · ",recorded);
                if(!concerns&&!pendingChecks&&(message.BuildCheck?.ExitCode==0||message.Focused?.Passed==true))
                    status="Verified checks";
                next=concerns?"Review the failed or unresolved checks before relying on the changes."
                    :pendingChecks?"Check what was skipped before calling this run verified."
                    :message.ProjectUsed is not null?"Review changes and verify runtime behavior if it was not checked."
                    :"Review compile details; runtime behavior requires a separate check.";
                break;
            case PremiumResultKind.Writing:
                title="Writing draft";
                fact=message.WritingQualityStatus switch {
                    "Checks passed"=>"Writing checks passed; this is not editorial approval.",
                    "Needs attention"=>"A writing check flagged something for review.",
                    _=>"Draft output; no passed writing check recorded."
                };
                next=concerns?"Review the draft and writing notes before using it.":"Review the full draft before sharing it.";
                break;
            default:
                title=message.ReadOnlyAudit?"Project evidence":"Evidence answer";
                if(message.ReadOnlyAudit)
                    fact="Read-only source inspection; no build, test or edits performed.";
                else if(message.DocumentEvidence.Count>0)
                    fact=$"{message.DocumentEvidence.Count} saved passage reference(s); recheck originals before relying on them.";
                else if(message.ArchiveCoverage.Count>0||message.ArchiveEvidence.Count>0)
                    fact="Archive evidence recorded; coverage and completeness are listed below.";
                else
                    fact="No exact passage reference was recorded.";
                next=concerns?"Open sources and coverage to inspect the unresolved evidence."
                    :message.ReadOnlyAudit?"Check remaining runtime claims separately.":"Open sources and coverage to verify a passage.";
                break;
        }
        return new(kind,title,status,fact,next);
    }
}

public sealed partial class MainWindow
{
    Control BuildPremiumResultCard(ChatMessage message,bool showPrimaryAnswer)
    {
        var info=PremiumResultPresentation.Create(message)??throw new InvalidOperationException("This message has no specialised result.");
        var neutral=info.Kind switch {
            PremiumResultKind.Writing=>"#B9AEEC",
            PremiumResultKind.Evidence=>"#95D1D1",
            _=>"#A6C3EE"
        };
        bool caution=info.Status=="Needs attention";
        string stateColor=caution?"#F2C084":info.Status=="Verified checks"?"#A8E6BC":neutral;
        var heading=new WrapPanel{Orientation=Orientation.Horizontal};
        heading.Children.Add(new TextBlock{Text=info.Title,FontSize=14,FontWeight=FontWeight.Bold,
            Foreground=Brush(neutral),Margin=new Thickness(0,0,9,2)});
        heading.Children.Add(new Border{Background=Brush(caution?"#473528":"#2A3948"),CornerRadius=new CornerRadius(8),
            Padding=new Thickness(7,2),Margin=new Thickness(0,0,0,2),Child=new TextBlock{Text=info.Status,
                FontSize=11,FontWeight=FontWeight.SemiBold,Foreground=Brush(stateColor)}});
        var body=new StackPanel{Spacing=5,Children={heading,EvidenceText(info.Fact)}};
        var answer=string.IsNullOrWhiteSpace(message.Text)?message.Summary??"":message.Text;
        if(showPrimaryAnswer&&!string.IsNullOrWhiteSpace(answer))
        {
            // The actual original answer remains selectable and renders only if requested for a long response.
            if(answer.Length<=480)body.Children.Add(RenderMarkdown(answer,Math.Max(13,ChatTextSize-1)));
            else
            {
                if(info.Kind!=PremiumResultKind.Code)
                    body.Children.Add(new SelectableTextBlock{Text=RunReport.Excerpt(answer,340),TextWrapping=TextWrapping.Wrap,
                        FontSize=Math.Max(13,ChatTextSize-1)});
                body.Children.Add(LazyResultSection(info.Kind==PremiumResultKind.Writing?"Full draft":"Full answer",
                    ()=>RenderMarkdown(answer,ChatTextSize)));
            }
        }
        body.Children.Add(new TextBlock{Text=info.Next,FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brush("#C2CECD")});
        string detailsLabel=info.Kind switch {PremiumResultKind.Writing=>"Writing notes",PremiumResultKind.Evidence=>"Sources and coverage",
            _=>"Changes and checks"};
        body.Children.Add(LazyResultSection(detailsLabel,()=>BuildPremiumSupportingDetails(message,info)));

        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        void Action(string label,EventHandler<Avalonia.Interactivity.RoutedEventArgs> execute)
        {
            var button=Button(label,execute,"#253340");
            button.Padding=new Thickness(7,3);button.Margin=new Thickness(0,0,4,2);button.FontSize=12;
            actions.Children.Add(button);
        }
        if(!string.IsNullOrWhiteSpace(answer))
            Action(info.Kind==PremiumResultKind.Writing?"Copy draft":"Copy answer",async(_,_)=>{
                try{if(Clipboard is {} clipboard){await clipboard.SetTextAsync(answer);status.Text="Response copied.";}}
                catch(Exception e){status.Text=e.Message;}
            });
        if(message.ProjectUsed!=null||message.Artifacts.Count>0)Action("Review results",async(_,_)=>await ReviewResults(message,preferDock:true));
        var index=current.Messages.IndexOf(message);
        if(index>=0)Action("Branch",async(_,_)=>await BranchChat(message));
        body.Children.Add(actions);
        return new Border{Child=body,Padding=new Thickness(9,7),CornerRadius=new CornerRadius(8),
            Background=Brush("#202C38"),BorderBrush=Brush(neutral),BorderThickness=new Thickness(2,1,1,1)};
    }

    static Expander LazyResultSection(string title,Func<Control> build)
    {
        var expander=new Expander{Header=title,IsExpanded=false};
        expander.PropertyChanged+=(_,change)=>{
            if(change.Property==Expander.IsExpandedProperty&&expander.IsExpanded&&expander.Content==null)
                expander.Content=build();
        };
        return expander;
    }

    Control BuildPremiumSupportingDetails(ChatMessage message,PremiumResultPresentation info)
    {
        var panel=new StackPanel{Spacing=5,Margin=new Thickness(5,3)};
        var alternate=new WrapPanel{Orientation=Orientation.Horizontal};
        void Other(string label,EventHandler<Avalonia.Interactivity.RoutedEventArgs> execute)
        {
            var b=Button(label,execute);
            b.Margin=new Thickness(0,0,4,3);
            alternate.Children.Add(b);
        }
        if(info.Kind==PremiumResultKind.Code&&message.ProjectUsed is { } folder)
        {
            panel.Children.Add(EvidenceText(RunReport.Checks(message)));
            if(message.BuildCheck?.LogPath is { } buildLog&&File.Exists(buildLog))
                panel.Children.Add(EvidenceLink("View build log",buildLog,this));
            if(message.Focused?.LogPath is { } testLog&&File.Exists(testLog))
                panel.Children.Add(EvidenceLink("View focused check log",testLog,this));
            foreach(var file in message.VerifiedFiles.Where(file=>!file.Undone).Take(6))
            {
                var relative=WorkspaceScope.RelativeFile(folder,file.Path);
                if(relative!=null)panel.Children.Add(EvidenceText(file.Change+": "+relative+(file.ArchiveMatch!=null?" (archive match)":"")));
                else panel.Children.Add(EvidenceText("A verified change was outside the displayed project scope. See Review results."));
            }
            if(message.VerifiedFiles.Count(file=>!file.Undone)>6)
                panel.Children.Add(EvidenceText("Showing the first six active changes. See Review results for all files and diffs."));
        }
        if(message.CodeVerification is { } code)panel.Children.Add(EvidenceText(code.Status+": "+code.Detail));
        if(message.TestVerification is { } tests)panel.Children.Add(EvidenceText(tests.Status+": "+tests.Detail));
        if(message.AnswerRequirements.Count>0)
            foreach(var item in message.AnswerRequirements.Take(10))
                panel.Children.Add(EvidenceText(item.Status+" · "+item.Description+" "+item.Detail));
        foreach(var item in message.ReviewDiagnostics.Take(8))panel.Children.Add(EvidenceText(item));
        if(info.Kind==PremiumResultKind.Writing)
        {
            if(message.WritingQualityStatus is { } writing)panel.Children.Add(EvidenceText("Writing checks: "+writing));
            if(message.EvidenceNote is { } note&&message.ProjectUsed==null)panel.Children.Add(EvidenceText(note));
        }
        if(message.DocumentEvidence.Count>0||message.DocumentSources.Count>0||
            message.ArchiveCoverage.Count>0||message.ArchiveEvidence.Count>0)
        {
            var sources=AnswerEvidencePanel(message,this);
            sources.IsExpanded=true;
            panel.Children.Add(sources);
        }
        else if(info.Kind==PremiumResultKind.Evidence)
            panel.Children.Add(EvidenceText(message.ReadOnlyAudit
                ?"Source locations and audit limits are in the original response and Review results."
                :"This answer did not record source links."));
        if(message.ProjectUsed!=null)AddEvidence(panel,message,alternate);
        else if(message.PauseReason is { } pause)panel.Children.Add(EvidenceText(pause));
        var answer=string.IsNullOrWhiteSpace(message.Text)?message.Summary??"":message.Text;
        if(!string.IsNullOrWhiteSpace(answer))Other("Read aloud",(_,_)=>ReadAloud(answer));
        if(message.ArchiveCoverage.Count>0)Other("Archive evidence",async(_,_)=>await ShowArchiveEvidence(message));
        if(message.IntelligenceRoute!=null)Other("Intelligence trace",async(_,_)=>await ShowIntelligenceTrace(message));
        if(message.AgentMessages.Count>0)Other("Agent conversation",async(_,_)=>await ShowAgentDiscussion(message));
        if(message.Diagnostics!=null)Other("Run diagnostics",async(_,_)=>await ShowDiagnostics(message.Diagnostics));
        if(WorkflowSkill(message) is { } skill)Other("Draft reusable skill",async(_,_)=>await EditSkillLibrary(skill));
        var index=current.Messages.IndexOf(message);
        if(index>0&&current.Messages[index-1].Role=="user")Other("Try another model",async(_,_)=>await Handoff(message));
        if(current.BranchFolder!=null&&message.ProjectUsed!=null)
            Other("Apply branch changes",async(_,_)=>await ApplyBranchChanges());
        if(message.CodeVerification is {TestBlocks:>0})
        {
            var note=EvidenceText("Source-only test bundle; not restored or executed.");
            panel.Children.Add(note);
            Other("Prepare isolated test bundle",(_,_)=>{
                try{note.Text="Source-only bundle saved: "+GeneratedTestBundle.Export(store.Root,message.Text)+" (not executed).";}
                catch(Exception ex){note.Text=ex.Message;}
            });
        }
        foreach(var file in message.Artifacts.Where(a=>File.Exists(a.Path)).Take(6))
            alternate.Children.Add(PreviewLink("Preview · "+file.Name,file.Path));
        if(alternate.Children.Count>0)panel.Children.Add(alternate);
        return panel;
    }
}

