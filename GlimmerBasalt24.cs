using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Diagnostics;
namespace LocalDesk;
internal static class ProjectRuntime24
{
    internal static int Context(Conversation c)=>c.GlimmerProject&&!c.NanoProject?65536:QwenProjectSession.Context;
    internal static async Task Wait(bool glimmer,CancellationToken ct,Action<string> progress){
        // Only wait on transient pressure. Other programs and model servers belong to the user.
        var timer=Stopwatch.StartNew();
        for(int i=0;;i++){
            try{await Qwen4Preset.Check(true,ct,true,project:true,glimmer:glimmer);return;}
            catch(IOException e)when(timer.Elapsed.TotalSeconds<65&&(e.Message.StartsWith("GPU video work")||e.Message.Contains("needs ")||e.Message.Contains("Ollama")||e.Message.Contains("llama.cpp")||e.Message.Contains("active basalt"))){
                if(i%4==0)progress($"Waiting for memory · {timer.Elapsed.TotalSeconds:F0}s / 65s. "+e.Message);
                await Task.Delay(3500,ct);
            }
        }
    }
    internal static async Task<bool> Headroom(bool draft,Action<string> progress,CancellationToken ct,bool ora=false){
        long available=0;
        var ram=await Qwen4Preset.Check(true,ct,true,project:true,freeVram:x=>available=x,glimmer:true);
        // The Basalt pack keeps both the STQ weights and its entire drafter on the GPU.
        // Ora can offload layers. The Windows desktop takes a variable slice of VRAM.
        if(!ora&&available<13700)
            throw new IOException($"Glimmer STQ needs 13,700 MiB free VRAM for 64K. Available {available:N0} MiB. Close GPU workloads or select Glimmer Ora.");
        if(draft&&(available<(ora?13600:14900)||ram<9216)){
            progress("DFlash would crowd the GPU. Continuing with the same model without drafting.");return false;
        }
        return draft;
    }
    // A cold Basalt service may advertise its model before its first worker is ready.
    // Retry one rejected inference only. Tool calls run separately, after a valid answer.
    internal static async Task<HttpResponseMessage> Complete(HttpClient client,JsonObject payload,CancellationToken ct){
        if(client.BaseAddress?.IsLoopback!=true||client.DefaultRequestHeaders.Authorization?.Scheme!="Bearer")
            throw new IOException("An authenticated local model is required.");
        for(int attempt=0;;attempt++){
            ct.ThrowIfCancellationRequested();
            using var request=new HttpRequestMessage(HttpMethod.Post,"/v1/chat/completions"){Content=JsonContent.Create(payload)};
            var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(attempt!=0||(int)reply.StatusCode!=503)return reply;
            var seconds=reply.Headers.RetryAfter?.Delta?.TotalSeconds??3;
            if(seconds>12)return reply;
            reply.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(2,seconds)),ct);
        }
    }
    internal static async Task<FileStream> LockFile(string file,long size,string hash,CancellationToken ct){
        if(WorkspaceScope.HasReparsePoint(file))throw new IOException("Linked models cannot be used.");
        var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{
            if(stream.Length!=size||Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))!=hash)
                throw new IOException("Local model verification failed. Check the original file.");
            return stream;
        }catch{stream.Dispose();throw;}
    }
}
internal sealed class GlimmerBasalt24:IProjectSession {
    internal const string Id="localdesk-backend-selector:glimmer-stq",Alias="glimmer-1.5-stq-30";
    internal static readonly string PathName=Path.Combine(LocalAssets.Models,"Glimmer-Basalt","Muse-Glimmer-1.5-30B-STQ-3.00bpw-Attn3.50.basalt");
    internal static bool Available()=>File.Exists(Qwen4BasaltPreset.Exe)&&File.Exists(PathName)&&new FileInfo(PathName).Length==14878690804;
    const string Hash="5331DF43E820378E271B54D5F964C0A4F6859CE45CC21C9A21C9A3FDF40182ED";
    readonly NativeLlama server;
    readonly HttpClient http;
    readonly FileStream lease;
    readonly Timer monitor;
    bool closed;
    volatile bool low;
    static bool Low()=>ResourceReader.Ram() is not {} r||(r.Total-r.Used)/1048576<3072;
    GlimmerBasalt24(NativeLlama worker,FileStream file){
        server=worker;lease=file;
        http=OllamaClient.Connection(server.Origin);
        http.DefaultRequestHeaders.Authorization=new("Bearer",server.SessionKey);
        monitor=new Timer(_=>{if(Low()){low=true;Dispose();}},null,1500,1500);
    }
    internal static async Task<GlimmerBasalt24> Start(CancellationToken ct,Action<string> progress,bool draft){
        if(!Available())throw new IOException("Basalt Glimmer pack is missing.");
        await Qwen4BasaltPreset.VerifyRuntime(ct);
        progress("Verifying Glimmer STQ · Basalt 0.12");
        var file=VerifiedProjectModel.Take(PathName)??await ProjectRuntime24.LockFile(PathName,14878690804,Hash,ct);
        NativeLlama? worker=null;
        try{
            draft=await ProjectRuntime24.Headroom(draft,progress,ct);
            progress("Glimmer STQ · Basalt · 64K"+(draft?" · DFlash 2":""));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            using var guard=new Timer(_=>{try{if(Low())timeout.Cancel();}catch(ObjectDisposedException){}},null,1500,1500);
            worker=await NativeLlama.StartQwen4Basalt(timeout.Token,false,65536,glimmer:true,draft:draft);
            timeout.Token.ThrowIfCancellationRequested();
            return new GlimmerBasalt24(worker,file){DraftEnabled=draft};
        }catch{file.Dispose();worker?.Dispose();throw;}
    }
    public bool DraftEnabled { get; private init; }
    public Action<GenerationSpeed>? Meter {get;set;}
    public async Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
        if(low||!server.IsRunning)throw new IOException(low?"Windows is low on memory. Glimmer stopped.":"Glimmer stopped.");
        var body=QwenProjectSession.ProjectPayload(history,tools,edits);
        body["model"]=Alias;body["temperature"]=1.0;body["top_k"]=64;body["top_p"]=0.95;
        body["reasoning_budget_tokens"]=1536;
        body.Remove("preserve_thinking");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromMinutes(5));
        var clock=Stopwatch.StartNew();
        using var reply=await ProjectRuntime24.Complete(http,body,limit.Token);
        if((int)reply.StatusCode==503)throw new IOException("The local Glimmer engine is unavailable (503). Free GPU memory or turn off DFlash and retry. No tool ran in this step.");
        if(!reply.IsSuccessStatusCode)throw new IOException("Glimmer STQ returned HTTP "+(int)reply.StatusCode+". No tool was dispatched.");
        await reply.Content.LoadIntoBufferAsync(512*1024,limit.Token);
        var obj=JsonNode.Parse(await reply.Content.ReadAsStringAsync(limit.Token));
        if(StreamReading.Speed(obj,clock.Elapsed.TotalSeconds) is {} rate)Meter?.Invoke(rate);
        return BasaltNativeTools.Parse(obj,edits);
    }
    public void Dispose(){
        lock(server){
            if(closed)return;
            closed=true;monitor.Dispose();http.Dispose();server.Dispose();
            VerifiedProjectModel.Keep(lease);
        }
    }
}
