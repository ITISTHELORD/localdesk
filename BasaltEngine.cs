using Avalonia.Input.Platform;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record BasaltResult(string Text,string Finish,int Tokens,double First,double Wall,double? Prompt,double? Decode)
{
    internal string Summary=>$"{Tokens} reported completion tokens; first text {First:F2}s; wall {Wall:F2}s; "+(Decode is >0?$"decode {Tokens/Decode.Value:F1} tok/s; ":"")+$"finish {Finish}.";
}
internal sealed class BasaltEngine:IDisposable
{
    internal const string Alias="inkling-2-mini-basalt";
    internal const string Pack="Inkling-2-Mini-NVFP4-MX8.basalt";
    internal const long PackBytes=19606374189;
    const string PackHash="28ec70723feaa037942a02f55b9d5e898276f3e62a3b1fa083745f932a041b99";
    internal static string WorkflowDigest=>"basalt-0.6.0:"+PackHash;
    internal static Task VerifyWorkflowIdentity(string root,CancellationToken ct)=>VerifiedModelLease.Verify(ModelPath(root),PackHash,ct);
    const string ExeHash="c105598e7fe867ae81263cea51a899578aeb9f60e8f8f3ce542b531dc3942e5e";
    internal static string DefaultRoot=>PreviewAssets.Basalt;
    internal static string Release(string root)=>Path.Combine(root,"release","basalt-v0.6.0-windows-x64");
    internal static string ModelPath(string root)=>Path.Combine(root,"models",Pack);
    internal static string Python(string root)=>Path.Combine(Release(root),".venv","Scripts","python.exe");
    internal static string DllFolder(string root)=>Path.Combine(Release(root),".venv","Lib","site-packages","nvidia","cu13","bin","x86_64");
    internal static long Downloaded(string root)=>File.Exists(ModelPath(root))?new FileInfo(ModelPath(root)).Length:0;
    internal static bool RuntimeReady(string root)=>File.Exists(Path.Combine(Release(root),"bin","basalt.exe"))&&File.Exists(Python(root))&&new[]{"cudart64_13.dll","cublas64_13.dll","cublasLt64_13.dll"}.All(x=>File.Exists(Path.Combine(DllFolder(root),x)));
    readonly Process process;readonly HttpClient http;readonly string sessionDir;
    BasaltJob? job;
    readonly Queue<string> log=new();bool disposed;
    internal string? ModelRoot {get;private set;}
    internal string Model {get;}
    internal int Context {get;}
    internal string ResourceProfile {get;private set;}="Balanced";
    internal double LoadSeconds {get;private set;}
    internal DateTime LastUsed {get;private set;}=DateTime.UtcNow;
    internal Task StopForUnload(CancellationToken ct) => ModelUnload.StopOwned(process,ct);
    internal string ProcessMemoryLabel {get{process.Refresh();return $"Runner RAM {process.WorkingSet64/1073741824d:F2} GiB · model VRAM unreported";}}
    internal bool Running=>!disposed&&!process.HasExited;
    internal bool Ready {get;private set;}
    internal bool Loading {get;private set;}
    internal bool Reconnected {get;private set;}
    internal string HealthStatus {get;private set;}="Starting";
    sealed record SessionRecord(int Pid,long StartedUtcTicks,int OwnerPid,long OwnerStartedUtcTicks,int Port,string Root,int Context,bool CpuOffload=false);
    static string SessionFile(string directory)=>Path.Combine(directory,"session.json");
    static bool IsSessionDirectory(string path)=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),@"^LocalDesk-Basalt-[0-9a-f]{32}$");
    static Process? MatchingProcess(int pid,long ticks,string? executable=null)
    {
        try{
            var p=Process.GetProcessById(pid);
            if(p.HasExited||p.StartTime.ToUniversalTime().Ticks!=ticks||(executable!=null&&!string.Equals(p.MainModule?.FileName,executable,StringComparison.OrdinalIgnoreCase))){p.Dispose();return null;}
            return p;
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
    void RecordSession(string root,int port)
    {
        using var owner=Process.GetCurrentProcess();
        var record=new SessionRecord(process.Id,process.StartTime.ToUniversalTime().Ticks,owner.Id,owner.StartTime.ToUniversalTime().Ticks,port,Path.GetFullPath(root),Context,ResourceProfile==BasaltPolicy.CpuOffload);
        var path=SessionFile(sessionDir);var temp=path+".tmp";
        File.WriteAllText(temp,System.Text.Json.JsonSerializer.Serialize(record),new UTF8Encoding(false));File.Move(temp,path,true);
    }
    internal async Task<bool> RefreshHealth(CancellationToken ct)
    {
        Ready=Loading=false;
        if(!Running){HealthStatus="Server stopped";return false;}
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var h=JsonNode.Parse(await http.GetStringAsync("/health",timeout.Token));
            if(h?["service"]?.ToString()!="basalt"||h["api_key"]?.GetValue<bool>()!=true||h["model"]?.ToString()!=ActualModel)throw new IOException("Unexpected Basalt server identity.");
            Ready=h["loaded"]?.GetValue<bool>()==true;
            Loading=h["loading"]?.GetValue<bool>()==true;
            HealthStatus=Ready?"Model loaded":Loading?"Loading model":"Server running, model not loaded";
            return Ready;
        }catch(Exception e) when(!ct.IsCancellationRequested){HealthStatus="Health check unavailable: "+AdaptiveIntelligence.ClipReason(e.Message);return false;}
    }
    internal static async Task<BasaltEngine?> Reconnect(string root,CancellationToken ct,bool cpuOffload=false)
    {
        root=Path.GetFullPath(root);
        string executable=Path.Combine(Release(root),"bin","basalt.exe");
        foreach(var directory in Directory.EnumerateDirectories(Path.GetTempPath(),"LocalDesk-Basalt-*").Where(IsSessionDirectory).Take(100)){
            ct.ThrowIfCancellationRequested();
            SessionRecord? record;
            try{
                var file=SessionFile(directory);
                if(!File.Exists(file)||new FileInfo(file).Length>8192)continue;
                record=System.Text.Json.JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(file));
                if(record==null||!Path.GetFullPath(record.Root).Equals(root,StringComparison.OrdinalIgnoreCase)||record.Port is <1024 or >65535||record.Context is <4096 or >65536)continue;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException){continue;}
            var proc=MatchingProcess(record.Pid,record.StartedUtcTicks,executable)
                ??MatchingProcess(record.Pid,record.StartedUtcTicks,Environment.ProcessPath);
            if(proc==null)continue;
            using var owner=MatchingProcess(record.OwnerPid,record.OwnerStartedUtcTicks);
            if(owner!=null&&owner.Id!=Environment.ProcessId){proc.Dispose();throw new IOException("Basalt is owned by another running LocalDesk instance. Close that instance first.");}
            HttpClient? client=null;
            try{
                var cfg=JsonNode.Parse(File.ReadAllText(Path.Combine(directory,"config.json")));
                if(cfg?["server"]?["host"]?.ToString()!="127.0.0.1"||cfg["server"]?["port"]?.GetValue<int>()!=record.Port||cfg["models"]?[0]?["alias"]?.ToString()!=Alias||cfg["models"]?[0]?["model"]?.ToString()!=ModelPath(root))throw new IOException("Saved Basalt configuration does not match the running model.");
                if(!RecoveryMatches(cfg,record.CpuOffload,cpuOffload,record.Context))
                    throw new IOException("Running Basalt preset differs from this request. Release the existing server before switching profiles.");
                string key=File.ReadAllText(Path.Combine(directory,"api-key.txt")).Trim();
                if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"^[0-9A-Fa-f]{64}$"))throw new IOException("Invalid saved Basalt authentication.");
                var origin=new Uri("http://127.0.0.1:"+record.Port);
                client=OllamaClient.Connection(origin);client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var health=JsonNode.Parse(await client.GetStringAsync("/health",timeout.Token));
                if(health?["service"]?.ToString()!="basalt"||health["model"]?.ToString()!=Alias||health["api_key"]?.GetValue<bool>()!=true||health["max_context"]?.GetValue<int>()!=record.Context)throw new IOException("Existing server identity could not be verified.");
                using var authenticated=await client.GetAsync("/v1/models",timeout.Token);authenticated.EnsureSuccessStatusCode();
                using var unauth=OllamaClient.Connection(origin);using var denied=await unauth.GetAsync("/v1/models",timeout.Token);
                if(denied.IsSuccessStatusCode)throw new IOException("Existing server does not enforce authentication.");
                var state=JsonNode.Parse(await client.GetStringAsync("/status",timeout.Token));
                if(state?["busy"]?.GetValue<bool>()==true)throw new IOException("Existing Basalt server is currently generating. Reconnect after it finishes.");
                var server=new BasaltEngine(proc,client,directory,Alias,record.Context){Reconnected=true,ModelRoot=root,ResourceProfile=record.CpuOffload?BasaltPolicy.CpuOffload:cfg["models"]?[0]?["kv-pool"]?.GetValue<bool>()==false?"Fixed KV (experimental)":cfg["engine"]?["spec"]?.GetValue<int>()==0?"Low memory":cfg["engine"]?["prompt-cache"]?.GetValue<int>() switch{2=>"Multitasking",6=>"Maximum performance",_=>"Balanced"}};
                await server.RefreshHealth(timeout.Token);server.RecordSession(root,record.Port);
                return server;
            }catch(Exception e){client?.Dispose();proc.Dispose();throw new IOException("A previous LocalDesk Basalt process is still running; refusing to launch a duplicate. "+AdaptiveIntelligence.ClipReason(e.Message),e);}
        }
        return null;
    }
    BasaltEngine(Process p,HttpClient h,string directory,string model,int context){process=p;http=h;sessionDir=directory;Model=model;Context=context;}
    internal static JsonObject Config(string root,int context,int port,string profile="Balanced",bool vision=false,int? comparisonDrafts=null)
    {
        if(context is <4096 or >65536||port is <1024 or >65535)throw new ArgumentException("Invalid Basalt profile.");
        if(profile is not("Balanced" or "Maximum performance" or "Multitasking" or "Low memory" or "Fixed KV (experimental)" or BasaltPolicy.CpuOffload))throw new ArgumentException("Unknown resource profile.");
        CheckOffloadRequest(profile,context,vision); CheckComparisonRequest(profile,context,vision,false,comparisonDrafts); bool offload=profile==BasaltPolicy.CpuOffload; int cache=profile is "Multitasking" or "Low memory" or "Fixed KV (experimental)" or BasaltPolicy.CpuOffload?2:profile=="Balanced"?4:6;
        var config=new JsonObject{
            ["version"]=2,
            ["models"]=new JsonArray(new JsonObject{["model"]=ModelPath(root),["alias"]=Alias,["gpu"]="0",["max-context"]=context,["kv"]="fp8",["parallel"]=1,["kv-pool"]=!offload&&profile!="Fixed KV (experimental)"}),
            ["engine"]=new JsonObject{["vram-reserve-mib"]=profile=="Maximum performance"?1024:1536,["ram-reserve-mib"]=offload?Math.Max(4096,BasaltMemoryPolicy.ReserveMiB):BasaltMemoryPolicy.ReserveMiB,["prompt-cache"]=cache,["spec"]=profile is "Low memory" or "Fixed KV (experimental)" or BasaltPolicy.CpuOffload?0:8,["conversation-cache-disk-mib"]=0},
            ["server"]=new JsonObject{["host"]="127.0.0.1",["port"]=port}
        };
        if(comparisonDrafts is int drafts)config["engine"]!["spec"]=drafts; if(offload)config["engine"]!["expert-cache"]=BasaltPolicy.OffloadGpuExperts; if(vision){config["models"]![0]!["vision"]="dynamic";config["server"]!["image-remote-only"]=true;}
        return config;
    }
    internal static bool RecoveryMatches(JsonNode? cfg,bool recordedOffload,bool requestedOffload,int context){
        var m=cfg?["models"]?[0];var e=cfg?["engine"];
        if(recordedOffload!=requestedOffload)return false;
        if(!requestedOffload)return e?["expert-cache"] is null;
        return m?["max-context"]?.GetValue<int>()==BasaltPolicy.OffloadContext&&context==BasaltPolicy.OffloadContext&&
            m["vision"] is null&&m["parallel"]?.GetValue<int>()==1&&m["kv"]?.GetValue<string>()=="fp8"&&
            m["kv-pool"]?.GetValue<bool>()==false&&e?["expert-cache"]?.GetValue<int>()==BasaltPolicy.OffloadGpuExperts&&
            e["spec"]?.GetValue<int>()==0&&e["vram-reserve-mib"]?.GetValue<int>()==1536&&
            e["ram-reserve-mib"]?.GetValue<int>()>=Math.Max(4096,BasaltMemoryPolicy.ReserveMiB);
    }
    static void CheckOffloadRequest(string profile,int context,bool vision,bool mock=false){
        if(profile==BasaltPolicy.CpuOffload&&(context!=BasaltPolicy.OffloadContext||vision||mock))
            throw new IOException(BasaltPolicy.LongerWorkflow);
    }
    internal const int ComparisonRamMiB=18432;
    static void CheckComparisonRequest(string profile,int context,bool vision,bool mock,int? drafts){
        if(drafts is not null&&(profile!=BasaltPolicy.CpuOffload||context!=8192||vision||mock||drafts is not (0 or 6)))
            throw new IOException("Matched decoding comparison requires the isolated 8K CPU offload profile and drafting 0 or 6.");
    }
    static async Task Verify(string path,string expected,CancellationToken ct)
    {
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        string actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).ToLowerInvariant();
        if(actual!=expected)throw new IOException("Checksum mismatch: "+Path.GetFileName(path)+". Do not launch an unverified runtime or model.");
    }
    internal static async Task<BasaltEngine> Start(string root,int context,CancellationToken ct,Action<string>? progress=null,bool mock=false,string profile="Balanced",bool vision=false,int? comparisonDrafts=null)
    {
        root=Path.GetFullPath(root);
        CheckOffloadRequest(profile,context,vision,mock); CheckComparisonRequest(profile,context,vision,mock,comparisonDrafts); if((vision||comparisonDrafts is not null)&&System.Diagnostics.Process.GetProcessesByName("basalt").Length!=0)throw new IOException("Release existing Basalt before an isolated vision session.");
        if(!mock&&!vision&&comparisonDrafts is null&&await Reconnect(root,ct,profile==BasaltPolicy.CpuOffload) is {} prior)return prior;
        if(!RuntimeReady(root))throw new IOException("Basalt runtime or CUDA/Python dependencies are missing.");
        if(!mock&&Downloaded(root)!=PackBytes)throw new IOException($"Inkling model download is incomplete ({Downloaded(root)/1e9:F2} of {PackBytes/1e9:F2} GB).");
        string exe=Path.Combine(Release(root),"bin","basalt.exe");
        progress?.Invoke("Checking runtime checksum…");await Verify(exe,ExeHash,ct);
        if(!mock){
            await VerifiedModelLease.Verify(ModelPath(root),PackHash,ct,progress);
            // Hashing the large pack can take time; recheck telemetry immediately before a real launch.
            if(vision)await BasaltMemoryPolicy.RequireVision(profile,context,ct);else await BasaltMemoryPolicy.RequireMeasured(profile,context,ct,progress);
            if(comparisonDrafts is not null&&(ResourceReader.Ram() is not {} comparisonRam||comparisonRam.Total-comparisonRam.Used<(ulong)ComparisonRamMiB*1048576UL))
                throw new IOException("Matched comparison requires 18 GiB of free RAM again after verifying the model pack.");
        }
        var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        var directory=Path.Combine(Path.GetTempPath(),"LocalDesk-Basalt-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),keyPath=Path.Combine(directory,"api-key.txt");
        var origin=new Uri("http://127.0.0.1:"+port);var client=OllamaClient.Connection(origin);
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        BasaltEngine? server=null;
        try{
            File.WriteAllText(keyPath,key,new UTF8Encoding(false));
            string gate=Path.Combine(directory,"launch.ready");
            var psi=new ProcessStartInfo(Environment.ProcessPath??throw new IOException("LocalDesk executable unavailable.")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=Release(root)};
            psi.ArgumentList.Add("--basalt-supervisor");psi.ArgumentList.Add(gate);psi.ArgumentList.Add(exe);
            psi.Environment["PATH"]=DllFolder(root)+";"+Environment.GetEnvironmentVariable("PATH");
            psi.Environment.Remove("PYTHONPATH");psi.Environment.Remove("PYTHONHOME");psi.Environment["PYTHONNOUSERSITE"]="1";
            foreach(var arg in new[]{"serve","--python",Python(root),"--api-key-file",keyPath})psi.ArgumentList.Add(arg);
            if(mock){
                foreach(var arg in new[]{"--mock-engine","--host","127.0.0.1","--port",port.ToString(),"--script","BASALT_LOCALDESK_OK"})psi.ArgumentList.Add(arg);
            }else{
                string config=Path.Combine(directory,"config.json");File.WriteAllText(config,Config(root,context,port,profile,vision,comparisonDrafts).ToJsonString(),new UTF8Encoding(false));
                psi.ArgumentList.Add("--config");psi.ArgumentList.Add(config);
            }
            var watch=Stopwatch.StartNew();
            var proc=Process.Start(psi)??throw new IOException("Basalt failed to start.");
            server=new BasaltEngine(proc,client,directory,mock?"mock":Alias,context){ResourceProfile=profile,ModelRoot=root};
            // The supervisor waits at a gate until the non-inheritable kill-on-close
            // job is installed. No engine child can escape the job during startup.
            server.job=new BasaltJob();server.job.Assign(proc);
            if(!mock&&comparisonDrafts is null)server.RecordSession(root,port);
            proc.OutputDataReceived+=(_,e)=>server.Record(e.Data);proc.ErrorDataReceived+=(_,e)=>server.Record(e.Data);
            proc.BeginOutputReadLine();proc.BeginErrorReadLine();
            File.WriteAllText(gate,"ready");
            while(true){
                ct.ThrowIfCancellationRequested();
                if(proc.HasExited)throw new IOException("Basalt exited (code "+proc.ExitCode+"). "+server.LastLog()+" Check free RAM/VRAM; try Multitasking or release other GPU workloads.");
                try{
                    using var poll=CancellationTokenSource.CreateLinkedTokenSource(ct);poll.CancelAfter(TimeSpan.FromSeconds(3));
                    var health=JsonNode.Parse(await client.GetStringAsync("/health",poll.Token));
                    if(health?["service"]?.ToString()=="basalt"&&health["api_key"]?.GetValue<bool>()==true){
                        if(health["loaded"]?.GetValue<bool>()==true){
                            var model=health["model"]?.ToString()??"";
                            if(!mock&&model!=Alias)throw new IOException("Unexpected model identity.");
                            if(mock)server.ModelOverride=model;
                            using var unauth=OllamaClient.Connection(origin);
                            using var denial=await unauth.GetAsync("/v1/models",poll.Token);
                            if(denial.IsSuccessStatusCode)throw new IOException("Basalt API authentication is not enforced.");
                            using var authorized=await client.GetAsync("/v1/models",poll.Token);authorized.EnsureSuccessStatusCode();
                            server.LoadSeconds=watch.Elapsed.TotalSeconds;server.Ready=true;server.HealthStatus="Model loaded";
                            return server;
                        }
                        progress?.Invoke("Loading Inkling model"+(health["percent"] is JsonValue percent?$" ({percent}%)":"")+"…");
                    }
                }catch(Exception e) when(!ct.IsCancellationRequested&&(e is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)){}
                await Task.Delay(750,ct);
            }
        }catch{if(server!=null)server.Dispose();else{client.Dispose();try{Directory.Delete(directory,true);}catch{}}throw;}
    }
    string? ModelOverride;
    string ActualModel=>ModelOverride??Model;
    void Record(string? line){if(line==null)return;lock(log){log.Enqueue(line[..Math.Min(800,line.Length)]);while(log.Count>24)log.Dequeue();}}
    string LastLog(){
        lock(log){
            var path=Path.Combine(sessionDir,"supervisor.log");
            try{if(File.Exists(path))return string.Join("\n",File.ReadLines(path).TakeLast(24));}catch(IOException){}
            return string.Join("\n",log);
        }
    }
    internal static JsonObject Request(string model,(string Role,string Text)[] messages,int maxTokens,string effort,SamplingProfile sampling,JsonObject? schema=null)
    {
        if(maxTokens<1||maxTokens>32768||effort is not("none" or "low" or "medium" or "high"))throw new ArgumentException("Invalid Basalt request.");
        if(messages.Length==0||messages.Any(m=>m.Role is not("system" or "user" or "assistant")))throw new ArgumentException("Invalid Basalt message roles.");
        var payload=System.Text.Json.JsonSerializer.SerializeToNode(new{model,messages=messages.Select(m=>new{role=m.Role,content=m.Text}),max_tokens=maxTokens,stream=true,stream_options=new{include_usage=true},reasoning_effort=effort,enable_thinking=effort!="none"})!.AsObject();
        sampling.Apply(payload);
        if(payload.Remove("repeat_penalty",out var penalty))payload["repetition_penalty"]=penalty;
        // Never enable lossy routing or relaxed drafting by default.
        payload["relaxed_drafting"]=false;
        if(schema!=null)payload["response_format"]=new JsonObject{["type"]="json_schema",["json_schema"]=new JsonObject{["name"]="localdesk_result",["strict"]=true,["schema"]=schema.DeepClone()}};
        return payload;
    }
    internal async Task RequireWorkflowIdle(CancellationToken ct){
        if(!await RefreshHealth(ct))throw new IOException(HealthStatus);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var state=JsonNode.Parse(await http.GetStringAsync("/status",timeout.Token));
        if(state?["busy"] is not JsonValue v||!v.TryGetValue<bool>(out bool occupied)||occupied)throw new IOException("Basalt is busy or idle status cannot be verified.");
    }
    internal async Task<BasaltResult> Chat((string Role,string Text)[] messages,int maxTokens,string effort,SamplingProfile sampling,Action<string> receive,CancellationToken ct,JsonObject? schema=null,Action<GenerationSpeed>? report=null)
    {
        if(!Running)throw new IOException("Basalt is not running.");
        if(!await RefreshHealth(ct))throw new IOException(HealthStatus);
        if(maxTokens>=Context)throw new IOException("Output limit must be smaller than the Basalt context.");
        if(messages.Sum(m=>(long)m.Text.Length)>Context*8L)throw new IOException("Conversation exceeds the conservative text size limit for this Basalt profile. Use a fresh chat or larger context.");
        var payload=Request(ActualModel,messages,maxTokens,effort,sampling,schema);
        var watch=Stopwatch.StartNew();var meter=new GenerationMeter(report??(_=>{}));double? measuredRate=null;double first=0;var text=new StringBuilder();string finish="unknown";bool done=false;int count=0;double? prompt=null,decode=null;
        using var request=new HttpRequestMessage(HttpMethod.Post,"/v1/chat/completions"){Content=JsonContent.Create(payload)};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode){var error=await response.Content.ReadAsStringAsync(ct);throw new IOException("Basalt "+(int)response.StatusCode+": "+error[..Math.Min(error.Length,1800)]);}
        using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        while(await InferenceReliability.ReadLine(reader,ct,text.Length>0) is {} line){
            if(!line.StartsWith("data:",StringComparison.Ordinal))continue;
            var raw=line[5..].Trim();
            if(raw=="[DONE]"){done=true;break;}
            var node=JsonNode.Parse(raw);
            if(node?["error"]!=null)throw new IOException("Basalt inference error: "+node["error"]);
            if(node?["choices"] is JsonArray choices&&choices.Count>0){
                var choice=choices[0];
                if(choice?["finish_reason"]?.ToString() is {Length:>0} reason)finish=reason;
                if(choice?["delta"]?["content"]?.ToString() is {Length:>0} part){
                    if(first==0)first=watch.Elapsed.TotalSeconds;text.Append(part);meter.Tick();receive(part);
                }
            }
            if(node?["usage"]?["completion_tokens"] is JsonValue c&&c.TryGetValue<int>(out int n))count=n;
            if(node?["timings"]?["prompt_ms"] is JsonValue p&&p.TryGetValue<double>(out double pm))prompt=pm/1000;
            if(node?["timings"]?["predicted_ms"] is JsonValue d&&d.TryGetValue<double>(out double dm)&&dm>0)decode=dm/1000;
            else if(node?["timings"]?["decode_ms"] is JsonValue legacy&&legacy.TryGetValue<double>(out double old)&&old>0)decode=old/1000;
            if(node?["timings"]?["predicted_per_second"] is JsonValue rate&&rate.TryGetValue<double>(out double r)&&double.IsFinite(r)&&r>0)measuredRate=r;
        }
        InferenceReliability.RequireCompletion(done);
        if(string.IsNullOrWhiteSpace(text.ToString()))throw new IOException("Basalt returned no visible answer.");
        if(measuredRate is >0&&count>0)report?.Invoke(new(measuredRate.Value,count,false,true));
        else meter.Complete(count>0?count:null,decode,decode==null);
        LastUsed=DateTime.UtcNow;
        return new(text.ToString(),finish,count,first,watch.Elapsed.TotalSeconds,prompt,decode);
    }
    internal async Task<string> VisionTurn(string question,string dataUrl,CancellationToken ct){
        await RequireWorkflowIdle(ct);
        if(ResourceReader.Ram() is not {} before||before.Total-before.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Vision running reserve not met.");
        if(question.Length>16000||!dataUrl.StartsWith("data:image/",StringComparison.Ordinal)||dataUrl.Length>5600000)throw new IOException("Vision input exceeds bounds.");
        using var request=new HttpRequestMessage(HttpMethod.Post,"/v1/chat/completions"){Content=JsonContent.Create(BasaltAttachment.VisionRequest(ActualModel,question,dataUrl))};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);response.EnsureSuccessStatusCode();
        using var stream=await response.Content.ReadAsStreamAsync(ct);using var reader=new StreamReader(stream);
        var buffer=new char[250001];int length=0;
        while(length<buffer.Length){int n=await reader.ReadAsync(buffer.AsMemory(length,buffer.Length-length),ct);if(n==0)break;length+=n;}
        if(length>250000)throw new IOException("Vision response exceeds safe limit.");
        if(ResourceReader.Ram() is not {} after||after.Total-after.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Vision running reserve not met after inference.");
        var turn=BasaltNativeTools.Parse(JsonNode.Parse(new string(buffer,0,length)),false);
        if(turn.Calls.Length!=0)throw new IOException("Vision returned unsupported tool calls.");
        return turn.Text;
    }
    internal async Task<BasaltToolTurn> ToolTurn(JsonArray messages,JsonArray tools,bool edits,CancellationToken ct,Action<GenerationSpeed>? report=null){
        await RequireWorkflowIdle(ct);
        if(ResourceReader.Ram() is not {} before||before.Total-before.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Below the configured running RAM reserve.");
        var request=new JsonObject{["model"]=ActualModel,["messages"]=messages.DeepClone(),["tools"]=tools.DeepClone(),["tool_choice"]="auto",["parallel_tool_calls"]=false,["stream"]=false,["max_tokens"]=Math.Min(2048,Context/4),["reasoning_effort"]="none",["enable_thinking"]=false,["relaxed_drafting"]=false};
        using var message=new HttpRequestMessage(HttpMethod.Post,"/v1/chat/completions"){Content=JsonContent.Create(request)};
        using var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var reader=new StreamReader(stream);
        var buffer=new char[250001];int length=0;
        while(length<buffer.Length){int n=await reader.ReadAsync(buffer.AsMemory(length,buffer.Length-length),ct);if(n==0)break;length+=n;}
        if(length>250000)throw new IOException("Basalt response exceeds safe tool envelope.");
        var node=JsonNode.Parse(new string(buffer,0,length));
        ct.ThrowIfCancellationRequested();
        if(ResourceReader.Ram() is not {} after||after.Total-after.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Below the configured running RAM reserve after inference.");
        LastUsed=DateTime.UtcNow;
        var turn=BasaltNativeTools.Parse(node,edits);
        if(node?["usage"]?["completion_tokens"] is JsonValue count&&count.TryGetValue<int>(out int tokens)&&tokens>0&&node?["timings"]?["predicted_per_second"] is JsonValue rate&&rate.TryGetValue<double>(out double tps)&&double.IsFinite(tps)&&tps>0)report?.Invoke(new(tps,tokens,false,true));
        return turn;
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try{job?.Dispose();if(!process.HasExited){process.Kill(entireProcessTree:true);process.WaitForExit(5000);}}catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        finally{process.Dispose();http.Dispose();try{Directory.Delete(sessionDir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static void Check()
    {
        if(!WorkspaceScope.IsBroad("","")||!WorkspaceScope.IsBroad("   ","")||!WorkspaceScope.IsBroad("relative",""))throw new IOException("Empty project folder regression.");
        var config=Config(@"C:\example folder",16384,18080);
        if(config["server"]?["host"]?.ToString()!="127.0.0.1"||config["models"]?[0]?["kv"]?.ToString()!="fp8"||config["models"]?[0]?["parallel"]?.GetValue<int>()!=1)throw new IOException("Basalt config fixture failed.");
        var history=MainWindow.BasaltHistory([new ChatMessage{Text="failed request"},new ChatMessage{Role="assistant",Text="server error",PauseReason="RAM low"},new ChatMessage{Text="good request"},new ChatMessage{Role="assistant",Text="answer",Successful=true},new ChatMessage{Text="current"},new ChatMessage{Role="assistant"}]).ToArray();
        if(history.Length!=3||history[0].Text!="good request"||history[2].Text!="current")throw new IOException("Basalt history regression.");
        BasaltPolicy.Check();
        var multi=Config(@"C:\example folder",16384,18080,"Multitasking");
        if(multi["engine"]?["prompt-cache"]?.GetValue<int>()!=2||multi["engine"]?["ram-reserve-mib"]?.GetValue<int>()!=4096)throw new IOException("Basalt memory profile fixture failed.");
        var p=Request(Alias,[("user","A test")],128,"none",new SamplingProfile());
        if(p["stream"]?.GetValue<bool>()!=true||p["enable_thinking"]?.GetValue<bool>()!=false||p["relaxed_drafting"]?.GetValue<bool>()!=false||p["repeat_penalty"]!=null||p["repetition_penalty"]==null)throw new IOException("Basalt request fixture failed.");
        var schema=JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""")!.AsObject();
        if(Request(Alias,[("user","test")],128,"low",new SamplingProfile(),schema)["response_format"]?["json_schema"]?["schema"]?["type"]?.ToString()!="object")throw new IOException("Basalt schema fixture failed.");
    }
}
public sealed partial class MainWindow
{
    BasaltEngine? basaltEngine;string? basaltChat;string basaltEffort="none";
    bool basaltDialogOpen;
    int basaltContext=16384;
    DateTime basaltRetryAfter=DateTime.MinValue;
    string basaltLastFailure="";
    string? basaltDiagnosticFile;
    string basaltRoot=BasaltEngine.DefaultRoot;
    int basaltIdleMinutes {get=>preferences.BasaltIdleMinutes;set=>preferences.BasaltIdleMinutes=value;}
    string basaltResourceProfile {get=>BasaltPolicy.Normalize(preferences.BasaltResourcePolicy);set=>preferences.BasaltResourcePolicy=BasaltPolicy.Normalize(value);}
    readonly Avalonia.Threading.DispatcherTimer basaltPressureTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    int basaltPressureTicks;
    void ConfigureBasaltPolicy(bool preview){
        if(preview)return;
        BasaltMemoryPolicy.SetReserve(preferences.BasaltRamReserveGiB);
        BasaltMemoryPolicy.SetWait(preferences.BasaltWaitSeconds);
        model.DropDownOpened+=async(_,_)=>await RefreshBasaltPickerReadiness();
        basaltPressureTimer.Tick+=(_,_)=>{
            if(closingWorkspace||busy||sendingRequest||basaltDialogOpen||basaltEngine==null){basaltPressureTicks=0;return;}
            var server=basaltEngine;
            bool low=ResourceReader.Ram() is {} ram&&(ram.Total-ram.Used)<BasaltMemoryPolicy.ReserveBytes+512UL*1048576UL;
            basaltPressureTicks=low?basaltPressureTicks+1:0;
            bool idle=basaltIdleMinutes>0&&DateTime.UtcNow-server.LastUsed>TimeSpan.FromMinutes(basaltIdleMinutes);
            if(!server.Running||idle||(basaltResourceProfile=="Automatic"&&basaltPressureTicks>=3)){
                StopBasalt(keepSelection:true);basaltPressureTicks=0;
                status.Text="Basalt released "+(idle?"after inactivity":"under memory pressure")+". Selected chat will reload it on demand.";
                AddActivity("inference",status.Text);
            }
        };
        basaltPressureTimer.Start();Closed+=(_,_)=>basaltPressureTimer.Stop();
    }
    static async Task<string> ChooseBasaltProfile(string policy,int context,CancellationToken ct){
        policy=BasaltPolicy.Normalize(policy);if(policy!="Automatic")return policy;
        var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault();
        return BasaltPolicy.StartupProfile(policy,ram is {} m?(long)((m.Total-m.Used)/1048576):0,gpu==null?0:gpu.TotalMiB-gpu.UsedMiB,Math.Max(16384,context));
    }
    async Task<BasaltEngine> LaunchBasalt(string root,int context,CancellationToken ct,Action<string> progress,bool releaseManaged=true){
        if(nativeServer!=null)throw new IOException("Stop the native llama.cpp server first.");
        using(var verify=CancellationTokenSource.CreateLinkedTokenSource(ct)){
            verify.CancelAfter(TimeSpan.FromSeconds(25));
            if(releaseManaged&&basaltResourceProfile!=BasaltPolicy.CpuOffload)await ReleaseOllamaForBasalt(verify.Token,progress);
            else{
                var local=new OllamaClient();
                if(await ResourceReader.Residents(local.Http,verify.Token) is not {Count:0}||await ResourceReader.Residents(ollama.Http,verify.Token) is not {Count:0})throw new IOException("Ollama is not confirmed idle. No workflow engine started.");
            }
        }
        var actual=await ChooseBasaltProfile(basaltResourceProfile,context,ct);
        // Keep 16K: the 8K allocation failed on this GPU in live testing.
        context=BasaltPolicy.SessionContext(basaltResourceProfile,context);
        basaltRoot=root;basaltContext=context;
        async Task<BasaltEngine> Attempt(string selected){
            await BasaltMemoryPolicy.RequireMeasured(selected,context,ct,progress);
            progress("Resource policy: "+basaltResourceProfile+" → "+selected+" ("+await BasaltMemory(ct)+")");
            var server=await BasaltEngine.Start(root,context,ct,progress,profile:selected);
            if(ResourceReader.Ram() is not {} available||(available.Total-available.Used)<(selected==BasaltPolicy.CpuOffload?Math.Max(BasaltMemoryPolicy.ReserveBytes,4096UL*1048576UL):BasaltMemoryPolicy.ReserveBytes)){
                server.Dispose();throw new IOException("Model loaded below the configured safety reserve; released safely.");
            }
            basaltRetryAfter=DateTime.MinValue;
            RecordBasaltAttempt($"Loaded {selected}, {context:N0} context, {server.LoadSeconds:F1}s.");
            return server;
        }
        try{
            try{return await Attempt(actual);}
            catch(Exception e) when(!ct.IsCancellationRequested&&basaltResourceProfile=="Automatic"&&actual!="Low memory"&&actual!="Fixed KV (experimental)"&&BasaltMemoryPolicy.IsGpuMemory(e.Message)){
                RecordBasaltFailure(e);
                if(BasaltMemoryPolicy.IsPoolMismatch(e.Message)){
                    progress("Shared KV allocation failed; trying fixed KV only if measured resources permit.");
                    await Task.Delay(1500,ct);return await Attempt("Fixed KV (experimental)");
                }
                progress("GPU allocation failed. Trying fixed KV (speculative drafting disabled).");
                await Task.Delay(1500,ct);return await Attempt("Fixed KV (experimental)");
            }
        }catch(Exception e) when(!ct.IsCancellationRequested){
            RecordBasaltFailure(e);throw new IOException(BasaltMemoryPolicy.Short(e.Message),e);
        }
    }
    internal static async Task ReleaseOllamaForBasalt(CancellationToken ct,Action<string> progress)
    {
        var local=new OllamaClient();
        var residents=await ResourceReader.Residents(local.Http,ct);
        if(residents==null)throw new IOException("Unable to confirm Ollama is idle.");
        if(residents.Any(r=>!System.Text.RegularExpressions.Regex.IsMatch(r.Name,@"^localdesk-(?:custom-[0-9a-f]{16}|qwen35-9b|qwen36-35b):current$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            throw new IOException("An unmanaged Ollama model is loaded. Unload it yourself before starting Basalt; LocalDesk will not interrupt another workload.");
        if(residents.Count>0){
            progress("Releasing LocalDesk-managed Ollama models…");
            await WritingReliability.ReleaseManaged(local,"",8192,true,progress,ct);
            for(int i=0;i<10;i++){
                var remaining=await ResourceReader.Residents(local.Http,ct);
                if(remaining is {Count:0})return;
                await Task.Delay(500,ct);
            }
            throw new IOException("Ollama did not release its models. No Basalt server started.");
        }
    }
    static async Task<string> BasaltMemory(CancellationToken ct)
    {
        var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault();
        return (ram is {} m?$"RAM free {(m.Total-m.Used)/1073741824d:F1} GiB":"RAM unavailable")+" · "+(gpu!=null?$"VRAM free {(gpu.TotalMiB-gpu.UsedMiB)/1024d:F1} GiB":"VRAM unavailable");
    }
    static Task BasaltPreflight(string profile,int context,CancellationToken ct)=>BasaltMemoryPolicy.RequireMeasured(profile,context,ct);
    void StopBasalt(bool keepSelection=false)
    {
        if(!keepSelection)basaltChat=null;basaltEngine?.Dispose();basaltEngine=null;loadedModel=null;
        if(!closingWorkspace)RefreshInferenceOverview();
    }
    async Task<bool> RecoverBasalt()
    {
        if(basaltEngine?.Running==true)return true;
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            basaltEngine=await BasaltEngine.Reconnect(BasaltEngine.DefaultRoot,timeout.Token,basaltResourceProfile==BasaltPolicy.CpuOffload);
            if(basaltEngine!=null){status.Text="Reconnected to existing Basalt server. "+basaltEngine.HealthStatus;AddActivity("inference",status.Text);RefreshInferenceOverview();return true;}
        }catch(Exception e){status.Text=e.Message;AddActivity("inference",e.Message);return true;}
        return false;
    }
    Task ShowBasalt()=>ShowBasalt(false); async Task ShowBasalt(bool isolatedFixture)
    {
        if(busy||sendingRequest)return;
        if(!isolatedFixture)await RecoverBasalt();
        basaltDialogOpen=true;
        var dialog=UtilityWindow("Basalt · Inkling 2 Mini (experimental)",720,640);
        var root=new TextBox{Text=basaltRoot};
        var context=new ComboBox{ItemsSource=new[]{8192,16384,32768,65536},SelectedItem=basaltContext};
        var effort=new ComboBox{ItemsSource=new[]{"none","low","medium","high"},SelectedItem=basaltEffort};
        var note=EvidenceText("Optional local backend. Does not change saved Ollama model or context settings. Basalt runs only in an explicitly selected chat; selection is remembered. Stop it before running other GPU workloads. Research and MCP text planning can opt into Basalt; project tools, document questions and experimental image input have separate checks.");
        var state=EvidenceText("");
        var memory=EvidenceText("");
        var profile=new ComboBox{ItemsSource=BasaltPolicy.Profiles,SelectedItem=basaltResourceProfile};
        if(basaltResourceProfile==BasaltPolicy.CpuOffload)context.SelectedItem=BasaltPolicy.OffloadContext; else if(basaltResourceProfile=="Multitasking"&&basaltEngine==null)context.SelectedItem=16384;
        bool reading=false;
        var reserve=new ComboBox{ItemsSource=Enumerable.Range(2,7).ToArray(),SelectedItem=BasaltMemoryPolicy.ReserveGiB};
        reserve.SelectionChanged+=async(_,_)=>{
            if(reserve.SelectedItem is not int gib||basaltEngine!=null)return;
            BasaltMemoryPolicy.SetReserve(gib);preferences.BasaltRamReserveGiB=gib;preferences.Save(store.Root);
            basaltRetryAfter=DateTime.MinValue;basaltReadiness=null;await ReadMemory();
        };
        var wait=new ComboBox{ItemsSource=BasaltMemoryPolicy.WaitOptions,SelectedItem=BasaltMemoryPolicy.WaitSeconds};
        wait.SelectionChanged+=(_,_)=>{
            if(wait.SelectedItem is not int seconds)return;
            BasaltMemoryPolicy.SetWait(seconds);preferences.BasaltWaitSeconds=seconds;preferences.Save(store.Root);
        };
        var idle=new ComboBox{ItemsSource=new[]{0,5,10,20},SelectedItem=basaltIdleMinutes};
        int previousContext=basaltResourceProfile==BasaltPolicy.CpuOffload?Math.Clamp(current.BasaltContext,8192,65536):basaltContext;
        profile.SelectionChanged+=(_,_)=>{
            bool wasOffload=basaltResourceProfile==BasaltPolicy.CpuOffload;
            if(!wasOffload&&context.SelectedItem is int n)previousContext=n;
            basaltResourceProfile=profile.SelectedItem as string??"Automatic";
            preferences.Save(store.Root);basaltReadiness=null;basaltRetryAfter=DateTime.MinValue;
            if(basaltResourceProfile is "Multitasking" or "Low memory" or "Fixed KV (experimental)")context.SelectedItem=16384;
            else if(basaltResourceProfile==BasaltPolicy.CpuOffload)context.SelectedItem=BasaltPolicy.OffloadContext;
            else if(wasOffload)context.SelectedItem=previousContext;
            context.IsEnabled=basaltResourceProfile!=BasaltPolicy.CpuOffload;
        };
        idle.SelectionChanged+=(_,_)=>{basaltIdleMinutes=idle.SelectedItem is int n?n:0;preferences.Save(store.Root);};
        var review=new CheckBox{Content="Independent review for complex text requests (all local models)",IsChecked=preferences.BasaltIndependentReview};
        review.IsCheckedChanged+=(_,_)=>{preferences.BasaltIndependentReview=review.IsChecked==true;preferences.Save(store.Root);};
        var monitor=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        async Task ReadMemory(){
            if(reading)return;reading=true;
            try{
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(timeout.Token)).FirstOrDefault();
                if(ram is not {} m||gpu==null){memory.Text="RAM or GPU telemetry unavailable; startup refused until measured.";return;}
                long free=(long)((m.Total-m.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
                string selected=BasaltPolicy.Normalize(profile.SelectedItem as string);
                if(selected=="Automatic")selected=BasaltPolicy.StartupProfile(selected,free,vram,Math.Max(16384,context.SelectedItem is int size0?size0:16384));
                int ctx=context.SelectedItem is int size?size:16384;
                ctx=BasaltPolicy.SessionContext(selected,ctx);
                memory.Text=basaltEngine?.Running==true?await BasaltMemory(timeout.Token)+" | Engine running":BasaltMemoryPolicy.Describe(selected,ctx,free,vram);
            }
            catch{memory.Text="Memory reading unavailable.";}finally{reading=false;}
        }
        monitor.Tick+=async(_,_)=>await ReadMemory();monitor.Start();
        dialog.Closed+=(_,_)=>{monitor.Stop();basaltDialogOpen=false;};
        if(basaltEngine?.Running==true)context.SelectedItem=basaltEngine.Context;
        var savedDiagnostic=Path.Combine(store.Root,"diagnostics","basalt-last-error.txt");
        if(basaltDiagnosticFile==null&&File.Exists(savedDiagnostic))basaltDiagnosticFile=savedDiagnostic;
        var details=Button("Copy last startup diagnostics",async(_,_)=>{if(basaltDiagnosticFile!=null&&File.Exists(basaltDiagnosticFile)&&Clipboard is {} clip)await clip.SetTextAsync(File.ReadAllText(basaltDiagnosticFile));});
        var start=Button("Start Basalt",null);var test=Button("Run short text benchmark",null);var use=Button("Use Basalt in this chat",null);var stop=Button("Stop Basalt",null);
        using var lifetime=new CancellationTokenSource();CancellationTokenSource? active=null;
        void Refresh(){
            string folder=root.Text??"";
            try{state.Text=basaltEngine?.Running==true?$"{basaltEngine.HealthStatus} · Inkling 2 Mini · {basaltEngine.Context:N0} context · "+basaltEngine.ResourceProfile+" · "+(basaltEngine.Reconnected?"reconnected":$"load {basaltEngine.LoadSeconds:F1}s")+"\n"+(basaltChat==current.Id?"Enabled for this chat.":"Not selected for this chat."):$"Runtime: {(BasaltEngine.RuntimeReady(folder)?"installed":"missing dependencies")} · Model: {BasaltEngine.Downloaded(folder)/1e9:F2} / {BasaltEngine.PackBytes/1e9:F2} GB";}
            catch(Exception e){state.Text=e.Message;}
            start.IsEnabled=active==null&&basaltEngine?.Running!=true;
            test.IsEnabled=active==null&&basaltEngine?.Running==true&&basaltEngine.Ready;
            use.IsEnabled=active==null&&(test.IsEnabled||basaltResourceProfile=="Automatic");
            use.Content=basaltResourceProfile=="Automatic"?"Use automatic backend in this chat":"Use Basalt in this chat";
            details.IsEnabled=basaltDiagnosticFile!=null;
            stop.IsEnabled=active!=null||basaltEngine!=null||basaltChat!=null||current.PreferBasalt;
            wait.IsEnabled=reserve.IsEnabled=root.IsEnabled=profile.IsEnabled=active==null&&basaltEngine?.Running!=true; context.IsEnabled=profile.IsEnabled&&basaltResourceProfile!=BasaltPolicy.CpuOffload;
        }
        start.Click+=async(_,_)=>{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromMinutes(8));active=timeout;Refresh();
            try{
                if(nativeServer!=null)throw new IOException("Stop the native llama.cpp server first.");
                basaltEngine=await BasaltEngine.Reconnect(root.Text??"",timeout.Token,basaltResourceProfile==BasaltPolicy.CpuOffload);
                if(basaltEngine!=null){note.Text="Reconnected to existing Basalt server. "+basaltEngine.HealthStatus;return;}
                basaltResourceProfile=profile.SelectedItem as string??"Automatic";preferences.Save(store.Root);
                StopBasalt();
                basaltEngine=await LaunchBasalt(root.Text??"",context.SelectedItem is int size?size:16384,timeout.Token,s=>note.Text=s);
                note.Text="Basalt is loaded. Run a benchmark, then select Use Basalt in this chat.";
            }catch(Exception e){StopBasalt();note.Text=e is OperationCanceledException?"Launch cancelled or timed out.":BasaltMemoryPolicy.Short(e.Message)+(basaltResourceProfile=="Automatic"&&BasaltMemoryPolicy.IsMemory(e.Message)?" Select Use automatic backend in this chat to use a fitted local Ollama model if needed.":"");}
            finally{active=null;Refresh();}
        };
        test.Click+=async(_,_)=>{
            if(basaltEngine==null)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromMinutes(3));active=timeout;Refresh();
            try{
                var schema=JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"integer"}},"required":["answer"],"additionalProperties":false}""")!.AsObject();
                var structured=await basaltEngine.Chat([("user","Return the answer to 19 + 23 in JSON.")],128,"none",SamplingProfile.Preset("Deterministic"),_=>{},timeout.Token,schema);
                bool correct=structured.Finish=="stop"&&JsonNode.Parse(structured.Text)?["answer"]?.GetValue<int>()==42;
                var result=await basaltEngine.Chat([("user","Write a concise 100-word explanation of why the sky appears blue. No headings.")],256,"none",SamplingProfile.Preset("Deterministic"),_=>{},timeout.Token);
                note.Text="Short validation benchmark (not a general quality score)\nStructured answer correct: "+correct+"\n"+structured.Summary+"\nProse: "+result.Summary+"\n\n"+result.Text;
            }catch(Exception e){note.Text=e.Message;}
            finally{active=null;Refresh();}
        };
        use.Click+=async(_,_)=>{
            if(basaltResourceProfile!="Automatic"&&(basaltEngine?.Running!=true||!await basaltEngine.RefreshHealth(lifetime.Token))){Refresh();return;}
            if(basaltEngine?.Running!=true){basaltRoot=root.Text??BasaltEngine.DefaultRoot;basaltContext=BasaltPolicy.SessionContext(basaltResourceProfile,context.SelectedItem is int size?size:16384);}
            if((pendingImages.Count>0||pendingFiles.Count>0)&&!BasaltAttachment.Accepts("",pendingFiles,pendingImages)&&!(pendingImages.Count==0&&pendingFiles.Count==1&&AttachmentAudit.Supported(pendingFiles[0]))){note.Text="Choose text or one supported image, document, folder or manifest.";return;}
            basaltChat=current.Id;basaltEffort=effort.SelectedItem as string??"none";
            current.PreferBasalt=true;if(basaltResourceProfile!=BasaltPolicy.CpuOffload)current.BasaltContext=basaltEngine?.Context??basaltContext;current.BasaltRoot=basaltRoot;current.BasaltEffort=basaltEffort;Save();SyncMainModelPicker();
            status.Text=basaltResourceProfile=="Automatic"?"Automatic local backend selected (Inkling preferred, local fallback if memory is insufficient).":"Basalt selected for this chat (remembered across restarts).";RefreshInferenceOverview();dialog.Close();
        };
        stop.Click+=(_,_)=>{if(active!=null)active.Cancel();else{current.PreferBasalt=false;StopBasalt();Save();SyncMainModelPicker();note.Text="Basalt stopped and this chat returned to Ollama. Other saved model settings unchanged.";Refresh();}};
        root.TextChanged+=(_,_)=>Refresh();
        dialog.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(12),Spacing=5,Children={note,state,memory,EvidenceText("Resource profile (8K CPU offload is opt-in, text only and needs more free system RAM. Uses 8K for chat and project tools; no vision, document or 16K specialist tasks.)"),profile,EvidenceText("RAM kept free while Basalt runs (GiB, default 4). Lower values leave less memory for other apps."),reserve,EvidenceText("Wait for a RAM shortfall of up to 256 MiB (seconds)"),wait,review,details,Button("Recent startup attempts",(_,_)=>note.Text=BasaltAttemptHistory()),EvidenceText("Release model after idle minutes (0 = keep loaded)"),idle,EvidenceText("Installed Basalt folder"),root,EvidenceText("Server context (does not alter saved chat context)"),context,EvidenceText("Reasoning effort"),effort,start,test,use,stop,Button("Refresh server / download status",async(_,_)=>{if(active!=null)return;if(basaltEngine==null)await RecoverBasalt();if(basaltEngine!=null)await basaltEngine.RefreshHealth(lifetime.Token);Refresh();}),Button("Close",(_,_)=>dialog.Close())}}};
        if(basaltEngine!=null)await basaltEngine.RefreshHealth(lifetime.Token);
        await ReadMemory();Refresh();await dialog.ShowDialog(this);
    }
    internal static IEnumerable<(string Role,string Text)> BasaltHistory(IEnumerable<ChatMessage> messages)
    {
        ChatMessage? pending=null;
        foreach(var m in messages){
            if(m.Role=="user"&&m.Text.Length>0){pending=m;continue;}
            if(m.Role!="assistant"||m.Text.Length==0)continue;
            if(m.Successful&&string.IsNullOrEmpty(m.PauseReason)){
                if(pending!=null)yield return ("user",pending.Text);
                yield return ("assistant",m.Text);
            }
            pending=null;
        }
        if(pending!=null)yield return ("user",pending.Text);
    }
    async Task RunBasaltChat(ChatMessage user,ChatMessage reply,CancellationToken ct)
    {
        reply.IntelligenceRoute="Basalt";
        if(basaltEngine?.Running==true&&ResourceReader.Ram() is {} free&&(free.Total-free.Used)<BasaltMemoryPolicy.ReserveBytes){
            StopBasalt(keepSelection:true);basaltLastFailure="Available RAM below the configured safety reserve.";basaltRetryAfter=DateTime.UtcNow.AddSeconds(90);
        }
        if(basaltEngine?.Running==true&&!BasaltPolicy.MatchesSession(basaltResourceProfile,basaltContext,basaltEngine.Context,basaltEngine.ResourceProfile))StopBasalt(keepSelection:true);
        if(basaltEngine?.Running!=true){
            StopBasalt(keepSelection:true);
            if(basaltResourceProfile=="Automatic"&&DateTime.UtcNow<basaltRetryAfter){
                await RunBasaltFallback(user,reply,basaltLastFailure,ct);return;
            }
            var loading=Stopwatch.StartNew();
            try{basaltEngine=await LaunchBasalt(basaltRoot,basaltContext,ct,s=>{status.Text=s;AddActivity("inference",s);});}
            catch(Exception e) when(!ct.IsCancellationRequested&&basaltResourceProfile=="Automatic"&&BasaltMemoryPolicy.IsMemory(e.Message)){
                runCollector?.ModelLoad(loading.Elapsed.TotalSeconds);await RunBasaltFallback(user,reply,e.Message,ct);return;
            }
            runCollector?.ModelLoad(loading.Elapsed.TotalSeconds);
        }
        var server=basaltEngine;
        reply.RunModel=BasaltEngine.Alias;reply.IntelligenceRoute="Basalt";
        reply.IntelligenceReason="User-selected local text backend. Ollama model and saved context unchanged.";
        AddActivity("inference",reply.IntelligenceReason);
        var max=Math.Min(current.OutputTokens,server.Context/3);
        if(max<current.OutputTokens)AddActivity("inference",$"Basalt output cap for this request: {max:N0} tokens; saved output limit unchanged.");
        bool independent=basaltResourceProfile!=BasaltPolicy.CpuOffload&&preferences.BasaltIndependentReview&&preferences.IntelligentTeams&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;
        bool review=UniversalAnswerPolicy.RequiresImplementation(user.Text)||independent&&BasaltPolicy.NeedsReview(user.Text);
        var history=new List<(string Role,string Text)>{("system","You are a helpful local assistant. Be direct and accurate. Answer the current request, including every explicit deliverable. For code requests include actual implementations and executable tests when asked; do not substitute TODOs or test outlines. Ordinary code generation and creative writing are allowed. A repeated request is not a request to reproduce somebody else's text verbatim. No file or project tools are available. Do not claim to have edited files or run tests.")};
        string plan=ChatAnswerChecks.Plan(user.Text);
        if(review&&plan.Length>0){
            history[0]=("system",history[0].Text+"\nBefore answering, fulfill these explicit requirements:\n"+plan+"\nImplementation design constraints:\n"+CodeRepairSections.Design(user.Text)+"\nCheck your answer against each before finishing. If you cannot implement a requested component, disclose it plainly.");
            AddActivity("review","Planned requirements: "+string.Join(", ",ChatAnswerChecks.Requested(user.Text)));
        }
        var skill=LocalSkillContext(user.Text);if(skill.Length>0)history.Add(("system",skill));
        if(current.ContextSummary.Length>0)history.Add(("user","Carry-forward notes:\n"+current.ContextSummary));
        var prior=TaskFocus.Select(current,user.Text,out string focus);
        if(focus.Length>0)AddActivity("inference",focus+": only relevant task context sent; full history preserved.");
        history.AddRange(prior);
        if(history.Count>1&&history[1].Role=="system"){history[0]=("system",history[0].Text+"\n"+history[1].Text);history.RemoveAt(1);}
        bool emitted=false;
        try{
            if(review){SetMiniPhase("Inkling draft for independent review");status.Text="Drafting with Inkling; final answer follows review.";}
            var result=await server.Chat(history.ToArray(),max,basaltEffort,current.Sampling??new SamplingProfile(),part=>{if(!review){emitted=true;pendingReplyText.Push(part);}},ct,report:reading=>{if(reading.Finished)reply.Generation=reading;UpdateSpeed(reading);});
            reply.IntelligenceSteps.Add(new("Basalt text generation",BasaltEngine.Alias,max,result.Finish,result.Wall));
            runCollector?.Inference(new(result.Prompt??result.First,result.Decode??Math.Max(0,result.Wall-result.First),result.Prompt==null||result.Decode==null));
            reply.EvidenceNote=result.Summary;AddActivity("inference",result.Summary);
            if(result.Finish!="stop")throw new IOException("Basalt response did not end normally ("+result.Finish+").");
            if(review){
                var answer=await ReviewBasaltDraft(user.Text,result.Text,max,reply,ct,independent);
                pendingReplyText.Push(answer);
            }
        }catch(OperationCanceledException){StopBasalt();throw;}
        catch(Exception e){
            bool memoryError=BasaltMemoryPolicy.IsMemory(e.Message);
            RecordBasaltFailure(e);
            StopBasalt(keepSelection:memoryError&&basaltResourceProfile=="Automatic");
            if(memoryError&&!emitted&&basaltResourceProfile=="Automatic"){
                await RunBasaltFallback(user,reply,basaltLastFailure,ct);return;
            }
            throw new IOException(BasaltMemoryPolicy.Short(e.Message)+(emitted?" Partial response retained; no automatic replay.":""),e);
        }
    }
}
