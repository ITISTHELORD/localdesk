using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LocalDesk;

internal static class RunHandoffPresentation
{
    internal static string Create(ChatMessage reply,RunCheckpoint? pending,SavedProject? policy,bool chatWebAllowed)
    {
        bool buildFailed=reply.BuildCheck is { ExitCode: not 0 };
        bool focusedFailed=reply.Focused is { Passed: false };
        bool attention=pending!=null||!reply.Successful||buildFailed||focusedFailed;
        var changes=reply.VerifiedFiles.Where(f=>!f.Undone).ToArray();
        var report=new StringBuilder();
        report.AppendLine(attention?"Outcome: Needs attention.":"Outcome: Completed.");
        report.AppendLine(reply.ProjectUsed!=null
            ?"Scope: Original project workspace; private paths omitted."
            :"Scope: Chat run; no project workspace recorded.");
        if(reply.ReadOnlyAudit)report.AppendLine("Route: Native read-only evidence inspection.");
        report.AppendLine(changes.Length==0
            ?"Changes: No file changes verified."
            :$"Changes: {changes.Length} verified ({changes.Count(f=>f.Change=="Added")} added, {changes.Count(f=>f.Change=="Modified")} modified, {changes.Count(f=>f.Change=="Deleted")} deleted). See Review results for individual files.");
        if(changes.Any(f=>f.ArchiveMatch!=null))
            report.AppendLine($"- {changes.Count(f=>f.ArchiveMatch!=null)} additions match an archive entry; not proof of implementation.");
        if(reply.VerifiedFiles.Any(f=>f.Undone))
            report.AppendLine($"- {reply.VerifiedFiles.Count(f=>f.Undone)} verified changes were subsequently undone.");
        report.AppendLine("Recorded checks: "+RunReport.Checks(reply)+".");
        if(reply.CodeVerification!=null||reply.TestVerification!=null)
            report.AppendLine("Additional compile evidence is available in the original result. It is not proof of runtime behaviour.");
        if((reply.CheckSetup?.BuildTarget!=null||pending?.BuildTarget!=null)&&reply.BuildCheck==null)
            report.AppendLine("- Configured build: not recorded as run.");
        if((reply.CheckSetup?.FocusedCheck!=null||pending?.FocusedCheck!=null)&&reply.Focused==null)
            report.AppendLine("- Configured focused check: not recorded as run.");
        if(reply.PeerReviewRequired)
            report.AppendLine("- Code review: "+ReviewState(reply.PeerReviewVerdict)+".");
        if(reply.TestReviewRequired)
            report.AppendLine("- Test review: "+ReviewState(reply.TestReviewVerdict)+".");
        if(pending!=null)
        {
            report.AppendLine(pending.AgentDone
                ?"Checkpoint: work was saved; checks or file verification may still be pending."
                :"Checkpoint: project run was interrupted; do not assume the last step finished.");
            if(pending.Plan.Count>0)report.AppendLine($"- Checklist: {pending.Plan.Count(item=>item.Done)}/{pending.Plan.Count} marked complete; not independent verification.");
        }
        else if(reply.PauseReason!=null)
            report.AppendLine("Paused: see the original result and Activity for the reason; not copied into this handoff.");
        if(reply.EvidenceNote!=null)report.AppendLine("Evidence note: see Review results for any stated limitations.");
        if(reply.ProjectUsed!=null)
        {
            report.AppendLine("Current scope settings (not proof a tool was approved or used in the original run):");
            report.AppendLine("- Project edit preset: "+(policy?.ApproveProjectEdits==true?"on":"off")+"; configured-check preset: "+(policy?.ApproveConfiguredChecks==true?"on":"off")+".");
            report.AppendLine("- Chat web permission: "+(chatWebAllowed?"on":"off")+". Saved tests inherit none of these permissions.");
        }
        report.AppendLine("Next: "+(pending!=null?"Review the saved checkpoint and Activity. Do not retry an uncertain action."
            :(buildFailed||focusedFailed)?"Inspect the original failed check. Replay can repeat only a supported local text check, not commands or edits."
            :attention?"Inspect the original result and decide what needs a fresh, approved run."
            :reply.ReadOnlyAudit?"Verify remaining runtime claims separately before making changes."
            :"Review the verified files and perform any manual checks not recorded here."));
        return report.ToString().TrimEnd();
    }
    static string ReviewState(string? state)=>state switch
    {
        "approved" or "pass" or "passed"=>"recorded pass",
        "needs_review" or "failed"=>"needs review",
        null or ""=>"not recorded",
        _=>"recorded; see original result"
    };
}

public sealed partial class MainWindow
{
    void AddRunHandoffActions(StackPanel panel,ChatMessage message,Window owner)
    {
        if(message.Role!="assistant"||message.ProjectUsed==null)return;
        var chat=current;
        var project=message.ProjectUsed;
        var pendingForRun=RunJournal.Load(store.Root,chat.Id);
        if(pendingForRun?.Reply!=message.Marker)pendingForRun=null;
        if(!RunTestLibrary.HasRunRecord(message,pendingForRun))return;
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        actions.Children.Add(Button("Run handoff",async(_,_)=>await ShowRunHandoff(message,chat,owner)));
        var feedback=EvidenceText("");
        var save=Button("Save as test",(_,_)=>{
            try{
                if(!ReferenceEquals(chat,current)||!RunTestLibrary.MatchesProject(current.Project,project)||
                    !RunTestLibrary.EligibleScope(current.Project,preferences.Folder))
                {feedback.Text="Open this run's original local project to save a test.";return;}
                var saved=RunTestLibrary.Save(store.Root,chat.Id,project,message,RunJournal.Load(store.Root,chat.Id));
                feedback.Text=saved.ReplayKind==RunTestLibrary.CaptureOnly
                    ?"Saved as a capture-only case. This run's tools, commands or edits cannot be replayed."
                    :"Saved the original read-only text check. No command, tool or edit was copied.";
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {feedback.Text="Could not save this case into the local test library.";}
        });
        actions.Children.Add(save);
        actions.Children.Add(Button("Saved tests",async(_,_)=>await ShowRunTestLibraryFrom(owner)));
        foreach(var action in actions.Children)action.Margin=new Thickness(0,0,8,4);
        panel.Children.Add(actions);
        panel.Children.Add(feedback);
    }

    async Task ShowRunHandoff(ChatMessage reply,Conversation chat,Window owner)
    {
        var pending=RunJournal.Load(store.Root,chat.Id);
        if(pending?.Reply!=reply.Marker)pending=null;
        var policy=reply.ProjectUsed is { } folder?Projects.Find(folder):null;
        var dlg=UtilityWindow("Run handoff",760,600);
        dlg.Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={
            EvidenceText("This copyable handoff omits the request, reply text, private paths, log contents and tool arguments."),
            new TextBox{Text=RunHandoffPresentation.Create(reply,pending,policy,chat.AllowWebSearch),
                Height=440,IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap},
            Button("Close",(_,_)=>dlg.Close())
        }};
        await dlg.ShowDialog(owner);
    }

    Task ShowRunTestLibrary()=>ShowRunTestLibraryFrom(this);

    async Task ShowRunTestLibraryFrom(Window owner)
    {
        if(busy||sendingRequest)return;
        var chat=current;
        var project=chat.Project;
        if(!RunTestLibrary.EligibleScope(project,preferences.Folder))
        {status.Text="Open a specific local project to view its saved tests.";return;}
        var dialog=UtilityWindow("Saved run tests",735,490);
        var rows=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};
        var details=EvidenceText("");
        var feedback=EvidenceText("");
        var replay=Button("Replay read-only check",null);
        var remove=Button("Remove saved case",null);
        SavedRunTest[] items=[];
        bool running=false;
        bool StillInScope()=>ReferenceEquals(chat,current)&&RunTestLibrary.MatchesProject(project,chat.Project)&&
            RunTestLibrary.EligibleScope(project,preferences.Folder);
        ChatMessage? Original(SavedRunTest test)=>chat.Messages.SingleOrDefault(m=>m.Marker==test.Reply&&m.Role=="assistant");
        SavedRunTest? Selected()=>rows.SelectedIndex>=0&&rows.SelectedIndex<items.Length?items[rows.SelectedIndex]:null;
        void Explain()
        {
            var choice=Selected();
            remove.IsEnabled=!running&&choice!=null;
            replay.IsEnabled=!running&&choice!=null&&choice.ReplayKind!=RunTestLibrary.CaptureOnly&&Original(choice)!=null&&
                RunJournal.Load(store.Root,chat.Id)==null;
            if(choice==null){details.Text="No saved cases for this chat and project.";return;}
            string historical=choice.OriginalPassed is { } ok?(ok?"passed":"failed"):"not replayable";
            string last=choice.LastReplayUtc is { } when?$" Last replay: {choice.LastStatus?.ToLowerInvariant()} ({when.ToLocalTime():g}).":" No replay yet.";
            details.Text=$"Original run: {choice.OriginalOutcome}. Recorded text check: {historical}.{last}"+(Original(choice)==null?" The original run is no longer available.":"")
                +(RunJournal.Load(store.Root,chat.Id)!=null?" A saved project run needs review before replay.":"");
        }
        void Refresh(string? select=null)
        {
            try{
                items=RunTestLibrary.List(store.Root,chat.Id,project);
                rows.ItemsSource=items.Select(x=>$"{x.CreatedUtc.ToLocalTime():g} · {x.ReplayKind} · {x.Id[..6]}").ToArray();
                int selected=Array.FindIndex(items,x=>x.Id==select);
                rows.SelectedIndex=items.Length==0?-1:Math.Max(selected,0);
                Explain();
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {items=[];rows.ItemsSource=Array.Empty<string>();Explain();feedback.Text="Could not open the local test library.";}
        }
        rows.SelectionChanged+=(_,_)=>Explain();
        replay.Click+=async(_,_)=>{
            if(running||!StillInScope()||Selected() is not { } choice)return;
            running=true;
            rows.IsEnabled=false;
            Explain();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try{
                var result=await RunTestLibrary.Replay(project,preferences.Folder,choice,Original(choice),RunJournal.Load(store.Root,chat.Id),timeout.Token);
                RunTestLibrary.RecordReplay(store.Root,chat.Id,project,choice,result);
                feedback.Text=result.Status+": "+result.Reason;
            }catch(OperationCanceledException){feedback.Text="Skipped: read-only check timed out.";}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {feedback.Text="Could not finish saving the check outcome. No other step was rerun.";}
            finally{running=false;rows.IsEnabled=true;Refresh(choice.Id);}
        };
        remove.Click+=(_,_)=>{
            if(running||!StillInScope()||Selected() is not { } choice)return;
            try{RunTestLibrary.Remove(store.Root,chat.Id,project,choice.Id);feedback.Text="Removed the saved case only; original history is unchanged.";Refresh();}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {feedback.Text="Could not remove the saved case.";}
        };
        dialog.Closing+=(_,e)=>{if(running)e.Cancel=true;};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={
            EvidenceText("Cases are private to this local project and chat. Prompt, response, file paths, check text and tool arguments are not copied."),
            EvidenceText("Replay only reads the original recorded Text present or Text absent file. It does not rerun the model, tools, commands, writes or an interrupted workflow."),
            rows,details,feedback,replay,remove,Button("Close",(_,_)=>dialog.Close())
        }}};
        Refresh();
        await dialog.ShowDialog(owner);
    }
}

