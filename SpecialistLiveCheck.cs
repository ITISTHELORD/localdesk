using System.Text;
using System.Text.Json;
namespace LocalDesk;
internal static class SpecialistLiveCheck
{
    internal static async Task Run(string root,string settingsRoot,CancellationToken ct){
        // Isolated fixture only; real settings read without migration or writes.
        var prefs=JsonSerializer.Deserialize<DeskSettings>(File.ReadAllText(Path.Combine(settingsRoot,"settings.json")))??throw new IOException("Settings unavailable.");
        if(prefs.CompatibleServer||!string.IsNullOrEmpty(prefs.ServerOrigin)&&!new Uri(prefs.ServerOrigin).IsLoopback)throw new IOException("Local Ollama settings required.");
        var client=new OllamaClient{MemoryBudget=new(prefs.ModelRamGiB,prefs.ModelVramGiB)};
        if(await ResourceReader.Residents(client.Http,ct) is not {Count:0})throw new IOException("Ollama not idle; no fixture model loaded.");
        if(System.Diagnostics.Process.GetProcessesByName("basalt").Length!=0)throw new IOException("Basalt running; no fixture model loaded.");
        string fixture=Path.Combine(root,"specialist-live-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
        string report=Path.Combine(root,"specialist-validation-live.txt");
        void Log(string text)=>File.AppendAllText(report,DateTime.Now.ToString("HH:mm:ss")+" "+text+Environment.NewLine);
        File.WriteAllText(report,"Synthetic tasks, actual local inference, isolated reports/ratings. No user chats, tools or external sources.\n");
        string[] models=[LocalModel.Gemma.Id,LocalModel.Fast.Id];
        var allowed=models.Select(OllamaClient.RuntimeModel).ToHashSet(StringComparer.OrdinalIgnoreCase);
        async Task<FitChoice> Fit(string model,CancellationToken token){
            var digest=await QualitySuite.Digest(client,model,token)??throw new IOException("Model identity unavailable.");
            var residents=await ResourceReader.Residents(client.Http,token);
            if(residents==null||residents.Any(r=>!allowed.Contains(r.Name)))throw new IOException("Unexpected resident model.");
            var gpu=(await ResourceReader.Gpus(token)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
            var ram=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
            long reclaimed=residents.Sum(r=>r.VramBytes??0);
            var measured=(prefs.Benchmarks.GetValueOrDefault(model)??[]).Where(s=>s.Context>=8192&&s.ModelBytes is >0&&s.ModelVramBytes is >=0&&s.ModelVramBytes<=s.ModelBytes)
                .Where(s=>s.ModelVramBytes!.Value<=Math.Max(0,(gpu.TotalMiB-gpu.UsedMiB-512)*1048576L+reclaimed)&&s.ModelBytes!.Value-s.ModelVramBytes.Value<=Math.Max(0,(long)(ram.Total-ram.Used)-4L*1073741824L)&&client.MemoryBudget.Rejection(new ResidentMemory(model,s.ModelBytes.Value,s.ModelVramBytes,s.Context))==null)
                .OrderByDescending(s=>s.Context).FirstOrDefault()??throw new IOException("No safe measured model fit: "+model);
            return new(LocalModel.FromTag(model),measured.Context,"saved measurement and current telemetry",true,true,false,false,Digest:digest);
        }
        async Task<string> Ask(FitChoice f,string role,string prompt,int output,bool benchmark,CancellationToken token,string? nodeId=null){
            var answer=await SpecialistCoordination.CompleteStage(role,8192,output,prompt,async t=>{
                var current=await Fit(f.Model.Id,t);
                if(current.Digest!=f.Digest)throw new IOException("Fixture model identity changed.");
                await WritingReliability.ReleaseManaged(client,f.Model.Id,8192,false,_=>{},t);
                await SpecialistCoordination.RequireStage(client,f.Model.Id,8192,f.Digest,prefs.WorkflowStartupRamMiB,t);
                await client.Load(f.Model.Id,t,8192);
                return await SpecialistCoordination.GenerateChecked(client,f.Model.Id,f.Digest!,8192,output,prompt,benchmark,t,DynamicAgentPlan.Schema(nodeId??""));
            },s=>Log(role+" | "+f.Model.Id+" | "+s),token);
            return answer.Text;
        }
        try{
            var draft=await Fit(models[0],ct);
            var review=await Fit(models[1],ct);
            Log("Measured-fit models: "+draft.Model.Id+", "+review.Model.Id);
            foreach(string kind in new[]{"Writing","Reasoning"}){
                try{
                    var measured=await TaskSpecialistBenchmark.Run(fixture,draft,kind,(prompt,t)=>Ask(draft,kind,prompt,512,true,t),ct);
                    Log("BENCHMARK "+kind+" "+measured.Passed.Count(x=>x)+"/"+measured.Passed.Length+" | "+measured.Seconds.ToString("F1")+"s; failed: "+string.Join(", ",TaskSpecialistBenchmark.Cases(kind).Zip(measured.Passed).Where(x=>!x.Second).Select(x=>x.First.Id)));
                    if(TaskSpecialistBenchmark.Score(TaskSpecialistBenchmark.Read(fixture),draft,kind,8192,512)!=measured.Passed.Count(x=>x)/(double)measured.Passed.Length)throw new IOException("Live report reload mismatch.");
                }catch(Exception e) when(!ct.IsCancellationRequested){Log("BENCHMARK "+kind+" blocked: "+AdaptiveIntelligence.ClipReason(e.Message));}
            }
            var run=AgentTaskGraph.New("live-fixture","Reason through this task: calculate 17 + 25 and return the result with a short explanation. Do not invent other requirements.",8192,512,draft,review,true,true,true);
            var calls=new List<string>();
            async Task<AgentNodeResult> Stage(AgentTaskRun r,AgentNode node,string prompt,CancellationToken t){
                calls.Add(node.Id);var watch=System.Diagnostics.Stopwatch.StartNew();
                var f=node.Model==draft.Model.Id?draft:review;
                var text=await Ask(f,node.Role,prompt,r.Output,false,t,r.Version==2?node.Id:null);
                return new(node.Id,text,watch.Elapsed.TotalSeconds);
            }
            try{
                await AgentTaskGraph.Execute(fixture,run,async(r,n,p,t)=>{
                    if(r.Results.Length>=2)throw new IOException("Injected interruption before next inference.");
                    return await Stage(r,n,p,t);
                },r=>Log("Checkpoint "+r.Status+" "+r.Results.Length+"/"+r.Nodes.Length),ct);
                throw new IOException("Fixture interruption not triggered.");
            }catch(IOException e) when(e.Message=="Injected interruption before next inference."){}
            var paused=AgentTaskGraph.Read(fixture,"live-fixture").Single();
            if(paused.Status!="Paused"||paused.Results.Length!=2)throw new IOException("Live checkpoint did not retain two completed stages.");
            Log("RECOVERY PASS: injected interruption retained two actual model outputs.");
            var done=await AgentTaskGraph.Execute(fixture,paused,Stage,r=>Log("Checkpoint "+r.Status+" "+r.Results.Length+"/"+r.Nodes.Length),ct);
            if(done.Status!="Complete"||!done.Results.Take(2).SequenceEqual(paused.Results)||calls.Count(x=>x==paused.Results[0].Id)!=1||calls.Count(x=>x==paused.Results[1].Id)!=1)throw new IOException("Live resume replayed completed stages.");
            Log("WORKFLOW COMPLETE "+done.Results.Length+"/"+done.Nodes.Length+"; "+(done.Retried??[]).Length+" automatic retries; final contains 42: "+(done.Results.FirstOrDefault(x=>x.Id=="final")?.Text.Contains("42")==true));
            Log("QUALITY "+DynamicAgentPlan.Quality(done.Results.Single(x=>x.Id=="quality").Text).Replace("\n"," | "));
            // Synthetic test ratings only, never persisted to live user data.
            var rated=AgentTaskGraph.RateBoth(fixture,done,"Helpful","Needs improvement");
            var reloaded=AgentTaskGraph.Read(fixture,"live-fixture").Single();
            if(reloaded.DraftRating!="Helpful"||reloaded.WorkflowRating!="Needs improvement"||AgentFeedback.Preference([reloaded],"live-fixture","Reasoning",8192,512,draft)!=null)throw new IOException("Live feedback reload or sample gate failed.");
            var cleared=AgentTaskGraph.RateBoth(fixture,rated,null,null);
            if(cleared.DraftRating!=null||cleared.WorkflowRating!=null)throw new IOException("Fixture rating clear failed.");
            Log("FEEDBACK PASS: actual completed run rated/reloaded/cleared in isolated fixture; one rating insufficient for ranking.");
        }catch(Exception e){Log("STOPPED: "+AdaptiveIntelligence.ClipReason(e.Message));throw;}
        finally{
            try{using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));var resident=await ResourceReader.Residents(client.Http,cleanup.Token);if(resident!=null&&resident.All(r=>allowed.Contains(r.Name)))await WritingReliability.ReleaseManaged(client,"",8192,true,_=>{},cleanup.Token);}catch(Exception e){Log("Cleanup warning: "+AdaptiveIntelligence.ClipReason(e.Message));}
        }
    }
}
