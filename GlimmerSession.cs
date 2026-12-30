using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
namespace LocalDesk;

internal interface IProjectSession:IDisposable
{
    bool DraftEnabled => false;
    Action<GenerationSpeed>? Meter {get=>null;set{}}
    Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct);
}
internal static class ProjectEngine
{
    internal static string ModelId(Conversation owner)=>owner.NanoProject?NanoSession.Id:owner.GlimmerProject?(owner.OraProject?GlimmerSession.Id:GlimmerBasalt24.Id):QwenProjectSession.Id;
    internal static string Alias(Conversation owner)=>owner.NanoProject?NanoSession.Alias:owner.GlimmerProject?(owner.OraProject?GlimmerSession.Alias:GlimmerBasalt24.Alias):Qwen4BasaltPreset.Alias;
    internal static async Task<IProjectSession> Start(Conversation owner,CancellationToken ct,Action<string> progress){
        if(owner.FromPhone&&owner.GlimmerProject)throw new IOException("Choose this project model on the desktop.");
        if(!owner.NanoProject){
            if(owner.WaitForGpu24&&!owner.FromPhone)await ProjectRuntime24.Wait(owner.GlimmerProject,ct,progress);
            if(!owner.GlimmerProject)return await QwenProjectSession.Start(ct,progress);
            if(owner.OraProject)return await GlimmerSession.Start(ct,progress,draft:owner.DFlash24);
            return await GlimmerBasalt24.Start(ct,progress,owner.DFlash24);
        }
        if(owner.FromPhone||owner.GlimmerProject)throw new IOException("Select Mistral 5 Nano in a desktop project chat.");
        return await NanoSession.Start(ct,progress);
    }
    public static async Task<IProjectSession> Start(bool glimmer,CancellationToken ct,Action<string> progress)
        =>glimmer?await GlimmerBasalt24.Start(ct,progress,false):await QwenProjectSession.Start(ct,progress);
}

internal sealed class GlimmerSession : IProjectSession
{
    internal const string Id="localdesk-backend-selector:glimmer15-project",Alias="glimmer-1.5-ora-31";
    static readonly string Home = Path.Combine(LocalAssets.Models, "Glimmer-1.5");
    internal static readonly string Weights = Path.Combine(LocalAssets.Models, "Glimmer-Ora", "Muse-Glimmer-1.5-30B-Ora-3.1bpw.gguf");
    internal static readonly string Draft = Path.Combine(LocalAssets.Models, "Glimmer-Ora", "dflash-Muse-Glimmer-1.5-30B-INT4-Q4_K.gguf");
    static readonly string Runner = Path.Combine(Home, "llama-b13368"), Exe = Path.Combine(Runner, "llama-server.exe");
    const string ModelHash="96DAFA5E967489DD0B4FDECD9A1854588F6B667BCC1E86DE1534BD3CA9E63C52";
    const string RuntimeHash="943F8B145EFEE2788BBDB8F59AC71CA0A51F2A654B0ED3E3C87281AEC4F7AFA8";
    readonly Process process;
    readonly BasaltJob job;
    readonly HttpClient client;
    readonly FileStream model;
    readonly List<FileStream> libraries;
    bool closed;
    readonly Timer monitor;
    volatile bool lowMemory;
    static bool LowMemory()=>ResourceReader.Ram() is not {} mem||(mem.Total-mem.Used)/1048576<2304;
    public bool DraftEnabled { get; private init; }
    GlimmerSession(Process p,BasaltJob j,HttpClient h,FileStream file,List<FileStream> dlls){
        process=p;job=j;client=h;model=file;libraries=dlls;
        monitor=new Timer(_=>{
            if(!LowMemory())return;
            lowMemory=true;
            job.Dispose();
        },null,1000,1000);
    }
    internal static bool Available(){
        try{return File.Exists(Exe)&&new FileInfo(Weights) is {Exists:true,Length:10740545472};}catch{return false;}
    }
    static async Task<FileStream> CheckFiles(List<FileStream> files,CancellationToken ct){
        var names=Directory.EnumerateFiles(Runner)
            .Where(s=>s.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||s==Exe).Order(StringComparer.Ordinal).ToArray();
        if(names.Length!=34||WorkspaceScope.HasReparsePoint(Weights))throw new IOException("Glimmer files changed. Check the local installation.");
        var checks=new List<string>();
        foreach(var path in names){
            if(WorkspaceScope.HasReparsePoint(path))throw new IOException("Linked runtime files are unavailable.");
            var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);files.Add(file);
            checks.Add(Path.GetFileName(path)+" "+Convert.ToHexString(await SHA256.HashDataAsync(file,ct)));
        }
        if(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',checks))))!=RuntimeHash)
            throw new IOException("Glimmer runtime verification failed.");
        var cached=VerifiedProjectModel.Take(Weights);
        if(cached!=null)return cached;
        var stream=new FileStream(Weights,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{
            if(Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))!=ModelHash)throw new IOException("Glimmer model verification failed.");
            return stream;
        }catch{stream.Dispose();throw;}
    }
    internal static async Task<GlimmerSession> Start(CancellationToken ct,Action<string> progress,bool cpuOnly=false,bool draft=false){
        if(!Available())throw new IOException("The Glimmer 1.5 GGUF or verified Windows runner is missing.");
        progress("Verifying local Glimmer 1.5 and llama.cpp");
        var dlls=new List<FileStream>();FileStream? file=null;Process? process=null;BasaltJob? job=null;HttpClient? http=null;
        try{
            file=await Task.Run(()=>CheckFiles(dlls,ct),ct);
            if(cpuOnly)throw new IOException("Ora uses the GPU profile.");
            bool gpu=true;
            draft=await ProjectRuntime24.Headroom(draft,progress,ct,ora:true);
            if(draft){
                if(!File.Exists(Draft)){progress("No Ora drafter installed. Using standard generation.");draft=false;}
                else dlls.Add(await ProjectRuntime24.LockFile(Draft,1883980192,"F60AB6DEE1087D830CEA161E8B9AA0190FE4E1DD857A78CAA892AA2664F461D2",ct));
            }
            progress("Ora · llama.cpp · 64K"+(draft?" · DFlash":""));
            var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
            var info=new ProcessStartInfo(Exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Runner,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var k in info.Environment.Keys.Where(k=>k.StartsWith("LLAMA_",StringComparison.OrdinalIgnoreCase)||k.StartsWith("GGML_",StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(k);
            var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            info.Environment["LLAMA_API_KEY"]=key;
            foreach(string a in new[]{"--model",Weights,"--alias",Alias,"--host","127.0.0.1","--port",port.ToString(),
                "--ctx-size","65536","-fa","on","-ctk","q8_0","-ctv","q8_0","--parallel","1","--offline","--no-webui","--no-agent","--jinja","--threads","8",
                "--no-repack","--batch-size","256","--ubatch-size","128","--cache-ram","0","--reasoning-effort","high","--reasoning-budget","1536"})info.ArgumentList.Add(a);
            if(draft)foreach(string a in new[]{"-md",Draft,"--spec-type","draft-dflash","--spec-draft-n-max","4","-ngld","999"})info.ArgumentList.Add(a);
            // Direct reads avoid mapping the full GGUF into the Windows working
            // set while the GPU takes its share of the weights. Keep CPU mode unchanged.
            foreach(string a in gpu?new[]{"--load-mode","none","--fit","on","--fit-target",draft?"640":"1280"}:new[]{"--device","none","--n-gpu-layers","0","--fit","off"})info.ArgumentList.Add(a);
            if(!gpu)info.Environment["CUDA_VISIBLE_DEVICES"]="-1";
            job=new BasaltJob();process=Process.Start(info)??throw new IOException("Cannot start the Glimmer engine.");
            job.Assign(process);
            string? allocation=null;
            process.ErrorDataReceived+=(_,e)=>{
                if(e.Data is {} line&&System.Text.RegularExpressions.Regex.Match(line,@"offloaded \d+/\d+ layers to GPU") is {Success:true} m)
                    allocation=m.Value;
            };
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            http=OllamaClient.Connection(new Uri("http://127.0.0.1:"+port));
            http.DefaultRequestHeaders.Authorization=new("Bearer",key);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(3));
            while(true){
                timeout.Token.ThrowIfCancellationRequested();
                if(LowMemory())throw new IOException("Glimmer stopped to protect available system memory.");
                if(process.HasExited)throw new IOException("Glimmer exited during startup. Check memory and the local runner.");
                try{
                    using var poll=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);poll.CancelAfter(2000);
                    var health=JsonNode.Parse(await http.GetStringAsync("/health",poll.Token));
                    if(health?["status"]?.ToString()=="ok"){
                        var body=JsonNode.Parse(await http.GetStringAsync("/v1/models",poll.Token));
                        if(body?["data"]?.AsArray().Any(n=>n?["id"]?.ToString()==Alias)!=true)throw new IOException("Unexpected model identity.");
                        using var plain=OllamaClient.Connection(http.BaseAddress!);
                        using var rejected=await plain.GetAsync("/v1/models",poll.Token);
                        if(rejected.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))throw new IOException("Glimmer authentication is not enforced.");
                        if(process.HasExited)throw new IOException("Glimmer stopped.");
                        if(allocation!=null)progress("Glimmer · "+allocation);
                        else if(gpu)progress("Glimmer GPU allocation not reported.");
                        return new(process,job,http,file,dlls){DraftEnabled=draft};
                    }
                }catch(Exception e)when(e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException){}
                await Task.Delay(350,timeout.Token);
            }
        }catch{
            job?.Dispose();http?.Dispose();
            if(process!=null){try{if(!process.HasExited)process.Kill(true);}catch{} process.Dispose();}
            file?.Dispose();foreach(var f in dlls)f.Dispose();throw;
        }
    }
    public Action<GenerationSpeed>? Meter {get;set;}
    public async Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
        if(lowMemory)throw new IOException("Glimmer stopped to protect available system memory.");
        if(process.HasExited)throw new IOException("Glimmer stopped.");
        var payload=QwenProjectSession.Payload(history,tools);
        payload["stream"]=true;payload["stream_options"]=new JsonObject{["include_usage"]=true};
        payload["model"]=Alias;payload.Remove("enable_thinking");payload.Remove("preserve_thinking");
        payload["temperature"]=1.0;payload["top_p"]=0.95;payload["top_k"]=64;payload["max_tokens"]=4096;payload["reasoning_effort"]="high";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromMinutes(6));
        using var request=new HttpRequestMessage(HttpMethod.Post,"/v1/chat/completions"){Content=JsonContent.Create(payload)};
        using var reply=await Send();
        async Task<HttpResponseMessage> Send(){
            try{return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);}
            catch(HttpRequestException)when(lowMemory){throw new IOException("Glimmer stopped to protect available system memory.");}
        }
        if(!reply.IsSuccessStatusCode)throw new IOException($"Glimmer returned HTTP {(int)reply.StatusCode}. No tool dispatched this step.");
        await using var body=await reply.Content.ReadAsStreamAsync(limit.Token);
        var obj=await StreamReading.Read(body,Meter,limit.Token);
        return BasaltNativeTools.Parse(obj,edits);
    }
    public void Dispose(){
        if(closed)return;closed=true;monitor.Dispose();client.Dispose();job.Dispose();
        try{process.WaitForExit(2500);}catch(InvalidOperationException){}process.Dispose();
        foreach(var f in libraries)f.Dispose();
        VerifiedProjectModel.Keep(model);
    }
}
