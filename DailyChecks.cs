namespace LocalDesk;
internal static class DailyChecks
{
    internal static async Task Verify(string dir,string seven,string loose,CancellationToken ct,Action<string> log){
        void Require(bool good,string why){if(!good)throw new IOException(why);}
        string area=Directory.CreateDirectory(Path.Combine(dir,"daily")).FullName;
        string zip=ZipChecks.Fixture(area,"DEMO_TEXT");
        var imported=SourceSet.Import([zip,seven,loose],area,ct);
        Require(imported.Count==6&&Directory.GetFiles(imported.Root,"*",SearchOption.AllDirectories).Length==6
            &&File.Exists(Path.Combine(imported.Root,"1-Widget","Widget","src","label.rs"))
            &&File.Exists(loose)&&File.Exists(zip)&&File.Exists(seven),"Source import mismatch: "+imported.Count);
        foreach(var p in new[]{"../bad.cs","a/../bad.cs","NUL.cs","a/b:c","unsafe/.env","a/private.key","C:/bad.cs","b/token.json"})
            Require(!SourceSet.Allowed(p),"Unexpected path "+p);
        Require(SourceSet.Allowed("src/Cargo.lock")&&SourceSet.Allowed("Cart.csproj"),"Missing manifest support");
        log("PASS selected ZIP, 7z and plain file in one import, exclusions and traversal");
        var src=Directory.CreateDirectory(Path.Combine(area,"project")).FullName;
        var data=Directory.CreateDirectory(Path.Combine(area,"private-data")).FullName;
        var score=Path.Combine(src,"Score.cs");string source="public class Score { public int Get() => 3; }";
        File.WriteAllText(score,source);
        File.WriteAllText(Path.Combine(src,".env"),"ignored");
        File.WriteAllText(Path.Combine(src,"private.key"),"ignored");
        File.WriteAllText(Path.Combine(src,"Cart.csproj"),"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><RestoreSources>$(MSBuildProjectDirectory)</RestoreSources><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");
        Require(!DailyProject.WantsCopyEdit("Continue",null)&&!DailyProject.WantsCopyEdit("Please do not edit the file",null)
            &&DailyProject.WantsCopyEdit("Please update Get in Score.cs",null),"Request intent");
        var chat=new Conversation{Project=src,Mode="agent",QwenProject=true};
        var work=WorkingCopy.Create(chat,data,ct);
        var guard=new WorkingCopy(work,data);
        var target=Path.Combine(work.Project,"Score.cs");
        Require(File.Exists(target)&&!File.Exists(Path.Combine(work.Project,".env"))&&!File.Exists(Path.Combine(work.Project,"private.key")),"Copy exclusions");
        var notes=new SavedProject{Folder=src,Instructions="Keep Score stable."};
        notes.PinnedFiles.Add("Score.cs");
        var hints=DailyProject.Guide(work.Project,null,notes,"Score Get",true,ct);
        Require(hints.Contains("Keep Score stable.")&&hints.Contains("Pinned source to consult: Score.cs"),"Project instructions");
        foreach(var path in new[]{"../Score.cs",score,"a/../Score.cs",".env","settings.pfx","bin/Score.cs","passwords.txt"}){
            var arg=System.Text.Json.JsonSerializer.Serialize(new{path,content="x"});
            Require(!await guard.Allow(new("write_to_file",arg),ct),"Unsafe edit allowed");
        }
        Require(!await guard.Allow(new("command","{}"),ct)&&!guard.HasChanges,"Unauthorized tool");
        async Task Edit(string before,string after){
            await BasaltNativeTools.Execute(work.Project,"editor",System.Text.Json.JsonSerializer.Serialize(new{path="Score.cs",old_text=before,new_text=after}),true,guard.Allow,ct);
        }
        await Edit("=> 3;","=> 7");
        Require(guard.HasChanges&&guard.Inspect(ct).Error.Contains("CS1002"),"Missed syntax failure");
        await Edit("=> 7","=> 7;");
        var baseline=BranchApply.ReadOrigin(work.Project);
        Require(guard.Inspect(ct).Checked==1&&File.ReadAllText(score)==source&&BranchApply.Compare(work.Project,baseline,ct).Single().Conflict==null,"Copy isolation");
        var first=BranchApply.Compare(work.Project,baseline,ct).Single();
        var after=BranchApply.Apply(work.Project,baseline,first,Path.Combine(area,"backup"),null);
        baseline=BranchApply.Advance(work.Project,baseline,[new ReviewedEdit(first.Relative,first.Before,after)]);
        Require(BranchApply.Compare(work.Project,BranchApply.ReadOrigin(work.Project),ct).Count==0&&File.ReadAllText(score)==source.Replace("=> 3","=> 7")&&File.ReadAllText(Path.Combine(area,"backup","Score.cs"))==source,"First review and backup");
        await Edit("=> 7;","=> 9;");
        Require(BranchApply.Compare(work.Project,BranchApply.ReadOrigin(work.Project),ct).Single().Conflict==null,"Second edit false conflict");
        var id=Guid.NewGuid().ToString("N");var review=new ReviewedEditRun(id,src,Path.Combine(data,"branch-backups",work.Id,id),DateTimeOffset.UtcNow,[new ReviewedEdit(first.Relative,first.Before,after)]);
        EditPreviewUndo.Record(data,review);
        Require(DailyProject.ReviewedPaths(data,src,src,"Score",ct).Contains("Score.cs")&&
            DailyProject.ReviewedPaths(data,src,work.Project,"Score",ct)==""&&DailyProject.ReviewedPaths(data,work.Project,src,"Score",ct)=="","Review memory stale or cross-project");
        review.Files[0]=review.Files[0] with{Undone=true};EditPreviewUndo.Record(data,review);
        Require(DailyProject.ReviewedPaths(data,src,src,"Score",ct)=="","Undone review reused");
        log("PASS accepted path memory, cross-project isolation, modified and undone exclusions");
        log("PASS selected apply, exact backup, second edit in the same copy");
        File.WriteAllText(score,source+" // independent change");
        Require(BranchApply.Compare(work.Project,baseline,ct).Single().Conflict!=null,"Missed source conflict");
        log("PASS private edits, no command, source separation, syntax failure and repair, notes, pins, stale original conflict");
        var result=await CopyBuild.Run(Path.Combine(work.Project,"Cart.csproj"),work.Project,Path.Combine(area,"build.log"),ct);
        Require(result.ExitCode==0&&File.Exists(Path.Combine(work.Project,"bin","Release","net9.0","Cart.dll"))&&!Directory.Exists(Path.Combine(src,"bin")),"Failed sample .NET build in copy");
        var zero=await CopyTests.Run(Path.Combine(work.Project,"Cart.csproj"),work.Project,area,ct);
        Require(!zero.Verified&&zero.Passed==0&&zero.Exit==0,".NET without tests reported incorrectly");
        log("PASS isolated sample .NET Release build in copy and no-tests warning");
        await InspectionChecks.Run(area,Path.Combine(work.Project,"bin","Release","net9.0","Cart.dll"),log,ct);
        if(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cargo","bin","cargo.exe"))){
            var rust=Directory.CreateDirectory(Path.Combine(area,"rust")).FullName;
            File.WriteAllText(Path.Combine(rust,"Cargo.toml"),"[workspace]\n\n[package]\nname=\"tiny\"\nversion=\"0.1.0\"\nedition=\"2021\"\n[lib]\npath=\"lib.rs\"\n");
            File.WriteAllText(Path.Combine(rust,"Cargo.lock"),"version = 3\n\n[[package]]\nname = \"tiny\"\nversion = \"0.1.0\"\n");
            File.WriteAllText(Path.Combine(rust,"lib.rs"),"pub fn label() -> i32 { 4 }\n#[test] fn check_label(){assert_eq!(label(),4);}\n");
            var branch=WorkingCopy.Create(new Conversation{Project=rust,Mode="agent",QwenProject=true},data,ct);
            var build=await CopyBuild.Run(Path.Combine(branch.Project,"Cargo.toml"),branch.Project,Path.Combine(area,"cargo.log"),ct);
            Require(build.ExitCode==0&&File.Exists(Path.Combine(branch.Project,"target","debug","libtiny.rlib"))&&!Directory.Exists(Path.Combine(rust,"target")),"Failed sample Rust build");
            var tests=await CopyTests.Run(Path.Combine(branch.Project,"Cargo.toml"),branch.Project,area,ct);
            Require(tests.Verified&&tests.Passed==1,"Offline functional test: "+tests.Summary);
            log("PASS isolated sample offline Cargo build and functional test in copy");
        }
    }
}