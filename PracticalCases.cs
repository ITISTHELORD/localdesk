using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls.ApplicationLifetimes;

namespace LocalDesk;

internal static class PracticalCases
{
    internal sealed record Case(string Name,string Prompt,string Answer,string Source,bool Prose=false);
    internal sealed record Result(string Task,bool Answer,bool Citation,double Seconds,double? TokensPerSecond,WritingCriteria? Writing=null,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? UntrustedSyntheticProse=null);
    internal sealed record Run(string Requested,string? Responded,string? Digest,double? LoadSeconds,List<Result> Cases,string? Error);
    internal sealed record WritingCriteria(int WordCount,bool Length,bool SingleParagraph,bool RequiredWords){
        public bool Passed => Length && SingleParagraph && RequiredWords;
    }
    internal const int Version=2, Context=16384, Output=512;
    internal static Case[] Create(){
        const string suffix="\nReturn JSON with answer and source. Copy the source label exactly. Output only the requested value in answer.";
        return [
            new("Extension audit","Review this extension evidence. [SCAN] ShopTo: 26 of 28 missing pages; no permanent removal confirmed. [CODE] Cooldown handling exists. [TEST] Historical backup tests passed. Which retailer needs missing-page verification?"+suffix,"ShopTo","SCAN"),
            new("Chapter reading","[Ch1] Mara expects Jon to take the key. [Ch3] Jon hands the key to Nell. [Ch6] Nell gives the key to Eva before leaving. Who holds the key at the end?"+suffix,"Eva","Ch6"),
            new("Code review","[queue.cs:12] if (count <= capacity) Add(item); [queue.cs:20] count++; The collection must reject new items once count equals capacity. Which comparison operator belongs on the admission check?"+suffix,"<","queue.cs:12"),
            new("Constrained writing","[BRIEF] A library closed early after a power outage. Write one friendly paragraph of 35 to 55 words, using the words library, outage, and tomorrow. No headings or lists. Return JSON with answer (the full paragraph) and source (copy BRIEF exactly).","","BRIEF",true)];
    }
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"string"},"source":{"type":"string"}},"required":["answer","source"],"additionalProperties":false}""")!.AsObject();
    internal static Result Grade(Case task,IntelligenceAnswer response,double seconds,double? rate){
        string? answer=null,source=null;
        if(response.FinishReason=="stop")try{
            using var doc=JsonDocument.Parse(DynamicAgentPlan.JsonBody(response.Text));
            var obj=doc.RootElement;
            if(obj.ValueKind==JsonValueKind.Object){
                if(obj.TryGetProperty("answer",out var a)&&a.ValueKind==JsonValueKind.String)answer=a.GetString()?.Trim();
                if(obj.TryGetProperty("source",out var s)&&s.ValueKind==JsonValueKind.String)source=s.GetString()?.Trim();
            }
        }catch(Exception e) when(e is JsonException or AgentOutputFailure){}
        var writing=task.Prose?GradeWriting(answer):null;
        return new(task.Name,writing?.Passed??string.Equals(answer,task.Answer,StringComparison.OrdinalIgnoreCase),source==task.Source,seconds,rate,writing,task.Prose?SyntheticSample(answer):null);
    }
    // Synthetic test output only. Treat as untrusted data; absent for all other cases.
    internal static string? SyntheticSample(string? prose){
        if(string.IsNullOrEmpty(prose))return null;
        const int cap=1000;
        if(prose.Length<=cap)return prose;
        return prose[..(char.IsHighSurrogate(prose[cap-1])?cap-1:cap)];
    }
    internal static WritingCriteria GradeWriting(string? prose){
        if(string.IsNullOrWhiteSpace(prose))return new(0,false,false,false);
        var words=Regex.Matches(prose,@"[\p{L}\p{N}]+(?:['\u2019-][\p{L}\p{N}]+)*")
            .Select(m=>m.Value).ToArray();
        // One non-list line; bold/Markdown heading markers and bare labels are not prose.
        bool oneLine=!Regex.IsMatch(prose,@"[\r\n\u0085\u2028\u2029]|^\s*(?:[#>*_+-]|\d+[.)]\s|[\p{L}\p{N} ]+:\s)");
        var unique=words.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(words.Length,words.Length is >=35 and <=55,oneLine,
            unique.Contains("library")&&unique.Contains("outage")&&unique.Contains("tomorrow"));
    }
    internal static string Summary(Run r){
        var rates=r.Cases.Where(c=>c.TokensPerSecond>0).Select(c=>c.TokensPerSecond!.Value).ToArray();
        string timing=rates.Length>0?$", {rates.Average():F1} tok/s":"";
        var scores=string.Join(", ",r.Cases.Select(c=>c.Writing is {} w
            ? $"{c.Task} constraints {(w.Passed?"pass":"fail")} (word count {w.WordCount}, paragraph {(w.SingleParagraph?"pass":"fail")}, required words {(w.RequiredWords?"pass":"fail")}), citation {(c.Citation?"pass":"fail")}"
            : $"{c.Task} {(c.Answer?1:0)+(c.Citation?1:0)}/2"));
        return $"{r.Requested} | {(r.Responded==null?"no response":scores)}"+(r.LoadSeconds is double load?$" | load {load:F1}s":"")+timing+(r.Error==null?"":" | "+r.Error);
    }
}

public sealed partial class MainWindow
{
    async Task<List<PracticalCases.Run>> ComparePracticalModels(string basaltPath,string reportFolder,Action<string> progress,CancellationToken ct){
        if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true||nativeServer!=null||basaltEngine!=null)
            throw new IOException("Comparison needs an idle local inference backend.");
        Directory.CreateDirectory(reportFolder);
        var path=Path.Combine(reportFolder,Guid.NewGuid().ToString("N")+".json");
        var runs=new List<PracticalCases.Run>();
        foreach(string modelId in new[]{BasaltEngine.Alias,LocalModel.Gemma.Id,LocalModel.Fast.Id}){
            ct.ThrowIfCancellationRequested();
            string? digest=null,responded=null,error=null;
            double? load=null,rate=null;bool loadAttempted=false;
            var rows=new List<PracticalCases.Result>();
            void Speed(GenerationSpeed s){if(s.Finished&&!s.Estimated&&s.TokensPerSecond>0)rate=s.TokensPerSecond;}
            bool basalt=modelId==BasaltEngine.Alias;
            using var provider=new BasaltStageProvider(basaltPath,basaltResourceProfile,ollama);
            try{
                if(await ResourceReader.Residents(ollama.Http,ct) is not {Count:0}||Process.GetProcessesByName("basalt").Length!=0)
                    throw new IOException("Another model is active or residency is unknown.");
                if(basalt){
                    digest=BasaltEngine.WorkflowDigest;
                    if(!BasaltStageProvider.Installed(basaltPath))throw new IOException("Basalt runtime or model pack unavailable.");
                    var free=await BasaltMemoryPolicy.AvailableMemory(ct);
                    if(basaltResourceProfile==BasaltPolicy.CpuOffload)throw new IOException(BasaltPolicy.LongerWorkflow); var profile=BasaltPolicy.StartupProfile(basaltResourceProfile,free.Ram,free.Gpu,PracticalCases.Context);
                    if(!BasaltMemoryPolicy.Fits(profile,PracticalCases.Context,free.Ram,free.Gpu))
                        throw new IOException(BasaltMemoryPolicy.Describe(profile,PracticalCases.Context,free.Ram,free.Gpu));
                    if(await provider.CheckCandidate(ct)==null)throw new IOException("Basalt residency or headroom changed before launch.");
                }else{
                    var fit=(await FindModelFits(ct,modelId)).FirstOrDefault(f=>f.Model.Id==modelId&&f.Measured&&f.Fits&&f.Context>=PracticalCases.Context);
                    digest=fit?.Digest;
                    if(string.IsNullOrEmpty(digest))throw new IOException("No measured 16K fit for this installed model.");
                    await SpecialistCoordination.RequireStage(ollama,modelId,PracticalCases.Context,digest,preferences.WorkflowStartupRamMiB,ct);
                    var timer=Stopwatch.StartNew();loadAttempted=true;
                    await ollama.Load(modelId,ct,PracticalCases.Context);
                    await ollama.EnforceMemoryBudget(modelId,ct);
                    load=timer.Elapsed.TotalSeconds;
                }
                ollama.Speed+=Speed;
                foreach(var test in PracticalCases.Create()){
                    progress(modelId+" — "+test.Name);rate=null;var timer=Stopwatch.StartNew();
                    var reply=basalt?await provider.Generate(digest!,PracticalCases.Context,PracticalCases.Output,test.Prompt,PracticalCases.Schema(),true,progress,ct,Speed):
                        await SpecialistCoordination.GenerateChecked(ollama,modelId,digest!,PracticalCases.Context,PracticalCases.Output,test.Prompt,true,ct,PracticalCases.Schema());
                    responded=modelId;if(basalt)load=provider.LoadSeconds;
                    rows.Add(PracticalCases.Grade(test,reply,timer.Elapsed.TotalSeconds,rate));
                }
            }catch(Exception e) when(!ct.IsCancellationRequested){error=AdaptiveIntelligence.ClipReason(e.Message);}
            finally{
                ollama.Speed-=Speed;
                if(loadAttempted){
                    using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    string alias=OllamaClient.RuntimeModel(modelId);
                    if(await ResourceReader.Residents(ollama.Http,cleanup.Token) is {} resident && resident.Any(r=>r.Name.Equals(alias,StringComparison.OrdinalIgnoreCase))){
                        using var released=await ollama.Post("/api/generate",new{model=alias,keep_alive=0},cleanup.Token);
                        await OllamaClient.Check(released,cleanup.Token);
                        for(int i=0;i<20;i++){
                            if(await ResourceReader.Residents(ollama.Http,cleanup.Token) is {Count:0})break;
                            await Task.Delay(250,cleanup.Token);
                        }
                    }
                }
            }
            runs.Add(new(modelId,responded,digest,load,rows,error));
            string temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(new{Version=PracticalCases.Version,Context=PracticalCases.Context,Output=PracticalCases.Output,Runs=runs}));File.Move(temp,path,true);
            progress(string.Join("\n",runs.Select(PracticalCases.Summary)));
        }
        return runs;
    }
    internal static MainWindow PracticalLive(string directory,string settingsRoot,string basaltPath,IClassicDesktopStyleApplicationLifetime app){
        var original=DeskSettings.Load(settingsRoot);
        string root=Path.Combine(directory,"isolated-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        new DeskSettings{Benchmarks=original.Benchmarks,QualityBenchmarks=original.QualityBenchmarks,ModelRamGiB=original.ModelRamGiB,ModelVramGiB=original.ModelVramGiB,
            WorkflowStartupRamMiB=original.WorkflowStartupRamMiB,BasaltResourcePolicy=original.BasaltResourcePolicy,LoadModelAtStartup=false,WorkingFolder=root}.Save(root);
        BasaltMemoryPolicy.SetReserve(original.BasaltRamReserveGiB);BasaltMemoryPolicy.SetWait(original.BasaltWaitSeconds);
        var window=new MainWindow(true,new OllamaClient(),new ChatStore(root)){ShowInTaskbar=false};
        window.Opened+=async(_,_)=>{
            try{using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));await window.ComparePracticalModels(basaltPath,directory,_=>{},timeout.Token);app.Shutdown(0);}
            catch(Exception e){File.WriteAllText(Path.Combine(directory,"comparison-error.txt"),e.Message);app.Shutdown(1);}
        };
        return window;
    }
}
