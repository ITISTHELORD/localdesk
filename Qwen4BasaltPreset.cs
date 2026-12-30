using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalDesk;

internal static class Qwen4BasaltPreset
{
    internal const string Id="localdesk-qwen4-basalt-preview", Label="Qwen4 35B (Basalt Fast)";
    internal const string PerformanceId="localdesk-qwen4-basalt-performance", PerformanceLabel="Qwen4 35B (Basalt Performance · up to 9 GiB)";
    internal const int EverydayContext=16384;
    internal const string EverydayId="localdesk-qwen4-adaptive", EverydayLabel="Qwen4 35B · Adaptive 16K";
    internal const int LongContext=65536;
    internal const string LongId="localdesk-qwen4-basalt-long";
    internal static string LongLabel=>$"Qwen4 35B (Basalt · {LongContext/1024}K Long Context)";
    internal static int PreviewBytes(int context)=>checked(context*12);
    internal static string ExpertProfile => Path.Combine(Upstream,"data","profiles","qwen4exp-40x256.prof");
    internal const string Alias="qwen4-basalt-nvfp4";
    internal const string ModelHash="40f7b2c0449eef1bc0d4002776a88d307df57a3ed9e11b0bddf198e9a153dee9";
    internal static string Root => LocalAssets.Location("QWEN4_CUDA_HOME", "qwen4-basalt-upstream-preview");
    internal static string Model => Path.Combine(LocalAssets.Models,"Qwen4-Basalt","Qwen4-35B-A3B-NVFP4.basalt");
    internal static string Upstream => LocalAssets.Location("BASALT_HOME", "basalt-v0.12.0-windows-x64");
    internal static string Exe => Path.Combine(Upstream,"bin","basalt.exe");
    internal static string Python => Path.Combine(Upstream,".venv","Scripts","python.exe");
    internal static string Cuda => Path.Combine(Root,"cuda-13.5-portable","bin","x64");
    internal static bool Available()
    {
        try {
            return OperatingSystem.IsWindows()&&File.Exists(Exe)&&File.Exists(Python)&&
                File.Exists(Path.Combine(Cuda,"cublas64_13.dll"))&&File.Exists(Path.Combine(Cuda,"cublasLt64_13.dll"))&&
                File.Exists(Path.Combine(Upstream,"uv.lock"))&&new FileInfo(Model).Length==46176601478L;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    internal static int ProjectCacheGiB(long freeRamMiB)=>freeRamMiB>=18432?6:freeRamMiB>=16384?4:freeRamMiB>=14336?2:1;
    internal static string? MemoryBlock(long ram,long gpu,long utilization,bool startup,bool project=false,bool adaptivePerformance=false)
    {
        // Only the single-slot, 16K project runner uses this smaller startup budget.
        // Basalt sizes GPU experts after allocating weights, context and its VRAM reserve.
        // Keep 12 GiB of startup headroom beyond the selected 1, 2, 4 or 6 GiB host cache.
        long minRam=startup?(project?13312:adaptivePerformance?16384:18432):4096,minGpu=startup?(project?12288:13900):850;
        if(ram>=minRam&&gpu>=minGpu&&(!startup||utilization<25))return null;
        return $"Qwen4 needs {minRam:N0} MiB free RAM and {minGpu:N0} MiB free VRAM"+
            (startup?" with GPU use below 25%":"")+$". Available {ram:N0} MiB RAM, {gpu:N0} MiB VRAM, GPU {utilization}%.";
    }
    internal static async Task VerifyRuntime(CancellationToken ct)
    {
        using var exe=File.OpenRead(Exe);
        if(Convert.ToHexString(await SHA256.HashDataAsync(exe,ct))!="71FD53D5AC831B597D670AA6FE91FD0760F8335C639D7F27A5AFC88A16FCD844")
            throw new IOException("The Basalt Fast binary checksum changed. LocalDesk did not launch it.");
    }
}

internal sealed partial class NativeLlama
{
    BasaltJob? qwen4Job;
    string? qwen4Directory;
    internal bool Qwen4Basalt => qwen4Job!=null;
    internal bool IsRunning => !process.HasExited;
    internal int PerformanceGiB {get;private set;}
    internal static async Task<NativeLlama> StartQwen4Basalt(CancellationToken ct,bool performance,int context,int? projectCache=null,bool compact=false,bool glimmer=false,bool draft=false)
    {
        if(compact&&(!performance||context!=Qwen4Preset.Context))throw new ArgumentException("Only 4K Performance supports the compact cache.");
        if(projectCache!=null&&(performance||context!=QwenProjectSession.Context||projectCache is not (1 or 2 or 4 or 6)))
            throw new ArgumentException("Unsupported project cache profile.");
        string directory=Path.Combine(Path.GetTempPath(),"LocalDesk-Qwen4Basalt-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string gate=Path.Combine(directory,"launch.ready"), keyPath=Path.Combine(directory,"api-key.txt");
        NativeLlama? server=null;
        try{
            var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
            var origin=new Uri("http://127.0.0.1:"+port);
            string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(keyPath,key,new UTF8Encoding(false));
            var host=Environment.ProcessPath??throw new IOException("LocalDesk executable unavailable.");
            var info=new ProcessStartInfo(host){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
                WorkingDirectory=Qwen4BasaltPreset.Upstream
            };
            if(Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(typeof(NativeLlama).Assembly.Location);
            info.Environment["PATH"]=Qwen4BasaltPreset.Cuda+";"+Environment.GetEnvironmentVariable("PATH");
            info.Environment.Remove("PYTHONPATH");info.Environment.Remove("PYTHONHOME");info.Environment["PYTHONNOUSERSITE"]="1";
            string alias=glimmer?GlimmerBasalt24.Alias:Qwen4BasaltPreset.Alias;
            if(glimmer){
                foreach(var arg in new[]{"--basalt-supervisor",gate,Qwen4BasaltPreset.Exe,"serve",GlimmerBasalt24.PathName,
                    "--python",Qwen4BasaltPreset.Python,"--host","127.0.0.1","--port",port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--api-key-file",keyPath,"--alias",alias,"--max-context",context.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--max-running","1","--vision","off","--kv","int8","--spec",draft?"8":"0","--vram-reserve-mib",draft?"640":"768"})
                    info.ArgumentList.Add(arg);
            }else foreach(var arg in new[]{"--basalt-supervisor",gate,Qwen4BasaltPreset.Exe,"serve",Qwen4BasaltPreset.Model,
                "--python",Qwen4BasaltPreset.Python,"--host","127.0.0.1","--port",port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--api-key-file",keyPath,"--alias",Qwen4BasaltPreset.Alias,"--max-context",context.ToString(System.Globalization.CultureInfo.InvariantCulture),"--max-running","1",
                "--vision","off","--kv","int8","--resident-budget-gib",performance?(compact?"7":"9"):(projectCache??6).ToString(System.Globalization.CultureInfo.InvariantCulture),"--ram-reserve-mib","4096","--vram-reserve-mib",projectCache!=null?"3584":"1792"})
                info.ArgumentList.Add(arg);
            if(projectCache!=null){info.ArgumentList.Add("--expert-cache");info.ArgumentList.Add("auto");}
            // A single project slot may grow past the elastic pool's initial
            // allocation after a tool reply. Reserve its KV before expert sizing.
            if(!glimmer&&(projectCache!=null||context==Qwen4BasaltPreset.LongContext)){
                info.ArgumentList.Add("--kv-resident");
                info.ArgumentList.Add(context.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            if(performance){
                if(!File.Exists(Qwen4BasaltPreset.ExpertProfile))throw new IOException("The Qwen4 expert profile is missing.");
                foreach(var option in new[]{"--drafter","dflash2","--resident-experts","--expert-cache","auto","--expert-profile",Qwen4BasaltPreset.ExpertProfile})
                    info.ArgumentList.Add(option);
            }
            var proc=Process.Start(info)??throw new IOException("Could not start Basalt Fast.");
            server=new NativeLlama(proc,origin){SessionKey=key,qwen4Directory=directory,PerformanceGiB=compact?7:9};
            server.qwen4Job=new BasaltJob();server.qwen4Job.Assign(proc);
            proc.OutputDataReceived+=(_,e)=>server.Record(e.Data);proc.ErrorDataReceived+=(_,e)=>server.Record(e.Data);
            proc.BeginOutputReadLine();proc.BeginErrorReadLine();
            File.WriteAllText(gate,"ready");
            using var http=OllamaClient.Connection(origin);
            http.DefaultRequestHeaders.Authorization=new("Bearer",key);
            while(true){
                ct.ThrowIfCancellationRequested();
                if(proc.HasExited&&Environment.GetCommandLineArgs().Contains("--race24")){
                    string log=Path.Combine(directory,"supervisor.log");
                    if(File.Exists(log)){
                        var raw=File.ReadAllLines(log).TakeLast(13).Select(s=>s.Replace(key,"[key]").Replace(keyPath,"[file]"));
                        throw new IOException("Test worker exited. "+string.Join(" | ",raw));
                    }
                }
                if(proc.HasExited)throw new IOException("Basalt Fast exited before the API was ready (exit "+proc.ExitCode+"). Check the runtime and available memory.");
                try{
                    using var poll=CancellationTokenSource.CreateLinkedTokenSource(ct);poll.CancelAfter(TimeSpan.FromSeconds(3));
                    var body=JsonNode.Parse(await http.GetStringAsync("/v1/models",poll.Token));
                    if(body?["data"] is JsonArray models&&models.Any(n=>n?["id"]?.ToString()==alias)){
                        using var unauth=OllamaClient.Connection(origin);
                        using var denial=await unauth.GetAsync("/v1/models",poll.Token);
                        if(denial.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                            throw new IOException("Basalt Fast refused to start without verified API authentication.");
                        File.Delete(keyPath);
                        return server;
                    }
                }catch(Exception e) when(!ct.IsCancellationRequested&&(e is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)){}
                await Task.Delay(500,ct);
            }
        }catch{
            if(server!=null)server.Dispose();else TryDeleteQwen4Directory(directory);
            throw;
        }
    }
    static void TryDeleteQwen4Directory(string directory)
    {
        try{Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
