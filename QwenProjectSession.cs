using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace LocalDesk;

// Own the process, HTTP connection and model file lease for a single project request.
internal sealed class QwenProjectSession : IProjectSession
{
    internal const int Context=16384;
    internal const int ProjectOutput=4096;
    internal const string Id="localdesk-backend-selector:qwen4-project";
    readonly NativeLlama server;
    readonly HttpClient http;
    readonly CancellationTokenSource lifetime;
    readonly Task watch;
    string? interruption;
    QwenProjectSession(NativeLlama server,CancellationTokenSource lifetime){
        this.server=server;this.lifetime=lifetime;
        http=OllamaClient.Connection(server.Origin);
        http.DefaultRequestHeaders.Authorization=new("Bearer",server.SessionKey);
        watch=Watch();
    }
    async Task Watch(){
        var token=lifetime.Token;
        try{
            while(true){
                await Task.Delay(3500,token).ConfigureAwait(false);
                await Qwen4Preset.Check(false,token,true,project:true).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception e){interruption=e.Message;lifetime.Cancel();}
    }
    internal static async Task<QwenProjectSession> Start(CancellationToken token,Action<string> status){
        if(!Qwen4BasaltPreset.Available())throw new IOException("The local Qwen4 NVFP4 pack or Basalt runtime is missing.");
        status("Checking Qwen4 memory and GPU availability");
        for(int i=0;;i++){
            try{await Qwen4Preset.Check(true,token,true,project:true);break;}
            catch(IOException e)when(VerifiedProjectModel.Available&&i<14&&
                (e.Message.StartsWith("Stop the active basalt ")||e.Message.StartsWith("Qwen4 needs "))){
                if(i==0)status("Waiting for the previous project session to release memory");
                await Task.Delay(750,token);
            }
        }
        await Qwen4BasaltPreset.VerifyRuntime(token);
        status("Verifying Qwen4 model");
        FileStream? pack=null;NativeLlama? server=null;CancellationTokenSource? active=null;
        try{
            pack=VerifiedProjectModel.Take(Qwen4BasaltPreset.Model);
            if(pack!=null)status("Reusing the verified Qwen4 model file");
            else{
                pack=new FileStream(Qwen4BasaltPreset.Model,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
                // This model is over 40 GiB. Show progress throughout verification, even on a cold disk.
                bool verifying=true;
                IProgress<int> progress=new Progress<int>(pct=>{
                    if(verifying&&!token.IsCancellationRequested)status($"Verifying Qwen4 model · {pct}%");
                });
                string digest;
                try{
                    digest=await Task.Run(async()=>{
                        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buffer=new byte[1024*1024];
                        var size=pack.Length;
                        long total=0;int next=10;
                        while(true){
                            int count=await pack.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
                            if(count==0)break;
                            hash.AppendData(buffer,0,count);
                            total+=count;
                            if(next<100&&total*100>=size*next){progress.Report(next);next+=10;}
                        }
                        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                    },token);
                }finally{verifying=false;}
                if(digest!=Qwen4BasaltPreset.ModelHash)throw new IOException("Qwen4 model verification failed.");
            }
            var available=await Qwen4Preset.Check(true,token,true,project:true);
            int budget=Qwen4BasaltPreset.ProjectCacheGiB(available);
            status($"Starting Qwen4 project tools · {budget} GiB RAM cache · reserving 16K project context");
            using(var load=CancellationTokenSource.CreateLinkedTokenSource(token)){
                using var watcher=CancellationTokenSource.CreateLinkedTokenSource(token);
                string? failure=null;
                async Task MonitorLoad(){
                    try{while(true){await Task.Delay(3000,watcher.Token);await Qwen4Preset.Check(false,watcher.Token,true,project:true);}}
                    catch(OperationCanceledException) when(watcher.IsCancellationRequested){}
                    catch(Exception e){failure=e.Message;load.Cancel();}
                }
                var loading=MonitorLoad();
                try{server=await NativeLlama.StartQwen4Basalt(load.Token,false,Context,budget);}
                catch(OperationCanceledException) when(failure!=null){throw new IOException(failure);}
                finally{watcher.Cancel();await loading;}
                if(failure!=null)throw new IOException(failure);
            }
            token.ThrowIfCancellationRequested();
            if(!server.Origin.IsLoopback||!server.Qwen4Basalt||string.IsNullOrEmpty(server.SessionKey))throw new IOException("Local Basalt session is unavailable.");
            server.Qwen4ModelLease=pack;pack=null;
            active=CancellationTokenSource.CreateLinkedTokenSource(token);
            var session=new QwenProjectSession(server,active);
            server=null;active=null;
            return session;
        }finally{pack?.Dispose();server?.Dispose();active?.Dispose();}
    }
    internal static JsonObject Payload(JsonArray history,JsonArray tools){
        var body=new JsonObject{
            ["model"]=Qwen4BasaltPreset.Alias,["messages"]=history.DeepClone(),["stream"]=false,
            ["max_tokens"]=tools.Count==0?1024:2048,["temperature"]=0.2,["enable_thinking"]=false,["preserve_thinking"]=false
        };
        if(tools.Count>0){
            body["tools"]=tools.DeepClone();body["parallel_tool_calls"]=false;body["tool_choice"]="auto";
        }
        return body;
    }

    // Engine error strings can include input text. Only expose recognized categories.
    internal sealed class CapacityError(int status):IOException($"Qwen4 ran out of conversation memory (HTTP {status}). Try a shorter question or a smaller selection. No action ran for this step.");
    static async Task<IOException> RequestFailure(HttpResponseMessage reply,CancellationToken token){
        int status=(int)reply.StatusCode;
        string reason="";
        try{
            using var stream=await reply.Content.ReadAsStreamAsync(token);
            byte[] data=new byte[8192];
            int n=await stream.ReadAtLeastAsync(data,data.Length,false,token);
            if(n>0&&n<data.Length&&JsonNode.Parse(data.AsSpan(0,n)) is JsonObject body&&body["error"] is JsonObject error&&
                error["message"] is JsonValue v&&v.TryGetValue<string>(out var text))reason=text;
        }catch(Exception e)when(e is System.Text.Json.JsonException or IOException or HttpRequestException or ArgumentException){}
        token.ThrowIfCancellationRequested();
        bool Has(string value)=>reason.Contains(value,StringComparison.OrdinalIgnoreCase);
        if(status==500&&(Has("KV pool has no room")||Has("KV pool had no room"))||
           status==400&&Has("exceeds the context window"))return new CapacityError(status);
        string category=status switch{
            401 or 403=>"The local Qwen4 session could not be authenticated. Start a fresh session.",
            429 or 503=>"The local Qwen4 server is busy. Wait until it is idle.",
            500 when Has("out of memory")||Has("allocation failed")=>"The Qwen4 engine could not allocate memory. Close other GPU workloads before trying again.",
            500 when Has("grammar allowed no token")=>"Qwen4 could not generate a valid tool response.",
            500 when Has("checkpoint")=>"Qwen4 could not restore or save its conversation state.",
            500=>"The local Qwen4 engine failed while processing this step.",
            _=>"The Qwen4 server rejected this step."
        };
        return new IOException($"{category} HTTP {status}. No tool ran for this step.");
    }
    internal static JsonObject ProjectPayload(JsonArray history,JsonArray tools,bool edits){
        var body=Payload(history,tools);
        body.Remove("enable_thinking");
        // Keep the effort stable for prefix caching. A later tool result can
        // require just as much reasoning as the initial plan.
        bool first=history.Count<=2;
        body["reasoning_effort"]="high";
        body["reasoning_budget_tokens"]=edits?(first?1536:960):(first?960:768);
        body["temperature"]=0.4;
        body["top_p"]=0.95;
        body["max_tokens"]=ProjectOutput;
        return body;
    }
    internal static async Task<BasaltToolTurn> Query(HttpClient client,JsonArray history,JsonArray tools,bool edits,CancellationToken token,Action<GenerationSpeed>? meter=null){
        var watch=System.Diagnostics.Stopwatch.StartNew();
        if(client.BaseAddress?.IsLoopback!=true||client.DefaultRequestHeaders.Authorization?.Scheme!="Bearer")
            throw new IOException("Qwen4 project requests require an authenticated local session.");
        using var reply=await ProjectRuntime24.Complete(client,ProjectPayload(history,tools,edits),token);
        if(!reply.IsSuccessStatusCode)throw await RequestFailure(reply,token);
        await reply.Content.LoadIntoBufferAsync(512*1024,token);
        JsonNode? obj;
        try{obj=JsonNode.Parse(await reply.Content.ReadAsStringAsync(token));}
        catch(System.Text.Json.JsonException){throw new BasaltNativeTools.IncompleteTurn("Basalt returned an incomplete JSON response.");}
        token.ThrowIfCancellationRequested();
        if(StreamReading.Speed(obj,watch.Elapsed.TotalSeconds) is {} rate)meter?.Invoke(rate);
        return BasaltNativeTools.Parse(obj,edits);
    }
    public Action<GenerationSpeed>? Meter {get;set;}
    public async Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
        using var request=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        request.CancelAfter(TimeSpan.FromMinutes(3));
        try{
            if(!server.IsRunning)throw new IOException("Qwen4 stopped.");
            return await Query(http,history,tools,edits,request.Token,Meter);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException(interruption??"Qwen4 did not respond within three minutes.");}
    }
    bool disposed;
    public void Dispose(){
        if(disposed)return;
        disposed=true;
        lifetime.Cancel();
        var lease=server.Qwen4ModelLease;server.Qwen4ModelLease=null;
        http.Dispose();server.Dispose();
        VerifiedProjectModel.Keep(lease);
        _=watch.ContinueWith(_=>lifetime.Dispose(),TaskScheduler.Default);
    }
}

public sealed partial class MainWindow
{
    string ProjectModelLabel=>current.QwenProject&&current.NanoProject?"Mistral 5 Nano":current.QwenProject&&current.GlimmerProject?(current.OraProject?"Glimmer Ora":"Glimmer STQ"):"Qwen4 35B";
    void SelectQwenProject(bool glimmer=false,bool nano=false,bool ora=false){
        if(current.Mode!="agent"||nativeServer!=null||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true||(nano?current.FromPhone||!NanoSession.Available():glimmer?current.FromPhone||!(ora?GlimmerSession.Available():GlimmerBasalt24.Available()):!Qwen4BasaltPreset.Available())){
            status.Text="Use Project agent with an installed local project model and no other native server.";
            SyncMainModelPicker();return;
        }
        if(basaltEngine!=null||current.PreferBasalt)StopBasalt();
        agent.Dispose();current.AgentSession=null;
        if(!current.QwenProject||current.NanoProject!=nano||current.GlimmerProject!=glimmer||current.OraProject!=ora)BeginSpeed();
        current.QwenProject=true;current.OraProject=glimmer&&ora;current.GlimmerProject=glimmer&&!nano;current.NanoProject=nano;current.PreferBasalt=false;current.AutoRoute=false;
        SetProjectModelStage(null);
        loadedModel=null;
        Save();SyncMainModelPicker();RefreshPremiumComposer();RefreshInferenceOverview();
        status.Text=nano?"Mistral 5 Nano · 16K · loads on send. Keep the GPU free. The first reply can take several minutes.":glimmer?ProjectModelLabel+" · 64K · loads on send. Project workflow controls Pi, DFlash and review.":"Qwen4 35B · 16K · loads on send. Free the GPU before sending.";
    }
}