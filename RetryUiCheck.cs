using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalDesk;
public sealed partial class MainWindow
{
    // Private to the isolated UI fixture. No configuration or command line can
    // attach a scripted model to a user's workspace.
    ScriptedProject? fixtureSession;
    sealed class ScriptedProject(Func<JsonArray,bool,int,BasaltToolTurn> script):IProjectSession{
        public int Calls {get;private set;}
        public Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(script(history,edits,++Calls));
        }
        public void Dispose(){}
    }
    static BasaltToolTurn Call(int id,string tool,object args)=>new("",[new JsonObject{
        ["id"]="call_"+id,["type"]="function",["function"]=new JsonObject{["name"]=tool,["arguments"]=JsonSerializer.Serialize(args)}
    }]);
    async Task CheckRetryUi(Action<string> frame,string original){
        void Assert(bool value,string name){if(!value)throw new IOException(name+" · "+status.Text);}
        var chat=current;var root=current.Project;
        var file=Path.Combine(root,"README.md");
        input.Text="";CaptureDraft();
        chat.LastCopyBuild=null;
        chat.IndependentLocalReview=false;
        chat.TimeLimitMinutes=1;
        var other=Path.Combine(root,"values.rs");
        File.WriteAllText(other,"pub const THEME: &str = \"Indigo\";\r\n");
        File.WriteAllText(Path.Combine(root,"credentials.rs"),"pub const THEME: &str = \"EXCLUDED\";\r\n");
        RunCheckpoint Simulate(){
            var ask=new ChatMessage{Text="Update the heading in README.md to the current theme."};
            var last=new ChatMessage{Role="assistant",Text="Could not finish: No edit was made.",PauseReason="No edit was made.",RunModel=NanoSession.Alias,ProjectUsed=root,
                ExpectedEdits=true,Successful=false,ProjectReadNames=["values.rs"]};
            chat.Messages.Add(ask);chat.Messages.Add(last);
            var saved=new RunCheckpoint{Request=ask.Marker,Reply=last.Marker,Project=root,Steering="Keep the heading level unchanged."};
            RunJournal.Save(store.Root,chat.Id,saved);
            new ProjectEvidence(root,store.Root,[]).SaveBaseline(RunJournal.Baseline(store.Root,chat.Id,last.Marker));
            Save();Show(chat);ShowRecovery();
            return saved;
        }
        var state=Simulate();
        Assert(recoveryPanel.IsVisible&&recoveryButton.IsEnabled&&recoveryButton.Content?.ToString()=="Retry in copy","Missing recovery");
        await Task.Delay(180);frame("recovery");
        string History(JsonArray log)=>string.Join("\n",log.Select(node=>node?["content"]?.ToString()));
        fixtureSession=new((log,edits,n)=>{
            var context=History(log);
            Assert(edits&&context.Contains("heading level unchanged")&&context.Contains("Fresh attempt requested"),"Scope lost");
            if(n==1)return Call(n,"search_files",new {path=".",query="THEME"});
            Assert(context.Contains("values.rs:1")&&context.Contains("Indigo")&&!context.Contains("EXCLUDED"),"Index scope");
            if(n==2)return new("I will update it.",[]);
            if(n==3){
                Assert(context.Contains("LocalDesk saw no file change"),"Lost read context");
                return Call(n,"editor",new{path="README.md",old_text="# Example",new_text="# Indigo"});
            }
            return new("Updated README.md",[]);
        });
        await ResumeSaved();
        Assert(fixtureSession.Calls==4&&chat.Messages[^1].Successful&&chat.Messages[^1].RetryOf==state.Reply&&
            File.ReadAllText(file)=="# Indigo"&&File.ReadAllText(Path.Combine(original,"README.md"))=="# Example"&&
            RunJournal.Load(store.Root,chat.Id)==null,"Legacy retry");
        var prior=Simulate();
        File.AppendAllText(file,"\r\nOutside change");
        int before=chat.Messages.Count;
        await ResumeSaved();
        Assert(chat.Messages.Count==before&&fixtureSession.Calls==4&&RunJournal.Load(store.Root,chat.Id)?.Reply==prior.Reply&&
            status.Text==ProjectRecovery.Changed,"Changed source replayed");
        fixtureSession=new((history,edits,n)=>{
            Assert(!edits,"An unrelated question received edit access");
            return new("Only the heading was changed.",[]);
        });
        input.Text="Which heading is visible?";
        await Send();
        Assert(chat.Messages.Count==before+2&&chat.Messages[^1].Successful&&fixtureSession.Calls==1&&RunJournal.Load(store.Root,chat.Id)==null,
            "New question blocked");
        prior=Simulate();
        fixtureSession=new((log,edits,n)=>new("Should I keep the existing prefix?",[]));
        input.Text="Try again";
        await Send();
        Assert(fixtureSession.Calls==1&&!chat.Messages[^1].Successful&&chat.Messages[^1].Text.Contains("existing prefix")&&
            chat.Messages[^1].RetryOf==prior.Reply&&RunJournal.Load(store.Root,chat.Id)==null&&string.IsNullOrEmpty(input.Text),"Clarification lost");
        await Task.Delay(420);frame("clarification");
        Assert(ProjectRecovery.AnswersQuestion(chat,"Yes, please")&&!ProjectRecovery.AnswersQuestion(chat,"Yes, but do not edit"),"Follow-up scope");
        fixtureSession=new((log,edits,n)=>{
            Assert(edits&&History(log).Contains("existing prefix")&&History(log).Contains("current theme"),"Clarification context lost");
            return new("Which theme applies?",[]);
        });
        input.Text="Yes please";await Send();
        Assert(fixtureSession.Calls==1&&chat.Messages[^1].ProjectBlocker=="Which theme applies?","Clarification was treated as a new task");
        var guard=new WorkingCopy(chat,store.Root);
        var index=new ProjectSearchIndex(root);
        var answer=await BasaltNativeTools.Run(root,"Fix theme",true,16384,(log,t,c)=>{
            int n=log.Count;
            if(n==2)return Task.FromResult(Call(1,"write_to_file",new{path="README.md",content="never"}));
            if(n==4){
                Assert(History(log).Contains("already exists"),"No repair feedback");
                return Task.FromResult(Call(2,"editor",new{path="README.md",old_text="# Indigo\nOutside change",new_text="# Amber\nOutside change"}));
            }
            return Task.FromResult(new BasaltToolTurn("Done",[]));
        },guard.Allow,_=>{},CancellationToken.None,new ProjectRunMonitor(),index,true);
        Assert(answer=="Done"&&guard.EditCount==1&&File.ReadAllText(file)=="# Amber\r\nOutside change","Correction or newline failure");
        var lastSaved=Simulate();
        lastSaved.WriteStarted=true;
        Assert(ProjectRecovery.Block(chat,chat.Messages[^2],chat.Messages[^1],lastSaved)==ProjectRecovery.Changed,"Uncertain write replay");
        lastSaved.WriteStarted=false;lastSaved.HadReferences=true;
        Assert(ProjectRecovery.Block(chat,chat.Messages[^2],chat.Messages[^1],lastSaved)!=null,"Temporary reference lost");
        lastSaved.HadReferences=false;lastSaved.Project=original;
        Assert(!ProjectRecovery.Pending(chat,lastSaved),"Cross-root retry");
        RunJournal.Complete(store.Root,chat.Id,lastSaved);
        int originalTurns=chat.Messages.Count;
        fixtureSession=new((messages,edits,call)=>{
            Assert(edits&&History(messages).Contains("Active stage"),"Lost automatic steps");
            return call switch{
                1=>Call(call,"editor",new{path="README.md",old_text="# Amber",new_text="# Blue"}),
                3=>Call(call,"editor",new{path="values.rs",old_text="Indigo",new_text="Blue"}),
                _=>new("Applied the change.",[])
            };
        });
        input.Text="Update the heading in README.md to Blue and change the theme in values.rs to Blue";
        await Send();
        var run=chat.Messages.Last();
        Assert(fixtureSession.Calls==4&&run.Work is {Completed:2,Restorable:true}&&run.Successful&&run.Work.Changed.Length==2,"Automatic stage count or edit evidence "+run.Text);
        Assert(File.ReadAllText(file).Contains("Blue")&&File.ReadAllText(other).Contains("Blue")&&scopeHint.Text!.Contains("2/2"),"Progress display or staged changes");
        await Task.Delay(320);frame("completed-steps");
        async Task Respond(Task opening,string title,bool result){
            for(int i=0;i<150&&!opening.IsCompleted&&!OwnedWindows.Any(w=>w.Title==title);i++)await Task.Delay(35);
            if(opening.IsCompleted)await opening;
            var popup=OwnedWindows.Single(w=>w.Title==title);
            await Task.Delay(100);
            popup.Close(result);
        }
        var target=Path.Combine(root,"Forecast.csproj");
        if(!File.Exists(target))File.WriteAllText(target,"<Project />");
        var approval=ApproveChecks(chat,new CopyCheckpoint(store.Root,chat,run),CancellationToken.None);
        await Respond(approval,"Check this change",false);
        Assert(await approval==null,"Skipped checks gave approval");
        var restore=WorkDetails();
        await Respond(restore,"Task details",true);
        await Respond(restore,"Restore working copy",true);
        await restore;
        Assert(chat.Messages.Count==originalTurns&&File.ReadAllText(file).Contains("Amber")&&File.ReadAllText(other).Contains("Indigo"),"UI restore");
        fixtureSession=null;
    }
}