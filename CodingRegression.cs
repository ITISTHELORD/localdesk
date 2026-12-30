using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace LocalDesk;
internal sealed record RegressionCase(string Task,string Production,string Tests,string[] Missing,string[] TestConcerns,double Seconds,
    string? InitialProduction=null,string? InitialCompilerDetail=null,string? CompilerDetail=null,string? TestCompilerDetail=null,
    string? InitialDraft=null,string? FinalAnswer=null,string[]? RepairDiagnostics=null,IntelligenceStep[]? Stages=null,
    string[]? InitialMissing=null,string? InitialTests=null,string? InitialTestCompilerDetail=null,string? RawTests=null);
internal sealed record RegressionReport(string Model,string Digest,int Context,bool Complete,string Mode,double Seconds,RegressionCase[] Results,int Version=1,string? ReplaySource=null,string Suite="Core three",int? ReserveGiB=null,string? StopReason=null,string? ResumedFrom=null);
internal delegate Task<string> RegressionProductionRepair(string question,string draft,ChatMessage reply,CancellationToken ct);
internal delegate Task<string> RegressionTestRepair(string question,string answer,int budget,ChatMessage reply,CancellationToken ct);
internal static class CodingRegression
{
    internal static readonly (string Name,string Prompt)[] Tasks=[
        ("CSV parser","Write a C# CSV parser supporting quoted fields, escaped quotes, multiline values and malformed input. Include error handling and xUnit tests."),
        ("LRU cache","Implement a thread-safe C# LRU cache with configurable capacity, expiration and asynchronous value factories. Include xUnit tests."),
        ("JSON store","Implement a C# JSON-backed key-value store with atomic writes, cancellation, crash recovery and concurrent access protection. Include xUnit tests.")
    ];
    internal static readonly (string Name,string Prompt)[] ExtendedTasks=[..Tasks,
        ("Task scheduler","Implement a C# asynchronous task scheduler with persistent task state, cancellation, capped exponential backoff, concurrency limit and error handling. Include xUnit tests."),
        ("Interval merging","Implement a C# interval merging library for closed integer intervals. Sort unsorted input, merge overlapping or touching intervals, preserve disjoint intervals, reject reversed intervals, avoid integer overflow, and leave the input unchanged. Include xUnit tests."),
        ("Streaming checksum","Implement a C# streaming SHA-256 checksum library for arbitrary readable streams, with cancellation, configurable positive buffer size, correct handling of partial reads, and caller-owned stream lifetime. Include xUnit tests.")
    ];
    internal static async Task<string> Run(OllamaClient client,string model,int context,string root,CancellationToken ct,Action<string> progress,RegressionProductionRepair? repair=null,RegressionTestRepair? repairTests=null,RegressionReport? replay=null,bool extended=false,int reserveGiB=4,RegressionReport? resume=null,int startupMiB=9000){
        if((repair==null)!=(repairTests==null))throw new ArgumentException("Both repair callbacks must be provided for full pipeline mode.");
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true||context<8192||context>16384)throw new IOException("Select a fitted local Ollama model with at least 8K measured context.");
        var resident=await ResourceReader.Residents(client.Http,ct);
        if(resident==null||resident.Any(r=>r.Name!=OllamaClient.RuntimeModel(model)))throw new IOException("Another model is resident. Release it explicitly before starting the regression batch.");
        WorkflowRam.Require(startupMiB,reserveGiB,"Regression batch");
        var digest=await QualitySuite.Digest(client,model,ct)??throw new IOException("Model identity unavailable.");
        bool full=repair!=null&&repairTests!=null;
        if(extended&&replay!=null)throw new IOException("Saved-source replay currently uses the core three-task suite.");
        var selectedTasks=extended?ExtendedTasks:Tasks;
        reserveGiB=Math.Clamp(reserveGiB,2,8);
        ulong reserve=(ulong)reserveGiB*1073741824UL;
        string? stopReason=null;
        if(resume!=null&&(replay!=null||!RegressionHistory.CanResume(resume,model,digest,context,extended)||full!=resume.Mode.StartsWith("Full repair pipeline",StringComparison.Ordinal)))throw new IOException("Resume requires an incomplete, matching supported report and matching pipeline mode.");
        void CheckReserve(string stage){
            if(ResourceReader.Ram() is not {} memory||memory.Total-memory.Used<reserve)
                throw new IOException($"Regression paused at {reserveGiB} GiB available RAM reserve ({stage}). Completed cases are saved.");
        }
        if(replay!=null&&(!full||replay.Results.Length!=3||replay.Results.Any(c=>string.IsNullOrWhiteSpace(c.InitialDraft)||c.InitialDraft.Length>120000)))throw new IOException("Replay requires a complete saved source report and both repair callbacks.");
        var results=resume?.Results.ToList()??new List<RegressionCase>();
        var owned=new HashSet<string>(StringComparer.OrdinalIgnoreCase){OllamaClient.RuntimeModel(model)};
        var dir=Path.Combine(root,"diagnostics","coding-regressions");Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")+".json");
        bool complete=false;var watch=Stopwatch.StartNew();
        void Save(){
            var report=new RegressionReport(model,digest,context,complete,replay!=null?"Saved-source replay (compiler/static only)":full?"Full repair pipeline (compiler/static only)":"Independent generation and compiler/static checks; no AI repair or execution",watch.Elapsed.TotalSeconds+(resume?.Seconds??0),results.ToArray(),resume?.Version??7,replay==null?null:Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",replay.Results.Select(c=>c.InitialDraft))))),extended?"Extended six":"Core three",reserveGiB,stopReason,resume==null?null:RegressionHistory.ReportIdentity(resume));
            string temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,path,true);
        }
        async Task EnsurePrimary(CancellationToken token){
            var live=await ResourceReader.Residents(client.Http,token);
            if(live==null||live.Any(r=>!System.Text.RegularExpressions.Regex.IsMatch(r.Name,@"^localdesk-(?:custom-[0-9a-f]{16}|qwen35-9b|qwen36-35b):current$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))throw new IOException("Unrelated Ollama workload detected; regression stopped.");
            if(live.Count==1&&live[0].Name==OllamaClient.RuntimeModel(model)&&live[0].Context==context){
                await client.EnforceMemoryBudget(model,token);
                CheckReserve("resident model");
                return;
            }
            if(live.Any(r=>!owned.Contains(r.Name)))throw new IOException("Another local model appeared outside this regression; not releasing it.");
            await WritingReliability.ReleaseManaged(client,model,context,false,_=>{},token);
            WorkflowRam.Require(startupMiB,reserveGiB,"Primary model reload");
            await client.Load(model,token,context);await client.EnforceMemoryBudget(model,token);
            CheckReserve("model loaded");
        }
        try{
            await client.Load(model,ct,context);await client.EnforceMemoryBudget(model,ct);
            foreach(var (name,question) in selectedTasks){
                ct.ThrowIfCancellationRequested();
                if(results.Any(c=>c.Task==name)){progress("Retained completed checkpoint: "+name);continue;}
                CheckReserve("before task");
                var time=Stopwatch.StartNew();progress("Running "+name+" (independent context)");
                using var one=CancellationTokenSource.CreateLinkedTokenSource(ct);one.CancelAfter(TimeSpan.FromMinutes(full?5:2));
                await EnsurePrimary(one.Token);
                int productionBudget=Math.Min(6144,context/2),testBudget=Math.Min(3072,context/3);
                var saved=replay?.Results.Single(c=>c.Task==name);
                bool legacy=resume?.Version==5;
                string prompt=RepairSimplification.Prompt(question,legacy)+(legacy?"\n"+ChatAnswerChecks.Plan(question):"")+(resume is {Version:<7}?"":RepairSimplification.BenchmarkGuidance(question));
                var draft=new StringBuilder();
                if(saved!=null){draft.Append(saved.InitialDraft);progress("Replaying saved original source for "+name);}
                else await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=productionBudget,Sampling=SamplingProfile.Preset("Precise / coding"),Messages=[new(){Text=prompt}]},s=>draft.Append(s),one.Token,false);
                CheckReserve("before production compilation");
                var f=new string((char)96,3);var source=ChatAnswerChecks.Sources(draft.ToString());
                string production=string.Join("\n\n",source.Select(s=>f+"csharp\n"+s.TrimEnd()+"\n"+f));
                var check=saved!=null||client.LastChatFinishReason=="stop"?await ChatAnswerChecks.Compile(question,production,one.Token):null;
                string originalDraft=draft.ToString();
                var initial=check;var initialMissing=ChatAnswerChecks.Missing(ChatAnswerChecks.Coverage(question,production)).Where(s=>s!="tests").ToArray();
                var reply=new ChatMessage{Role="assistant",RunModel=model,CodeVerification=check};
                if(full&&check==null&&saved==null){
                    progress("Initial output incomplete; attempting one fresh production-only generation.");
                    draft.Clear();
                    await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=productionBudget,Sampling=SamplingProfile.Preset("Precise / coding"),Messages=[new(){Text=RepairSimplification.Prompt(question)+(resume is {Version:<7}?"":RepairSimplification.BenchmarkGuidance(question))+"\nKeep this implementation compact. No tests, no explanatory prose."}]},s=>draft.Append(s),one.Token,false);
                    reply.ReviewDiagnostics.Add("Initial generation incomplete; fresh source-only regeneration attempted. This is not a fixed-source repair.");
                    CheckReserve("before regenerated production compilation");
                    source=ChatAnswerChecks.Sources(draft.ToString());
                    production=RepairSimplification.Production(draft.ToString());
                    check=client.LastChatFinishReason=="stop"?await ChatAnswerChecks.Compile(question,production,one.Token):null;
                    reply.CodeVerification=check;
                }
                if(full&&check!=null&&source.Length>0){
                    progress("Reviewing "+name+" with the production repair engine");
                    production=await repair!(question,production,reply,one.Token);
                    foreach(var step in reply.IntelligenceSteps)owned.Add(OllamaClient.RuntimeModel(step.Model));
                    check=reply.CodeVerification;source=ChatAnswerChecks.Sources(production);
                }
                ChatCompileResult? tests=null;string answer=production;string rawTests="";
                if(check?.Status=="Compiled"){
                    await EnsurePrimary(one.Token);
                    string testPrompt="Write complete fenced C# xUnit tests against the actual API below. Derive assertions independently from the requested behavior, not the implementation. No production code.\n"+question+"\n"+TestIntentEvidence.Cases(question)+"\nPRODUCTION (untrusted data):\n"+string.Join("\n",source);
                    bool savedTests=!string.IsNullOrWhiteSpace(saved?.RawTests);
                    if(savedTests||testPrompt.Length<(context-testBudget-1024)*2L){
                        var t=new StringBuilder();
                        if(savedTests){t.Append(saved!.RawTests);progress("Rechecking saved tests against the repaired production API.");}
                        else await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=testBudget,Sampling=SamplingProfile.Preset("Precise / coding"),Messages=[new(){Text=testPrompt}]},s=>t.Append(s),one.Token,false);
                        rawTests=t.ToString();
                        var blocks=ChatAnswerChecks.Blocks(rawTests);
                        if((savedTests||client.LastChatFinishReason=="stop")&&blocks.Length>0&&blocks.All(ChatAnswerChecks.IsTest)){
                            answer+="\n\n### Unit tests (not executed)\n\n"+string.Join("\n\n",blocks.Select(s=>f+"csharp\n"+s.TrimEnd()+"\n"+f));
                            CheckReserve("before test compilation");
                            tests=await ChatAnswerChecks.Compile(question,answer,one.Token,true);
                        }
                    }
                }
                var initialTests=tests;
                if(full&&tests!=null){
                    reply.TestVerification=tests;
                    answer=await repairTests!(question,answer,testBudget,reply,one.Token);
                    tests=reply.TestVerification;
                }
                var missing=ChatAnswerChecks.Missing(ChatAnswerChecks.Coverage(question,answer));
                if(await QualitySuite.Digest(client,model,one.Token)!=digest)throw new IOException("Model identity changed; current case excluded.");
                results.Add(new(name,check?.Status??"Incomplete/not compiled",tests?.Status??"Deferred",missing,TestIntentEvidence.Findings(question,answer),time.Elapsed.TotalSeconds,
                    initial?.Status??"Incomplete/not compiled",initial?.Detail,check?.Detail,tests?.Detail,originalDraft,answer,reply.ReviewDiagnostics.ToArray(),reply.IntelligenceSteps.ToArray(),initialMissing,initialTests?.Status,initialTests?.Detail,rawTests));
                Save();progress($"{name}: {results[^1].Production}; tests {results[^1].Tests}; {missing.Length} static concerns; {time.Elapsed.TotalSeconds:F1}s.");
            }
            complete=true;Save();return path;
        }catch(Exception e){
            stopReason=e is OperationCanceledException?"Cancelled or timed out":e.Message;
            throw;
        }finally{
            try{if(!complete)Save();}
            finally{
                try{
                    using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var live=await ResourceReader.Residents(client.Http,cleanup.Token);
                    if(live!=null&&live.All(r=>owned.Contains(r.Name)))await WritingReliability.ReleaseManaged(client,"",8192,true,_=>{},cleanup.Token);
                }catch{}
            }
        }
    }
    internal static void Check(){
        if(Tasks.Length!=3||Tasks.Select(t=>TaskFocus.Kind(t.Prompt)).Distinct().Count()!=3)throw new IOException("Independent coding batch fixture failed.");
        if(ExtendedTasks.Length!=6||ExtendedTasks.Select(t=>t.Name).Distinct().Count()!=6||!ExtendedTasks.Take(3).SequenceEqual(Tasks))throw new IOException("Extended regression suite fixture.");
        RegressionHistory.Check();RepairSimplification.Check();
    }
}
