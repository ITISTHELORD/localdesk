using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalDesk;

internal sealed class NanoSession : IProjectSession
{
    internal const string Id="localdesk-backend-selector:mistral5nano-project", Alias="local-nano";
    const string ModelHash="A4112E8130F4AC34979A4E3B41EF93327786E5CB85A8CCC64D8A25A653FCC200";
    const string EngineHash="B3B6E948514C869D5A371E83A6C89DB24FFAF726BD81BBB004CE72EE990DB614";
    const string PythonHash="9B7BFFC26240463C965A2A2A5FADA1D8E741C21C25CD2E977728C339B82D9977";
    static readonly string Home=LocalAssets.Location("NANO_HOME","nano");
    static readonly string Model=Path.Combine(Home,"Mistral-5-Nano-Preview-MXFP4.basalt");
    static readonly string Runner=Path.Combine(Home,"runner","basalt-v0.10.0-windows-x64");
    static readonly string Exe=Path.Combine(Runner,"bin","basalt.exe"), Python=Path.Combine(Runner,".venv","Scripts","python.exe");
    readonly List<FileStream> binaries=[];
    readonly BasaltJob job=new();
    readonly string scratch=Path.Combine(Path.GetTempPath(),"LocalDesk-Nano-"+Guid.NewGuid().ToString("N"));
    FileStream? pack;
    Process? server;
    HttpClient? client;
    Timer? monitor;
    bool closed;
    volatile bool lowMemory;
    public Action<GenerationSpeed>? Meter {get;set;}

    internal static bool Available(){
        try{
            return OperatingSystem.IsWindows()&&File.Exists(Exe)&&File.Exists(Python)&&
                File.Exists(Path.Combine(Qwen4BasaltPreset.Cuda,"cublas64_13.dll"))&&
                File.Exists(Path.Combine(Qwen4BasaltPreset.Cuda,"cublasLt64_13.dll"))&&
                new FileInfo(Model) is {Exists:true,Length:59214119810L};
        }catch{return false;}
    }
    static async Task<long> Ready(CancellationToken ct,Action<string> progress){
        // A brief encoding job can start during the 55 GiB integrity check.
        // Never start a second engine or interrupt the other workload.
        for(int i=0;;i++){
            try{return await Headroom(ct);}
            catch(IOException e)when(i<5&&e.Message.Contains("active ffmpeg workload",StringComparison.OrdinalIgnoreCase)){
                if(i==0)progress("Waiting up to 15 seconds for FFmpeg to finish before starting Nano…");
                await Task.Delay(3000,ct);
            }
        }
    }
    static async Task<long> Headroom(CancellationToken ct){
        long vram=0;
        try{
            using var veyra=Process.GetProcessesByName("Veyra").FirstOrDefault();
            if(veyra!=null)throw new IOException("Close Veyra to free the GPU before using Nano.");
            await Qwen4Preset.Check(true,ct,true,project:true,freeVram:value=>vram=value);
        }catch(IOException e){throw new IOException(e.Message.Replace("Qwen4","Mistral 5 Nano"),e);}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException("Timed out checking the GPU for Nano. Try again when the GPU is idle.");}
        // Keep the tested 8034 MiB allocation when more VRAM is free. Larger expert
        // placements can otherwise leave too little room for Basalt's elastic KV cache.
        return Math.Max(4352,vram-8034);
    }
    async Task Verify(CancellationToken ct,Action<string> progress){
        foreach(var (path,hash) in new[]{(Exe,EngineHash),(Python,PythonHash)}){
            if(WorkspaceScope.HasReparsePoint(path))throw new IOException("Linked Nano runtime paths are unavailable.");
            var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            binaries.Add(file);
            if(Convert.ToHexString(await SHA256.HashDataAsync(file,ct))!=hash)
                throw new IOException("Nano's Basalt or Python launcher has changed. Check the local installation.");
        }
        if(WorkspaceScope.HasReparsePoint(Model))throw new IOException("Linked Nano weights are unavailable.");
        pack=VerifiedProjectModel.Take(Model);
        if(pack!=null){progress("Reusing the verified Nano model file");return;}
        progress("Verifying Mistral 5 Nano · 55 GiB");
        var report=new Progress<int>(value=>{if(!closed&&!ct.IsCancellationRequested)progress($"Verifying Mistral 5 Nano · {value}%");});
        var input=new FileStream(Model,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan);
        try{
            await Task.Run(()=>{
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer=new byte[2*1024*1024];
                int next=10;
                while(true){
                    ct.ThrowIfCancellationRequested();
                    int n=input.Read(buffer);
                    if(n==0)break;
                    hash.AppendData(buffer,0,n);
                    if(input.Position*100>=input.Length*next){((IProgress<int>)report).Report(next);next+=10;}
                }
                if(Convert.ToHexString(hash.GetHashAndReset())!=ModelHash)throw new IOException("Nano model verification failed. Check the MXFP4 file.");
            },ct);
            pack=input;
        }catch{input.Dispose();throw;}
    }
    internal static async Task<NanoSession> Start(CancellationToken ct,Action<string> progress){
        if(!Available())throw new IOException("Mistral 5 Nano, Basalt 0.10 or CUDA is missing from this PC.");
        progress("Checking Mistral 5 Nano memory and GPU availability");
        await Ready(ct,progress);
        var run=new NanoSession();
        try{
            await run.Verify(ct,progress);
            long reserve=await Ready(ct,progress);
            progress("Starting Nano · Basalt 0.10 · 16K context · first response may take several minutes");
            await run.Launch(reserve,ct);
            return run;
        }catch{run.Dispose();throw;}
    }
    async Task Launch(long reserve,CancellationToken ct){
        Directory.CreateDirectory(scratch);
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),keyPath=Path.Combine(scratch,"session.key");
        await File.WriteAllTextAsync(keyPath,key,ct);
        var socket=new TcpListener(IPAddress.Loopback,0);
        socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        var info=new ProcessStartInfo(Exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Runner,
            RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(var k in info.Environment.Keys.Where(k=>k.StartsWith("BASALT_",StringComparison.OrdinalIgnoreCase)||
            k is "PYTHONPATH" or "PYTHONHOME").ToArray())info.Environment.Remove(k);
        info.Environment["PATH"]=Qwen4BasaltPreset.Cuda+";"+Environment.GetEnvironmentVariable("PATH");
        info.Environment["PYTHONNOUSERSITE"]=info.Environment["PYTHONDONTWRITEBYTECODE"]=info.Environment["PYTHONUTF8"]="1";
        info.Environment["NO_PROXY"]="127.0.0.1,localhost";
        foreach(string arg in new[]{"serve",Model,"--python",Python,"--host","127.0.0.1","--port",port.ToString(),
            "--api-key-file",keyPath,"--alias",Alias,"--max-running","1","--vision","off","--kv","int8",
            "--max-context","16384","--vram-reserve-mib",reserve.ToString(),"--ram-reserve-mib","3072",
            "--spec","4","--stall-seconds","300","--request-lines","--reasoning-effort","low","--reasoning-budget-tokens","96",
            "--totals-file",Path.Combine(scratch,"totals.json"),"--resident-budget-gib","1","--expert-cache","auto"})info.ArgumentList.Add(arg);
        server=Process.Start(info)??throw new IOException("Cannot start Nano through Basalt.");
        job.Assign(server);
        server.BeginErrorReadLine();server.BeginOutputReadLine();
        monitor=new Timer(_=>{
            if(ResourceReader.Ram() is {} r&&(r.Total-r.Used)/1048576>=2048)return;
            lowMemory=true;job.Dispose();
        },null,1000,1000);
        client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
            BaseAddress=new Uri("http://127.0.0.1:"+port),Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=8388608};
        client.DefaultRequestHeaders.Authorization=new("Bearer",key);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while(!timeout.IsCancellationRequested){
            CheckRunning();
            try{
                using var poll=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);poll.CancelAfter(2000);
                var body=JsonNode.Parse(await client.GetStringAsync("/v1/models",poll.Token));
                if(body?["data"]?.AsArray().Any(n=>n?["id"]?.ToString()==Alias)!=true)
                    throw new IOException("Unexpected model on the local Nano port.");
                CheckRunning();
                File.Delete(keyPath);
                return;
            }catch(HttpRequestException e)when(e.StatusCode==null||e.StatusCode==HttpStatusCode.ServiceUnavailable){}
             catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
            await Task.Delay(350,ct);
        }
        ct.ThrowIfCancellationRequested();
        throw new IOException("Nano did not become ready in two minutes. Check free GPU memory.");
    }
    void CheckRunning(){
        if(lowMemory)throw new IOException("Nano stopped to leave 2 GiB of RAM free. Close other apps before retrying.");
        if(server==null||server.HasExited)throw new IOException("Nano stopped. Check GPU and system memory, then try again.");
    }
    public async Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
        CheckRunning();
        var payload=QwenProjectSession.Payload(history,tools);
        payload["model"]=Alias;payload.Remove("enable_thinking");payload.Remove("preserve_thinking");
        payload["reasoning_effort"]="low";payload["temperature"]=0.1;payload["max_tokens"]=1024;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromMinutes(8));
        using var content=new StringContent(payload.ToJsonString(),Encoding.UTF8,"application/json");
        var clock=Stopwatch.StartNew();
        try{
            using var reply=await client!.PostAsync("/v1/chat/completions",content,limit.Token);
            var raw=await reply.Content.ReadAsStringAsync(limit.Token);
            CheckRunning();
            if(!reply.IsSuccessStatusCode){
                string hint=raw.Contains("KV",StringComparison.OrdinalIgnoreCase)||raw.Contains("context",StringComparison.OrdinalIgnoreCase)?
                    "Shorten the request or reduce the attached text to fit the 16K context.":
                    "Check free GPU memory and try a smaller request.";
                throw new IOException($"Nano returned HTTP {(int)reply.StatusCode}. {hint} No tool ran this step.");
            }
            var body=JsonNode.Parse(raw)??throw new IOException("Nano returned an empty response.");
            if(StreamReading.Speed(body,clock.Elapsed.TotalSeconds) is {} speed)Meter?.Invoke(speed);
            return BasaltNativeTools.Parse(body,edits);
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException("Nano took over eight minutes on one step. Try a smaller request.");}
         catch(HttpRequestException){CheckRunning();throw new IOException("Lost connection to local Nano. No tool ran this step.");}
    }
    public void Dispose(){
        if(closed)return;
        closed=true;monitor?.Dispose();client?.Dispose();job.Dispose();
        if(server!=null){
            try{if(!server.HasExited&&!server.WaitForExit(2000))server.Kill(true);}catch(InvalidOperationException){}
            server.Dispose();
        }
        foreach(var binary in binaries)binary.Dispose();
        VerifiedProjectModel.Keep(pack);
        try{File.Delete(Path.Combine(scratch,"session.key"));File.Delete(Path.Combine(scratch,"totals.json"));Directory.Delete(scratch);}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
