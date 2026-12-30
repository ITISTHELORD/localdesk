using System.Text.Json.Nodes;
namespace LocalDesk;
internal sealed class BasaltStageProvider(string root,string policy,OllamaClient client,BasaltEngine? borrowed=null):IDisposable
{
    readonly bool ownsServer=borrowed==null;
    BasaltEngine? server=borrowed;
    internal double? LoadSeconds=>server?.LoadSeconds;
    internal static LocalModel Model=>new(BasaltEngine.Alias,"Basalt / Inkling 2 Mini","Isolated 16K text specialist; startup estimate and verified model pack required.");
    internal static bool Installed(string root)=>BasaltEngine.RuntimeReady(root)&&BasaltEngine.Downloaded(root)==BasaltEngine.PackBytes;
    internal static FitChoice Candidate()=>new(Model,16384,"Current startup estimate met; actual allocation still required",true,true,false,false,Digest:BasaltEngine.WorkflowDigest);
    internal static bool Eligible(FitChoice candidate,TaskSpecialistReport[] reports,string kind,int context,int output,bool automatic){
        if(context!=16384||output>4096||output<512||candidate.Model.Id!=BasaltEngine.Alias||candidate.Digest!=BasaltEngine.WorkflowDigest)return false;
        return !automatic||TaskSpecialistBenchmark.Score(reports,candidate,kind,context,output)!=null;
    }
    internal async Task<FitChoice?> CheckCandidate(CancellationToken ct){
        if(policy==BasaltPolicy.CpuOffload||server?.ResourceProfile==BasaltPolicy.CpuOffload)return null; if(!Installed(root)||await ResourceReader.Residents(client.Http,ct) is not {Count:0}||System.Diagnostics.Process.GetProcessesByName("basalt").Length!=0)return null;
        var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault();
        if(ram is not {} m||gpu==null)return null;
        long free=(long)((m.Total-m.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
        string profile=BasaltPolicy.StartupProfile(policy,free,vram,16384);
        return BasaltMemoryPolicy.Fits(profile,16384,free,vram)?Candidate():null;
    }
    internal async Task<IntelligenceAnswer> Generate(string digest,int context,int output,string prompt,JsonObject? schema,bool benchmark,Action<string> progress,CancellationToken ct,Action<GenerationSpeed>? speed=null){
        if(policy==BasaltPolicy.CpuOffload||server?.ResourceProfile==BasaltPolicy.CpuOffload)throw new IOException(BasaltPolicy.LongerWorkflow); if(digest!=BasaltEngine.WorkflowDigest||context!=16384||!BasaltWorkflow.Fits(prompt,context,output))throw new IOException("Basalt stage identity, context or input limit mismatch.");
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true||await ResourceReader.Residents(client.Http,ct) is not {Count:0})throw new IOException("Release active Ollama models before a Basalt stage.");
        if(!ownsServer && (server==null||!server.Running||server.Model!=BasaltEngine.Alias||!BasaltWorkflow.Fits(prompt,server.Context,output)||
            !string.Equals(server.ModelRoot,Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The open Basalt session has an incompatible model, folder or context for this document.");
        if(server==null){
            var fit=await CheckCandidate(ct)??throw new IOException("Basalt startup estimate not met, or another engine is active.");
            var ram=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
            var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
            string profile=BasaltPolicy.StartupProfile(policy,(long)((ram.Total-ram.Used)/1048576),gpu.TotalMiB-gpu.UsedMiB,context);
            server=await BasaltEngine.Start(root,context,ct,progress,profile:profile);
        }
        try{return await GenerateOnSession(server,prompt,output,schema,benchmark,ct,speed);}
        catch{Dispose();throw;}
    }
    internal static async Task<IntelligenceAnswer> GenerateOnSession(BasaltEngine server,string prompt,int output,JsonObject? schema,bool benchmark,CancellationToken ct,Action<GenerationSpeed>? speed=null){
            await server.RequireWorkflowIdle(ct);
            if(ResourceReader.Ram() is not {} before||before.Total-before.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Basalt running RAM reserve not met.");
            var r=await server.Chat([("user",prompt)],output,"none",SamplingProfile.Preset(benchmark?"Deterministic":"Precise / coding"),_=>{},ct,schema,speed);
            if(ResourceReader.Ram() is not {} after||after.Total-after.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Basalt running RAM reserve not met after generation.");
            return new(r.Text,r.Finish);
    }
    public void Dispose(){if(ownsServer)server?.Dispose();server=null;}
    internal static void Check(){
        var f=Candidate();
        if(Eligible(f,[],"Reasoning",16384,512,true)||!Eligible(f,[],"Reasoning",16384,512,false)||Eligible(f,[],"Reasoning",8192,512,false))throw new IOException("Basalt specialist eligibility fixture.");
        var r=new TaskSpecialistReport(Guid.NewGuid().ToString("N"),f.Model.Id,f.Digest!,"Reasoning",TaskSpecialistBenchmark.Version,16384,512,DateTime.UtcNow,[true,true,true,true],1);
        if(!Eligible(f,[r],"Reasoning",16384,512,true)||Eligible(f,[r],"Writing",16384,512,true)||Eligible(f,[r with{Digest="changed"}],"Reasoning",16384,512,true))throw new IOException("Basalt automatic ranking evidence fixture.");
    }
}
