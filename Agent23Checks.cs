using System.Text.Json;
namespace LocalDesk;
public sealed partial class MainWindow {
    internal static async Task Agent23Checks(string area){
        if(Directory.Exists(area)||!Path.IsPathFullyQualified(area)||WorkspaceScope.HasReparsePoint(area))throw new IOException("Use a fresh test directory.");
        Directory.CreateDirectory(area);
        var log=Path.Combine(area,"agent-result.txt");
        void Check(bool yes,string why){if(!yes)throw new IOException("Failed 2.3 check · "+why);File.AppendAllText(log,"PASS "+why+"\n");}
        using var limit=new CancellationTokenSource(135000);
        var ct=limit.Token;
        var root=Directory.CreateDirectory(Path.Combine(area,"baseline")).FullName;
        var data=Directory.CreateDirectory(Path.Combine(area,"data")).FullName;
        void Write(string file,string text){var p=Path.Combine(root,file);Directory.CreateDirectory(Path.GetDirectoryName(p)!);File.WriteAllText(p,text);}
        Write("Cargo.toml","[workspace]\n\n[package]\nname=\"store\"\nversion=\"0.1.0\"\nedition=\"2021\"\n");
        Write("Cargo.lock","version = 3\n\n[[package]]\nname = \"store\"\nversion = \"0.1.0\"\n");
        Write("src/lib.rs","pub mod rules;\npub mod display;\n");
        Write("src/display.rs","use crate::rules::resolve_tier;\npub fn show(v: u32) -> u32 { resolve_tier(v) }\n");
        Write("src/rules.rs","pub fn resolve_tier(v: u32) -> u32 {\r\n    if v >= 98 { 1 } else { 0 }\r\n}\r\n");
        Write("original/Rules.cs","public class Rules {\n    public int ResolveTier(int v) { return v >= 13 ? 1 : 0; }\n}");
        Write("original/Presenter.cs","class Presenter {\n    int Show(int n) { return new Rules().ResolveTier(n); }\n}");
        Write("ui/view.slint","export component Card inherits Rectangle {\n    callback resolve-tier(int) -> int;\n}");
        Write("tests/boundary.rs","use store::rules::resolve_tier;\n#[test]\nfn boundary(){\n assert_eq!(resolve_tier(12),0);\n assert_eq!(resolve_tier(13),1);\n}\n");
        for(int i=0;i<30;i++)Write("pages/Demo"+i+".cs","public class Demo"+i+" {}");
        var c=WorkingCopy.Create(new Conversation{Project=root,Mode="agent",QwenProject=true},data,ct);
        string file=Path.Combine(c.Project,"src","rules.rs");
        File.WriteAllText(Path.Combine(c.Project,"secret.cs"),"public class ResolveTier { public string Name = \"DO_NOT_INCLUDE\"; }");
        var idx=new ProjectSearchIndex(c.Project,data);
        ProjectMemory24Check(root,data,c,Check,ct);
        var user=new ChatMessage{Text="Port ResolveTier to Rust and Slint and run the tests."};
        var r=new ChatMessage{Role="assistant",ProjectUsed=c.Project,Work=new(){Chat=c.Id,Goal=user.Text}};
        c.Messages.Add(user);c.Messages.Add(r);
        var brief=idx.Navigate(user.Text,ct);
        File.AppendAllText(log,brief.Text+"\n");
        Check(brief.Port&&brief.Tests>0&&brief.Text.Contains("v >= 13")&&brief.Text.Contains("v >= 98")&&brief.Text.Contains("resolve-tier")&&
            brief.Text.Contains("Presenter.cs")&&brief.Text.Contains("display.rs")&&!brief.Text.Contains("DO_NOT_INCLUDE")&&brief.Text.Length<=2400,"C#, Rust and Slint · both callers, conditions, tests and exclusions");
        Check(AgentSteps.Parse("Add a label to Cart.cs and update its caller in View.cs").Length==2&&AgentSteps.Parse("Fix it without changing behavior and add a file").Length==0&&
            !AgentSteps.CheckRequested("Do not build and test")&&AgentSteps.CheckRequested(user.Text),"automatic stages, protected constraints and explicit tests");
        async Task<string> Lookup(string path,string query)=>await BasaltNativeTools.Execute(c.Project,"inspect_implementation",JsonSerializer.Serialize(new{path,query}),false,(_,_)=>Task.FromResult(false),ct,idx);
        var evidence=await Lookup(".","ResolveTier");
        Check(evidence.Contains("v >= 13")&&evidence.Contains("v >= 98")&&evidence.Contains("resolve-tier")&&evidence.Contains("boundary.rs")&&!evidence.Contains("DO_NOT_INCLUDE"),"inspect implementation traces names across languages");
        var rust=await Lookup("src/rules.rs","ResolveTier");
        var slint=await Lookup("ui/view.slint","resolve_tier");
        Check(rust.Contains("v >= 98")&&!rust.Contains("Rules.cs")&&!rust.Contains("view.slint")&&slint.Contains("callback resolve-tier")&&!slint.Contains("rules.rs"),"single-file inspection stays scoped");
        var guard=new WorkingCopy(c,data);
        var point=new CopyCheckpoint(data,c,r);
        async Task Edit(string name,object args)=>_ = await BasaltNativeTools.Execute(c.Project,name,JsonSerializer.Serialize(args),true,guard.Allow,ct,idx,point:point);
        await Edit("editor",new{path="src/rules.rs",old_text=">= 98",new_text=">= 17"});
        await Edit("write_to_file",new{path="summary.md",content="A new file"});
        var next=idx.Navigate("Find resolve_tier",ct);
        Check(next.Text.Contains("v >= 17")&&!next.Text.Contains("v >= 98"),"refresh after editing");
        var target=Path.Combine(c.Project,"Cargo.toml");
        var approval=new CheckChoice(target,CopyRepairs.Recipes(c.Project,ct),true);
        var model=new ScriptedProject((history,edits,n)=>{
            if(n==1){
                Check(history.ToJsonString().Contains("src")&&history.ToJsonString().Contains("rules.rs"),"repair tied to the changed source");
                return Call(n,"read_file",new{path="src/rules.rs"});
            }
            if(n==2)return Call(n,"editor",new{path="src/rules.rs",old_text=">= 17",new_text=">= 13"});
            return new("Updated the threshold.",[]);
        });
        var result=await CopyCheckLoop.Run(c,data,approval,guard,point,model,user.Text,s=>File.AppendAllText(log,s+"\n"),ct,idx);
        Check(result.Passed&&result.Note.Builds==2&&result.Tests?.Passed==1&&model.Calls==3&&File.ReadAllText(file).Contains(">= 13"),"real offline Cargo failure, one scripted repair and passing rerun");
        Check(!CopyCheckLoop.Implementation("tests/boundary.rs")&&!CopyCheckLoop.Implementation("src/build.rs")&&!CopyCheckLoop.Implementation("Thing.Tests.cs"),"repair excludes test and build files");
        File.AppendAllText(target,"\n# changed\n");
        bool blocked=false;
        try{await CopyCheckLoop.Run(c,data,approval,guard,point,model,user.Text,_=>{},ct,idx);}catch(IOException){blocked=true;}
        Check(blocked&&model.Calls==3,"changed build configuration invalidates approval");
        r.Work.Symbols=brief.Symbols;r.Work.Check=result.Status;r.Work.Sources=brief.Paths;r.Work.Changed=["src/rules.rs"];
        var restored=JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(c))!;
        var follow=new ChatMessage{Text="What about that?"};restored.Messages.Add(follow);
        string q=follow.Text;
        var memo=AgentSteps.Recall(restored,follow,new WorkRecord(),ref q);
        Check(memo.Contains("ResolveTier")&&memo.Contains("rules.rs")&&q.Contains("ResolveTier")&&!memo.Contains("--offline")&&!memo.Contains("Recipes")&&!memo.Contains("approved:true"),"persistent follow-up and verified paths");
        restored.Project=root;
        Check(AgentSteps.Recall(restored,follow,new WorkRecord(),ref q)=="","no cross-project memory");
        point=new CopyCheckpoint(data,c,r);
        var final=File.ReadAllBytes(file);
        File.AppendAllText(file,"// outside");
        blocked=false;
        try{point.Undo(()=>{});}catch(IOException){blocked=true;}
        Check(blocked&&c.Messages.Count==2&&File.Exists(Path.Combine(c.Project,"summary.md")),"changed file stops rollback before any mutation");
        File.WriteAllBytes(file,final);
        try{point.Undo(()=>throw new IOException("simulated storage error"));}catch(IOException){}
        Check(File.ReadAllBytes(file).SequenceEqual(final)&&c.Messages.Count==2&&File.Exists(Path.Combine(c.Project,"summary.md")),"restore compensation on save failure");
        point.Undo(()=>{});
        Check(c.Messages.Count==0&&!File.Exists(Path.Combine(c.Project,"summary.md"))&&File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"src","rules.rs")))&&
            File.ReadAllText(file).Contains(">= 98")&&!Directory.Exists(Path.Combine(root,"target")),"restore conversation, exact CRLF bytes and new file, original untouched");
    }
    static void ProjectMemory24Check(string root,string data,Conversation target,Action<bool,string> check,CancellationToken ct){
        var old=new Conversation{Project=root,Mode="agent",QwenProject=true,UseRepositoryContext=true};
        const string rel="src/rules.rs";
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root,rel))));
        old.Messages.Add(new ChatMessage{Text="PRIVATE_OLD_PROMPT"});
        var reply=new ChatMessage{Role="assistant",Text="PRIVATE_OLD_REPLY",Successful=true,ProjectUsed=root,
            Work=new WorkRecord{Chat=old.Id,Goal="PRIVATE_GOAL",Check="--approved-command"},
            VerifiedFiles=[new(rel,"Modified","PRIVATE_DIFF"){AfterHash=hash},new("secret.cs","Added",null){AfterHash=hash}]};
        old.Messages.Add(reply);
        var saved=JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(old))!;
        string Recall(string query="Port ResolveTier")=>ProjectMemory24.Render(
            ProjectMemory24.Snapshot([saved],target,target.Project,root),target.Project,root,data,query,ct);
        var hints=Recall();
        check(hints.Contains("resolve_tier")&&hints.Contains("rules.rs")&&!hints.Contains("PRIVATE_")&&!hints.Contains("approved-command")&&
            !hints.Contains("secret.cs")&&!hints.Contains(">= 98")&&Recall("change unrelated buttons")=="",
            "cross-chat memory limited to related live paths and definitions");
        saved.Messages[1].VerifiedFiles[0]=new(rel,"Modified",null){AfterHash=new string('A',64)};
        check(Recall()=="","stale change rejected from memory");
        saved.Messages[1].VerifiedFiles[0]=reply.VerifiedFiles[0];
        saved.Messages[1].Successful=false;
        check(Recall()=="","failed session ignored");
        saved.Messages[1].Successful=true;
        saved.FromPhone=true;
        check(Recall()=="","phone history excluded");
        saved.FromPhone=false;
        saved.Project=data;
        check(Recall()=="","different project ignored");
        saved.Project=root;
        saved.UseRepositoryContext=false;
        check(Recall()=="","disabled indexing excludes shared context");
    }
}
