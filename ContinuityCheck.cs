using System.Text.Json.Nodes;

namespace LocalDesk;
internal static class ContinuityCheck
{
    internal static async Task Live(string root){
        // No real chat or project data. Never reuse an existing fixture.
        var parent=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        var source=Directory.CreateDirectory(Path.Combine(parent,"source")).FullName;
        var data=Directory.CreateDirectory(Path.Combine(parent,"state")).FullName;
        var old="public static class Banner {\r\n    public const string Title = \"Draft\";\r\n}\r\n";
        var target="Spring"+Guid.NewGuid().ToString("N")[..5];
        var original=Path.Combine(source,"Banner.cs");
        File.WriteAllText(original,old);
        void Log(string text)=>File.AppendAllText(Path.Combine(root,"test.log"),$"{DateTime.Now:HH:mm:ss} {text}\n");
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(9));
        var ct=limit.Token;
        try{
            var work=WorkingCopy.Create(new Conversation{Mode="agent",Project=source,QwenProject=true,NanoProject=true},data,ct);
            var file=Path.Combine(work.Project,"Banner.cs");
            work.Messages.Add(new(){Text="Inspect the app heading. The new heading I want is "+target+"."});
            work.Messages.Add(new(){Role="assistant",Text="Banner.cs declares Banner.Title. The current heading is Draft.",ProjectUsed=work.Project,Successful=true,ReadOnlyAudit=true,ProjectReadNames=["Banner.cs"]});
            var request=new ChatMessage{Text="Please change it to the heading we just discussed. Keep everything else intact."};
            var failed=new ChatMessage{Role="assistant",Text="No edit was made.",ExpectedEdits=true,RunModel=NanoSession.Alias,ProjectUsed=work.Project,ProjectReadNames=["Banner.cs"]};
            work.Messages.Add(request);work.Messages.Add(failed);
            var checkpoint=new RunCheckpoint{Request=request.Marker,Reply=failed.Marker,Project=work.Project};
            RunJournal.Save(data,work.Id,checkpoint);
            new ProjectEvidence(work.Project,data,[]).SaveBaseline(RunJournal.Baseline(data,work.Id,failed.Marker));
            if(!ProjectRecovery.RetryIntent(work,"Try again")||ProjectRecovery.Block(work,request,failed,checkpoint)!=null||
               ProjectRecovery.CheckDisk(data,work,checkpoint,ct)!=null)throw new IOException("Retry preflight failed.");
            RunJournal.Supersede(data,work,checkpoint);
            var again=new ChatMessage{Text=request.Text};work.Messages.Add(again);
            var index=new ProjectSearchIndex(work.Project,data);
            var prompt=DailyProject.Guide(work.Project,data,null,ProjectContext.SearchQuery(work,request.Text),true,ct,index)+
                index.Resume([failed])+ProjectContext.Goal(work,again,work.Project,Log)+ProjectRecovery.Brief(checkpoint,failed);
            var guard=new WorkingCopy(work,data);
            using var model=await ProjectEngine.Start(work,ct,Log);
            var meter=new RateSummary();
            model.Meter=s=>{meter.Include(s);if(s.Finished)Log(meter.Format(s));};
            await BasaltNativeTools.Run(work.Project,prompt,true,16384,(m,t,c)=>model.Turn(m,t,true,c),guard.Allow,Log,ct,new ProjectRunMonitor(),index,true);
            if(!guard.HasChanges||guard.EditCount!=1||guard.Inspect(ct).Error.Length>0||File.ReadAllText(file)!=old.Replace("Draft",target)||
                File.ReadAllText(original)!=old)throw new IOException("Copy did not exactly match the requested change.");
            Log("PASS live Nano retry on a legacy checkpoint. Recalled a randomized heading, made one exact change in the copy, preserved CRLF and original, passed C# syntax check.");
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
}