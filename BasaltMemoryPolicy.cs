using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class BasaltMemoryPolicy
{
    internal static readonly int[] WaitOptions=[0,4,8,16];
    internal static int WaitSeconds {get;private set;}=8;
    internal static void SetWait(int seconds)=>WaitSeconds=WaitOptions.Contains(seconds)?seconds:8;
    internal static int ReserveGiB {get; private set;}=4;
    internal static int ReserveMiB => ReserveGiB*1024;
    internal static ulong ReserveBytes => (ulong)ReserveMiB*1048576;
    internal static void SetReserve(int gib)=>ReserveGiB=Math.Clamp(gib,2,8);
    internal static bool NearMiss(long ramGap,long gpuGap)=>ramGap is >0 and <=256 && gpuGap<=0;
    internal static string Shortfall(long ramGap,long gpuGap){
        var gaps=new List<string>();
        if(ramGap>0)gaps.Add($"{ramGap:N0} MiB RAM");
        if(gpuGap>0)gaps.Add($"{gpuGap:N0} MiB VRAM");
        return gaps.Count==0?"estimate met":"short by "+string.Join(" and ",gaps);
    }
    internal static bool IsGpuMemory(string s)=>Regex.IsMatch(s,@"KV pool|Inkling KV allocation failed:|insufficient free GPU memory|CUDA(?:0)?[^:\r\n]{0,40}out of memory|GPU memory|VRAM (?:allocation|reserve)|not enough VRAM",RegexOptions.IgnoreCase);
    internal static bool IsPoolMismatch(string s)=>s.StartsWith("Inkling KV allocation failed:",StringComparison.Ordinal)||(s.Contains("KV pool",StringComparison.OrdinalIgnoreCase)&&s.Contains("0 MiB are left",StringComparison.OrdinalIgnoreCase));
    internal static bool IsMemory(string s)=>s.StartsWith("Basalt preflight:",StringComparison.Ordinal)||IsGpuMemory(s)||Regex.IsMatch(s,@"RAM (?:low|critical)|insufficient available physical RAM|more available system memory|below the (?:configured|[0-9]+ GiB) (?:running |safety )?reserve|memory guard|out of memory",RegexOptions.IgnoreCase);
    internal static string Short(string s){
        if(s.StartsWith("Basalt preflight:",StringComparison.Ordinal)||s.StartsWith("Inkling KV allocation failed:",StringComparison.Ordinal))return s.Split('\n')[0].Trim();
        if(IsPoolMismatch(s)){
            var match=Regex.Match(s,@"KV pool of ([0-9,]+) MiB",RegexOptions.IgnoreCase);
            string needed=match.Success?match.Groups[1].Value+" MiB":"the requested cache";
            return "Inkling KV allocation failed: "+needed+" required, 0 MiB left after weights and slot buffers. Preflight is an estimate, not proof of fit. Fixed KV is an experiment only when its memory estimate is met. Basalt was released safely.";
        }
        if(IsGpuMemory(s))return "Inkling could not allocate GPU memory for its context/cache. Other GPU applications can reduce available VRAM. Basalt was released safely.";
        if(IsMemory(s))return $"Inkling needs more available system memory. Running RAM reserve: {ReserveGiB} GiB.";
        return "Basalt could not start or complete: "+AdaptiveIntelligence.ClipReason(s.Split('\n')[0].Trim());
    }
    internal static async Task<(long Ram,long Gpu)> AvailableMemory(CancellationToken ct){
        var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
        var ram=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
        return ((long)((ram.Total-ram.Used)/1048576), gpu.TotalMiB-gpu.UsedMiB);
    }
    internal static Task RequireMeasured(string profile,int context,CancellationToken ct,Action<string>? progress=null)=>
        WaitForHeadroom(profile,context,AvailableMemory,TimeSpan.FromSeconds(2),progress,ct);
    internal static async Task WaitForHeadroom(string profile,int context,Func<CancellationToken,Task<(long Ram,long Gpu)>> sample,
        TimeSpan interval,Action<string>? progress,CancellationToken ct){
        int retries=WaitSeconds/2;
        for(int attempt=0;;attempt++){
            ct.ThrowIfCancellationRequested();
            var free=await sample(ct);
            var need=Required(profile,context,free.Gpu);
            if(free.Ram>=need.Ram && free.Gpu>=need.Gpu)return;
            if(attempt>=retries || !NearMiss(need.Ram-free.Ram,need.Gpu-free.Gpu))
                throw new IOException("Basalt preflight: "+Describe(profile,context,free.Ram,free.Gpu)+" No engine started.");
            progress?.Invoke($"Waiting for {need.Ram-free.Ram:N0} MiB of RAM (sample {attempt+1}/{retries+1}).");
            await Task.Delay(interval,ct);
        }
    }
    internal static async Task CheckRetry(){
        const string profile="Fixed KV (experimental)";const int context=16384;const long gpu=14500;
        long required=Required(profile,context,gpu).Ram;
        int reads=0;
        await WaitForHeadroom(profile,context,_=>Task.FromResult((++reads==1?required-12:required,gpu)),TimeSpan.Zero,null,CancellationToken.None);
        if(reads!=2)throw new IOException("Transient RAM shortfall did not recover.");
        reads=0;
        try{
            await WaitForHeadroom(profile,context,_=>{reads++;return Task.FromResult((required-12,gpu));},TimeSpan.Zero,null,CancellationToken.None);
            throw new InvalidOperationException("Persistent RAM shortfall accepted.");
        }catch(IOException) when(reads==5){}
        int saved=WaitSeconds;
        try{
            SetWait(0);reads=0;
            try{
                await WaitForHeadroom(profile,context,_=>{reads++;return Task.FromResult((required-1,gpu));},TimeSpan.Zero,null,CancellationToken.None);
                throw new InvalidOperationException("Disabled wait accepted a shortfall.");
            }catch(IOException) when(reads==1){}
        }finally{SetWait(saved);}
    }
    internal static async Task RequireVision(string profile,int context,CancellationToken ct){
        var ram=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
        var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
        long vram=gpu.TotalMiB-gpu.UsedMiB,free=(long)((ram.Total-ram.Used)/1048576);
        var need=Required(profile,context,vram);
        // Additional conservative experimental vision headroom; original running reserves remain intact.
        if(free<need.Ram+2048||vram<need.Gpu+1536)throw new IOException($"Basalt vision preflight: RAM {free}/{need.Ram+2048} MiB; VRAM {vram}/{need.Gpu+1536} MiB. No engine started.");
    }
    internal static bool Fits(string profile,int context,long freeRam,long freeGpu){
        var need=Required(profile,context,freeGpu);
        return freeRam>=need.Ram&&freeGpu>=need.Gpu;
    }
    internal static string Describe(string profile,int context,long freeRam,long freeGpu){
        var need=Required(profile,context,freeGpu);
        return $"{profile} / {context:N0} context: RAM {freeRam:N0}/{need.Ram:N0} MiB; VRAM {freeGpu:N0}/{need.Gpu:N0} MiB. "+
            (Fits(profile,context,freeRam,freeGpu)?"Estimate met; allocation not guaranteed.":Shortfall(need.Ram-freeRam,need.Gpu-freeGpu))+$". Running RAM reserve {(profile==BasaltPolicy.CpuOffload?Math.Max(4,ReserveGiB):ReserveGiB)} GiB.";
    }
    // Conservative local estimates from the observed 16K single-card launches, not a guarantee.
    internal static (long Ram,long Gpu) Required(string profile,int context,long freeGpu){
        if(profile==BasaltPolicy.CpuOffload){
            if(context!=BasaltPolicy.OffloadContext)throw new IOException(BasaltPolicy.LongerWorkflow);
            var usual=Required("Fixed KV (experimental)",context,freeGpu);
            return (Math.Max(16640+Math.Max(0,ReserveMiB-4096),usual.Ram),usual.Gpu);
        }
        long extra=Math.Max(0,context-16384)/32;
        long gpu=profile is "Low memory" or "Fixed KV (experimental)"?12500:13824;
        long ram=profile is "Low memory" or "Multitasking"?13824:14336;
        if(profile=="Fixed KV (experimental)"){
            // Prior fixed-slot load: ~10.21 GiB card share, 7.41 GiB host weight share,
            // 339 MiB checkpoints. Budget host weights + 4 GiB free + ~1.5 GiB other allocations.
            // Additional GPU shortage is charged to host spill. This is a startup estimate, not guaranteed fit.
            return (9472+ReserveMiB+Math.Max(0,13300-freeGpu)+extra,gpu+extra/2);
        }
        return (ram-4096+ReserveMiB+Math.Max(0,13824-freeGpu)+extra,gpu+extra/2);
    }
}
public sealed partial class MainWindow
{
    string AttemptHistoryPath=>Path.Combine(store.Root,"diagnostics","basalt-attempts.txt");
    string BasaltAttemptHistory(){
        try{return File.Exists(AttemptHistoryPath)?File.ReadAllText(AttemptHistoryPath):"No startup attempts recorded yet.";}
        catch(IOException){return "Startup history is unavailable.";}
        catch(UnauthorizedAccessException){return "Startup history is unavailable.";}
    }
    void RecordBasaltAttempt(string summary){
        try{
            var path=AttemptHistoryPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var prior=File.Exists(path)?File.ReadAllLines(path).TakeLast(11):Enumerable.Empty<string>();
            var line=$"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {BasaltMemoryPolicy.ReserveGiB} GiB reserve | {summary}";
            var rows=prior.Append(line).ToArray();
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllLines(temp,rows);File.Move(temp,path,true);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    void RecordBasaltFailure(Exception e){
        basaltLastFailure=BasaltMemoryPolicy.Short(e.Message);
        if(e.Message.StartsWith("Basalt preflight:",StringComparison.Ordinal))basaltReadiness="startup estimate missed";
        if(BasaltMemoryPolicy.IsMemory(e.Message))basaltRetryAfter=DateTime.UtcNow.AddSeconds(BasaltMemoryPolicy.IsPoolMismatch(e.Message)?300:90);
        try{
            string folder=Path.Combine(store.Root,"diagnostics");Directory.CreateDirectory(folder);
            basaltDiagnosticFile=Path.Combine(folder,"basalt-last-error.txt");
            string detail=AgentDiscussion.Clip(e.ToString(),16000);
            detail=Regex.Replace(detail,@"(?i)(Bearer\s+|api[_-]?key\s*[:=]\s*)[0-9a-f]{32,}","$1[redacted]");
            File.WriteAllText(basaltDiagnosticFile,DateTime.Now.ToString("O")+"\nProfile: "+basaltResourceProfile+" | Context: "+basaltContext+"\n"+detail);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        RecordBasaltAttempt(basaltLastFailure);
        AddActivity("inference",basaltLastFailure);
    }
    async Task RunBasaltFallback(ChatMessage user,ChatMessage reply,string reason,CancellationToken ct){
        StopBasalt(keepSelection:true);
        if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true||nativeServer!=null)throw new IOException("Automatic fallback requires local Ollama, with no competing native server.");
        await ReleaseOllamaForBasalt(ct,s=>AddActivity("inference",s));
        if(ResourceReader.Ram() is {} memory&&(memory.Total-memory.Used)<6144UL*1048576UL)throw new IOException("Not enough free RAM for a safe local fallback (6 GiB minimum).");
        status.Text="Inkling does not fit; selecting a smaller local model…";SetMiniPhase("Automatic local fallback");
        var fits=await FindModelFits(ct);
        var turns=TaskFocus.Select(current,user.Text,out string focus);
        bool repeated=focus.StartsWith("Standalone repeated")||focus.StartsWith("Independent");
        string plan=ChatAnswerChecks.Plan(user.Text),skill=LocalSkillContext(user.Text);
        if(focus.Length>0)AddActivity("inference",focus+": only relevant task context sent; saved history unchanged.");
        // Check the active task and fixed instructions, not the entire history. Ollama.Chat
        // invokes ContextCompaction on this temporary conversation before generation.
        long chars=user.Text.Length+plan.Length+skill.Length+1000;
        var choice=fits.Where(f=>f.Fits&&f.Measured&&f.Context>=4096)
            .Select(f=>new{Fit=f,Context=Math.Min(Math.Min(f.Context,current.ContextTokens),16384)})
            .Where(f=>f.Context>=4096&&chars<=(f.Context-Math.Min(current.OutputTokens,f.Context/3)-1024)*2L)
            .OrderByDescending(f=>f.Fit.Model.Id==LocalModel.Fast.Id)
            .ThenByDescending(f=>f.Fit.Quality??-1).FirstOrDefault();
        if(choice==null)throw new IOException("No benchmarked local model fits available resources and the active request. Free memory or shorten the current request; saved history is unchanged.");
        string id=choice.Fit.Model.Id;int output=Math.Min(current.OutputTokens,choice.Context/3);
        reply.RunModel=id;reply.IntelligenceRoute="Basalt automatic fallback";reply.IntelligenceReason=reason+" Selected fitted local model "+id+"; saved settings unchanged.";
        AddActivity("inference",reply.IntelligenceReason);
        var watch=Stopwatch.StartNew();
        try{
            await ollama.Load(id,ct,choice.Context);runCollector?.ModelLoad(watch.Elapsed.TotalSeconds);
            if(ResourceReader.Ram() is {} ram&&(ram.Total-ram.Used)<4096UL*1048576UL)throw new IOException("Fallback model loaded below the 4 GiB RAM reserve; released safely.");
            watch.Restart();
            var temp=new Conversation{Model=id,ContextTokens=choice.Context,OutputTokens=output,Thinking=false,Sampling=current.Sampling,ContextSummary=current.ContextSummary,
                LocalSkillsContext=skill+"\nFulfill the requested deliverables; include complete code and real tests when requested. Do not claim tests were run.\n"+plan+"\n"+(UniversalAnswerPolicy.RequiresImplementation(user.Text)?CodeRepairSections.Design(user.Text):""),
                Messages=turns.Select(t=>new ChatMessage{Role=t.Role,Text=t.Text,Successful=true}).ToList()};
            if(!repeated&&turns.Sum(t=>(long)t.Text.Length)+current.ContextSummary.Length+plan.Length+skill.Length+1000>(choice.Context-output-1024)*2L)
                AddActivity("inference","Fallback may compact older history in a temporary request. Full chat history and saved limits are unchanged.");
            var buffer=new StringBuilder();GenerationSpeed? speed=null;
            void OnSpeed(GenerationSpeed s){if(s.Finished)speed=s;}
            ollama.Speed+=OnSpeed;
            try{await ollama.Chat(temp,s=>buffer.Append(s),ct,false);}
            finally{ollama.Speed-=OnSpeed;}
            if(temp.BridgeSummary.Length>0)AddActivity("inference","Older context compacted for this fallback request; original visible history retained.");
            if(buffer.Length==0)throw new IOException("Fallback produced no visible answer.");
            reply.Generation=speed;if(speed!=null)UpdateSpeed(speed);
            reply.IntelligenceSteps.Add(new("Local memory fallback",id,output,ollama.LastChatFinishReason??"unknown",watch.Elapsed.TotalSeconds));
            reply.EvidenceNote="Automatic fallback: "+id+" (Inkling memory constraints).";
            string answer=buffer.ToString();
            if(ollama.LastChatFinishReason!="stop"){pendingReplyText.Push(answer);throw new IOException("Fallback reached its output limit or did not finish normally.");}
            if(UniversalAnswerPolicy.RequiresImplementation(user.Text)||ChatAnswerChecks.Blocks(answer).Length>0)
                answer=await ReviewBasaltDraft(user.Text,answer,output,reply,ct,preferences.IntelligentTeams&&preferences.BasaltIndependentReview);
            pendingReplyText.Push(answer);
        }finally{
            loadedModel=null;try{using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));await WritingReliability.ReleaseManaged(ollama,"",8192,true,_=>{},cleanup.Token);}catch{}
        }
    }
}
