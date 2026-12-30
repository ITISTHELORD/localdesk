using System.Text.Json;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class CopyRepairChecks
{
    internal sealed class Fake(string file,string oldText,string next,Action? effect=null):IProjectSession
    {
        internal int Calls;
        public Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            ++Calls;
            if(Calls==1){
                effect?.Invoke();
                var call=new JsonObject{["id"]="edit-one",["type"]="function",["function"]=new JsonObject{
                    ["name"]="editor",["arguments"]=JsonSerializer.Serialize(new{path=file,old_text=oldText,new_text=next})}};
                return Task.FromResult(new BasaltToolTurn("",[call]));
            }
            return Task.FromResult(new BasaltToolTurn("Ready to verify.",[]));
        }
        public void Dispose(){}
    }
    internal static async Task Run(string root,Action<string> log,CancellationToken ct){
        void Require(bool good,string why){if(!good)throw new IOException(why);}
        string data=Directory.CreateDirectory(Path.Combine(root,"state")).FullName;
        string folder=Directory.CreateDirectory(Path.Combine(root,"example app")).FullName;
        var source=Path.Combine(folder,"Calculator.cs");
        File.WriteAllText(source,"public static class Calculator { public static int Get() => \"42\"; }");
        File.WriteAllText(Path.Combine(folder,"Other.cs"),"class Other {}");
        File.WriteAllText(Path.Combine(folder,"Cart.csproj"),"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><RestoreSources>$(MSBuildProjectDirectory)</RestoreSources><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");
        Conversation Clone()=>WorkingCopy.Create(new Conversation{Project=folder,Mode="agent",QwenProject=true,GlimmerProject=true},data,ct);
        Task<CopyResult> Check(Conversation branch,Fake model,bool allow=true)=>CopyRepairs.Run(branch,data,
            Path.Combine(branch.Project,"Cart.csproj"),allow,_=>{},ct,_=>Task.FromResult<IProjectSession>(model));
        var work=Clone();
        var fix=new Fake("Calculator.cs","\"42\"","42");
        var passed=await Check(work,fix);
        Require(passed.Result.ExitCode==0&&passed.Note.Builds==2&&passed.Note.Edited.SequenceEqual(["Calculator.cs"])&&
            passed.Note.Codes.Contains("CS0029")&&File.ReadAllText(source).Contains("\"42\"")&&
            File.Exists(Path.Combine(work.Project,"bin","Release","net9.0","Cart.dll")),"Automatic .NET repair failed: "+passed.Reason+" "+passed.Errors);
        work.LastCopyBuild=passed.Note;
        var restored=JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(work))!;
        Require(restored.GlimmerProject&&restored.LastCopyBuild?.ExitCode==0,"Build context lost");
        log("PASS .NET CS0029, scripted targeted editor, real rebuild, original intact, retained build context");
        var forbidden=Clone();var other=new Fake("Other.cs","Other","Rejected");
        var denied=await Check(forbidden,other);
        Require(denied.Note.Builds==1&&denied.Result.ExitCode!=0&&File.ReadAllText(Path.Combine(forbidden.Project,"Other.cs"))=="class Other {}","Unrelated file changed");
        var repeated=await Check(Clone(),new("Calculator.cs","\"42\"","\"41\""));
        Require(repeated.Note.Builds==2&&repeated.Result.ExitCode!=0&&repeated.Reason.Contains("same compiler"),"Repeated compiler error");
        var modified=Clone();
        var changed=await Check(modified,new("Calculator.cs","\"42\"","42",()=>File.AppendAllText(Path.Combine(modified.Project,"Cart.csproj"),"\n")));
        Require(changed.Note.Builds==1&&changed.Reason.Contains("configuration changed"),"Changed manifest was rebuilt");
        var never=new Fake("Calculator.cs","\"42\"","42");
        var single=await Check(Clone(),never,false);
        Require(single.Note.Builds==1&&never.Calls==0,"Build once ran the model");
        Require(CopyRepairs.Locations(folder,Path.Combine(folder,"Cart.csproj"),@"..\Other.cs(1,1): error CS0103: not here").Length==0,"Outside location");
        log("PASS blocked unrelated file, repeated diagnostic, recipe change, traversal and unapproved auto repair");
        if(!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cargo","bin","cargo.exe")))return;
        var rust=Directory.CreateDirectory(Path.Combine(root,"rust")).FullName;
        File.WriteAllText(Path.Combine(rust,"Cargo.toml"),"[workspace]\n\n[package]\nname=\"tiny\"\nversion=\"0.1.0\"\nedition=\"2021\"\n[lib]\npath=\"lib.rs\"\n");
        File.WriteAllText(Path.Combine(rust,"Cargo.lock"),"version = 3\n\n[[package]]\nname = \"tiny\"\nversion = \"0.1.0\"\n");
        File.WriteAllText(Path.Combine(rust,"lib.rs"),"pub fn label() -> i32 { \"42\" }\n");
        var rustWork=WorkingCopy.Create(new Conversation{Project=rust,Mode="agent",QwenProject=true},data,ct);
        var outcome=await CopyRepairs.Run(rustWork,data,Path.Combine(rustWork.Project,"Cargo.toml"),true,_=>{},ct,
            _=>Task.FromResult<IProjectSession>(new Fake("lib.rs","\"42\"","42")));
        Require(outcome.Result.ExitCode==0&&outcome.Note.Builds==2&&outcome.Note.Codes.Contains("E0308")&&File.ReadAllText(Path.Combine(rust,"lib.rs")).Contains("\"42\""),"Rust repair failed: "+outcome.Reason+" "+outcome.Errors);
        log("PASS Rust E0308, scripted targeted edit, actual locked offline rebuild, original intact");
    }
}