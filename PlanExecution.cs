using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal static class PlanExecution
{
    internal static bool Verified(ChatMessage? reply)=>reply is {Successful:true, ProjectUsed:not null, PauseReason:null}
        && (reply.BuildCheck is {ExitCode:0} || reply.Focused is {Passed:true})
        && reply.BuildCheck is not {ExitCode:not 0} && reply.Focused is not {Passed:false}
        && (!reply.PeerReviewRequired||reply.PeerReviewVerdict=="pass")
        && (!reply.TestReviewRequired||reply.TestReviewVerdict=="pass");
    internal static void Check()
    {
        if(Verified(new ChatMessage{Successful=true,ProjectUsed="test",BuildCheck=new(0,"passed"),TestReviewRequired=true,TestReviewVerdict="needs_review"})||
           Verified(new ChatMessage{Successful=true,ProjectUsed="test",BuildCheck=new(0,"passed"),PeerReviewRequired=true,PeerReviewVerdict="needs_review"})||
           Verified(new ChatMessage{Successful=true,ProjectUsed="test"})||
           Verified(new ChatMessage{Successful=true,ProjectUsed="test",BuildCheck=new(1,"failed")})||
           !Verified(new ChatMessage{Successful=true,ProjectUsed="test",BuildCheck=new(0,"passed")}))throw new Exception("Plan verification gate failed.");
    }
}
public sealed partial class MainWindow
{
    bool runningPlan;
    async Task RunProjectPlan()
    {
        if(busy||sendingRequest||runningPlan||closingWorkspace)return;
        if(current.Mode!="agent"||!Directory.Exists(current.Project)||ollama.Compatible){status.Text="Choose an Ollama project-agent chat and project folder first.";return;}
        if(RunJournal.Load(store.Root,current.Id)!=null){status.Text="Recover or dismiss the unfinished run first.";return;}
        if(!string.IsNullOrWhiteSpace(input.Text)||pendingImages.Count>0||pendingFiles.Count>0){status.Text="Send or save the existing draft before running a checklist.";return;}
        if(current.Plan.All(p=>p.Done)){status.Text="No pending checklist items. Edit your project checklist first.";return;}
        if(session.Pending.Contains(current.Id)){status.Text="Remove this chat from the run queue first.";return;}
        var chat=current;
        var dlg=UtilityWindow("Run project checklist",750,560);
        var note=EvidenceText("Runs the reviewed pending items one at a time in this project. Existing tool approval rules still apply. Stops on failure, cancellation, missing verification, a changed draft or a changed chat. Successful checks are evidence, not proof that every requirement is satisfied.");
        var list=new ListBox{ItemsSource=chat.Plan.Where(x=>!x.Done).Select(x=>x.Task).ToArray(),Height=240};
        var auto=new CheckBox{Content="Continue automatically after a successful configured check",IsChecked=false};
        var repair=new CheckBox{Content="Allow ONE follow-up repair per checklist item when agent review finds concerns",IsChecked=false,IsEnabled=chat.CollaborationMode!="Off"&&(!string.IsNullOrWhiteSpace(chat.PeerReviewerModel)||!string.IsNullOrWhiteSpace(chat.TestSpecialistModel))};
        var confirm=Button("Run approved checklist",(_,_)=>dlg.Close(true));
        dlg.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,EvidenceText("Project: "+chat.Project),list,auto,repair,confirm,Button("Cancel",(_,_)=>dlg.Close(false))}};
        if(!await dlg.ShowDialog<bool>(this))return;
        if(!ReferenceEquals(chat,current))return;
        runningPlan=true;
        try
        {
            for(int index=0;index<chat.Plan.Count;index++)
            {
                if(chat.Plan[index].Done)continue;
                if(!ReferenceEquals(chat,current)||closingWorkspace||busy||sendingRequest||!string.IsNullOrWhiteSpace(input.Text)||pendingImages.Count>0||pendingFiles.Count>0||RunJournal.Load(store.Root,chat.Id)!=null)break;
                var item=chat.Plan[index];int before=chat.Messages.Count;
                input.Text="Execute ONLY checklist item "+(index+1)+": "+item.Task+"\nDo not execute the other checklist items yet. Verify this item using the configured checks; explicitly report any unmet requirements.";
                CaptureDraft();Save();AddActivity("plan",$"Starting item {index+1}: {item.Task}");
                await Send();
                if(!ReferenceEquals(current,chat)||closingWorkspace||manuallyStopped)break;
                var reply=chat.Messages.Count>before?chat.Messages.LastOrDefault(m=>m.Role=="assistant"):null;
                if(!PlanExecution.Verified(reply)&&repair.IsChecked==true&&AgentDiscussion.CanRepair(reply)&&!HasDraft&&!closingWorkspace&&!manuallyStopped&&RunJournal.Load(store.Root,chat.Id)==null)
                {
                    var original=reply!;
                    AddActivity("plan","One approved collaborative repair for item "+(index+1)+". Original tool approval rules apply.");
                    input.Text=AgentDiscussion.RepairPrompt(item.Task,original);CaptureDraft();Save();
                    var count=chat.Messages.Count;await Send();
                    if(!ReferenceEquals(current,chat)||closingWorkspace||manuallyStopped)break;
                    reply=chat.Messages.Count>count?chat.Messages.LastOrDefault(m=>m.Role=="assistant"):null;
                    // A follow-up must contain fresh observed edits and a passing configured check; never substitute discussion for evidence.
                    if(reply==null||reply.VerifiedFiles.All(f=>f.Undone)||!PlanExecution.Verified(reply))reply=null;
                }
                if(!PlanExecution.Verified(reply))
                {
                    status.Text="Checklist paused: item "+(index+1)+" needs verification or review.";
                    AddActivity("plan",status.Text);break;
                }
                chat.Plan[index]=item with{Done=true,Evidence=reply!.Marker};
                Save();AddActivity("plan","Configured check passed for item "+(index+1)+". Review its result in chat.");
                if(auto.IsChecked!=true)break;
            }
            if(ReferenceEquals(chat,current)&&chat.Plan.All(x=>x.Done))status.Text="Checklist completed; review the linked run evidence.";
        }
        catch(Exception e){status.Text="Checklist stopped: "+e.Message;}
        finally{runningPlan=false;ScheduleQueue();}
    }
}
