namespace LocalDesk;
internal static class GlimmerCheck
{
    internal static async Task Compile(string root){
        Directory.CreateDirectory(root);
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(13));var ct=limit.Token;
        void Log(string text)=>File.AppendAllText(Path.Combine(root,"test.log"),DateTime.Now.ToString("HH:mm:ss")+" "+text+Environment.NewLine);
        try{
            var folder=Directory.CreateDirectory(Path.Combine(root,"demo-"+Guid.NewGuid().ToString("N")[..6])).FullName;
            var original=Path.Combine(folder,"Calculator.cs");string code="public class Calculator { public int Get() => \"42\"; }\n";
            File.WriteAllText(original,code);
            File.WriteAllText(Path.Combine(folder,"Example.csproj"),"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><RestoreSources>$(MSBuildProjectDirectory)</RestoreSources><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");
            var data=Path.Combine(root,"state");
            var work=WorkingCopy.Create(new Conversation{Project=folder,Mode="agent",QwenProject=true,GlimmerProject=true},data,ct);
            var outcome=await CopyRepairs.Run(work,data,Path.Combine(work.Project,"Example.csproj"),true,Log,ct);
            Log(outcome.Note.Summary()+" "+outcome.Reason);
            if(outcome.Note.Builds!=2||outcome.Result.ExitCode!=0||!outcome.Note.Codes.Contains("CS0029")||
                !File.Exists(Path.Combine(work.Project,"bin","Release","net9.0","Example.dll"))||File.ReadAllText(original)!=code||
                !File.ReadAllText(Path.Combine(work.Project,"Calculator.cs")).Contains("42")||BranchApply.Compare(work.Project,BranchApply.ReadOrigin(work.Project),ct).Count!=1)throw new IOException("Unexpected verified build result.");
            Log("PASS real Glimmer compiler repair, single diff, original intact, built Example.dll");
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
    internal static async Task Run(string root){
        Directory.CreateDirectory(root);
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(14));var ct=limit.Token;
        void Log(string text)=>File.AppendAllText(Path.Combine(root,"test.log"),DateTime.Now.ToString("HH:mm:ss")+" "+text+Environment.NewLine);
        try{
            var folder=Directory.CreateDirectory(Path.Combine(root,"demo-"+Guid.NewGuid().ToString("N")[..6])).FullName;
            var original=Path.Combine(folder,"Score.cs");string code="public class Score { public int Get() => 3; }\n";
            File.WriteAllText(original,code);int target=Random.Shared.Next(11,99);
            File.WriteAllText(Path.Combine(folder,"settings.json"),"{\"bonus\":"+target+"}");
            var work=WorkingCopy.Create(new Conversation{Project=folder,Mode="agent",QwenProject=true},Path.Combine(root,"data"),ct);
            var guard=new WorkingCopy(work,Path.Combine(root,"data"));
            using var session=await GlimmerSession.Start(ct,Log,Path.GetFileName(root).StartsWith("cpu"));
            Log("Ready");
            var meter=new ProjectRunMonitor();
            var job="Read settings.json and Score.cs with read_file. Change only the number returned by Get() in Score.cs to the bonus value in settings.json using editor. Keep the existing signature. Then reply briefly.";
            var answer=await BasaltNativeTools.Run(work.Project,job,true,16384,async(m,t,c)=>{
                var turn=await session.Turn(m,t,true,c);Log("Model responded · "+turn.Calls.Length+" tool call(s)");return turn;
            },guard.Allow,Log,ct,meter);
            if(!guard.HasChanges||guard.Inspect(ct).Checked!=1||File.ReadAllText(original)!=code||File.ReadAllText(Path.Combine(work.Project,"Score.cs"))!=code.Replace("=> 3","=> "+target)||BranchApply.Compare(work.Project,BranchApply.ReadOrigin(work.Project),ct).Count!=1)throw new IOException("Unexpected source result.");
            Log("PASS real Glimmer tool edit, value from file, single diff, original intact · "+meter.Label);
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
}