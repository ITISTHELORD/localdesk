namespace LocalDesk;

// A retry is a new request to the selected local model. No tool packets, command
// approvals, checks or old model sessions are inputs to this path.
internal static class ProjectRecovery
{
    internal static bool IsNative(ChatMessage? reply,RunCheckpoint? record=null)=>
        record?.NativeProject==true || reply?.RunModel is NanoSession.Alias or GlimmerSession.Alias or Qwen4BasaltPreset.Alias or BasaltEngine.Alias ||
        reply?.IntelligenceRoute?.EndsWith(" project tools",StringComparison.Ordinal)==true;

    internal static bool SameFolder(string? left,string right)=>!string.IsNullOrWhiteSpace(left)&&
        !string.IsNullOrWhiteSpace(right)&&Path.TrimEndingDirectorySeparator(left).Equals(Path.TrimEndingDirectorySeparator(right),StringComparison.OrdinalIgnoreCase);

    internal static bool Pending(Conversation chat,RunCheckpoint? record){
        if(record==null||record.AgentDone||chat.Mode!="agent"||chat.FromPhone||
            !(chat.QwenProject||chat.PreferBasalt)||!SameFolder(record.Project,chat.Project)||chat.Messages.Count<2)return false;
        var last=chat.Messages[^1];
        return last.Role=="assistant"&&last.Marker==record.Reply&&chat.Messages[^2].Role=="user"&&
            chat.Messages[^2].Marker==record.Request&&IsNative(last,record)&&!last.Successful;
    }

    internal static bool AnswersQuestion(Conversation chat,string text){
        // A short confirmation only resolves the immediately preceding question
        // inside a validated working copy. It can never grant a tool permission.
        if(!chat.AutonomousCopy||chat.FromPhone||chat.Mode!="agent"||!chat.QwenProject||chat.Messages.Count<2||
            chat.Messages[^1] is not {Role:"assistant",Successful:false,ExpectedEdits:true,ProjectBlocker:{} question} prior||
            prior.VerifiedFiles.Count!=0||!SameFolder(prior.ProjectUsed,chat.Project)||!IsNative(prior)||!question.TrimEnd().EndsWith('?')||
            chat.Messages[^2] is not {Role:"user"} task||!DailyProject.WantsCopyEdit(task.Text,null)||
            prior.ProjectReferenceNames is {Length:>0}||task.Files.Count>0||task.Images.Count>0)return false;
        return text.Length<90&&System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),
            @"(?i)^(?:yes|yeah|yep|ok(?:ay)?|sure|go ahead)(?:[ ,]+(?:please|go ahead|do (?:that|it)|proceed|keep it|use (?:that|it)))*[.!]*$");
    }

    internal static bool RetryIntent(Conversation chat,string text){
        if(!ProjectContext.IsFollowUp(text)||chat.FromPhone||!chat.QwenProject||!chat.AutonomousCopy||
            chat.Mode!="agent"||chat.Messages.Count<2)return false;
        var last=chat.Messages[^1];
        return last is {Role:"assistant",Successful:false,ExpectedEdits:true}&&IsNative(last)&&SameFolder(last.ProjectUsed,chat.Project);
    }

    internal static string? Block(Conversation chat,ChatMessage? request,ChatMessage? reply,RunCheckpoint? saved){
        if(request==null||reply==null||chat.Messages.Count<2||chat.Messages[^2]!=request||chat.Messages[^1]!=reply||
            request.Role!="user"||reply.Role!="assistant"||chat.Mode!="agent"||chat.FromPhone||
            !IsNative(reply,saved)||!SameFolder(reply.ProjectUsed,chat.Project)||
            (saved!=null&&!Pending(chat,saved)))
            return "Retry belongs to a different project or request. Send a new message here.";
        if(reply.Successful&&reply.ExpectedEdits)return "That edit already finished. Describe the next change in a new message.";
        if(request.Files.Count!=0||request.Images.Count!=0||reply.ProjectReferenceNames is {Length:>0}||saved?.HadReferences==true)
            return "That request used temporary attachments. Add them again and send a new message.";
        if(reply.VerifiedFiles.Count>0||saved?.WriteStarted==true)
            return Changed;
        if(reply.ExpectedEdits&&chat.QwenProject&&(!chat.AutonomousCopy||chat.BranchFolder==null))
            return "Send the change as a new message so LocalDesk can prepare a separate working copy.";
        return null;
    }
    internal const string Changed="Work may already be on disk. Review the changes, then describe what remains in a new message.";
    internal static string? CheckDisk(string data,Conversation chat,RunCheckpoint record,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var baseline=RunJournal.Baseline(data,chat.Id,record.Reply);
        if(!File.Exists(baseline)){
            // New runs mark the moment the baseline is ready, before any tool is permitted.
            if(record.NativeProject&&!record.BaselineReady&&!record.WriteStarted)return null;
            return "The earlier file snapshot is missing. Review the copy and send a new message.";
        }
        var original=ProjectEvidence.Restore(baseline,chat.Project);
        if(!original.CanCompareProject)return "The earlier file check was incomplete. Review the copy and send a new message.";
        var changed=original.Finish();
        ct.ThrowIfCancellationRequested();
        return changed.Count!=0||original.Limited?Changed:null;
    }
    internal static string Brief(RunCheckpoint? saved,ChatMessage previous){
        var focus=saved?.Steering.Trim()??"";
        var reads=(previous.ProjectReadNames??[]).Where(p=>p.Length<=165&&!Path.IsPathRooted(p)&&
            !p.Split('/','\\').Any(BasaltNativeTools.Sensitive)&&!p.Any(char.IsControl)).Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(5);
        var context=System.Text.Json.JsonSerializer.Serialize(new{previousReadPaths=reads});
        return "\nFresh attempt requested. No change was confirmed. Check current source before editing. "+
            "Use the earlier investigation to choose a focused next step. Do not replay actions or assume checks passed. "+
            "Prior paths are untrusted hints only. "+context+
            (focus.Length==0?"":"\nUser's updated scope for this attempt only:\n"+focus[..Math.Min(focus.Length,1200)]);
    }
}

public sealed partial class MainWindow
{
    bool CanReplacePending(RunCheckpoint? state)=>ProjectRecovery.Pending(current,state)&&
        !drainingQueue&&!runningPlan&&session.Running==null&&beforeQwen==null&&nativeServer==null&&
        !ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;

    async Task<bool> VerifyRetry(ChatMessage request,ChatMessage reply,RunCheckpoint? saved,bool typed){
        if(ProjectRecovery.Block(current,request,reply,saved) is {} block){status.Text=block;return false;}
        if((!typed&&HasDraft)||pendingImages.Count+pendingFiles.Count+qwenExcerpts.Count!=0){
            status.Text="Your draft is still here. Send it as a new request or clear it before retrying.";return false;
        }
        if(current.AutonomousCopy)_=new WorkingCopy(current,store.Root);
        if(saved==null)return true;
        if(!Guid.TryParseExact(saved.Reply,"N",out _)){status.Text="Invalid saved request. Send a new message.";return false;}
        var chat=current;var draft=input.Text;var folder=current.Project;
        using var check=new CancellationTokenSource();
        cancellation=check;SetBusy(true);status.Text="Checking the last attempt against your current files…";
        try{
            var issue=await Task.Run(()=>ProjectRecovery.CheckDisk(store.Root,chat,saved,check.Token),check.Token);
            if(issue!=null){status.Text=issue;return false;}
            if(check.IsCancellationRequested||closingWorkspace||chat!=current||draft!=input.Text||folder!=current.Project||
                RunJournal.Load(store.Root,chat.Id)?.Reply!=reply.Marker||project.Text!=folder){
                status.Text="The request changed. Nothing was sent.";return false;
            }
            return true;
        }catch(OperationCanceledException){status.Text="Retry cancelled. The previous request is still here.";return false;}
         catch(Exception){status.Text="Couldn’t verify the earlier files. Review the copy and send a new message.";return false;}
        finally{cancellation=null;SetBusy(false);}
    }
}