namespace LocalDesk;
internal static class SpecialistCoordination
{
    internal static FitChoice? Select(IEnumerable<FitChoice> choices,int context,string? exclude,string? preferred,bool reviewer,Func<FitChoice,double?>? taskScore=null)
        =>choices.Where(f=>f.Fits&&f.Measured&&f.Context>=context&&f.Model.Id!=exclude&&!string.IsNullOrWhiteSpace(f.Digest))
            .OrderByDescending(f=>taskScore?.Invoke(f)??.5)
            .ThenByDescending(f=>f.Model.Id==preferred)
            .ThenByDescending(f=>reviewer?(f.FixtureReview??.5):(f.Quality??.5))
            .ThenByDescending(f=>f.Quality??.5).ThenByDescending(f=>f.Context)
            .ThenBy(f=>f.Model.Id,StringComparer.Ordinal).FirstOrDefault();

    // Never pass incomplete/truncated output to another agent as completed evidence.
    internal static async Task<IntelligenceAnswer> CompleteStage(string role,int context,int budget,string prompt,
        Func<CancellationToken,Task<IntelligenceAnswer>> ask,Action<string> outcome,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(budget<1||context-budget<1024||prompt.Length>(context-budget-1024)*2L)
            throw new IOException(role+": evidence exceeds the selected context; no request sent.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try{
            var answer=await ask(limit.Token);
            ct.ThrowIfCancellationRequested();limit.Token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(answer.Text)){outcome("empty");throw new AgentOutputFailure(role+" returned no visible answer.");}
            if(answer.FinishReason!="stop"){outcome("incomplete: "+(answer.FinishReason??"unknown finish"));if(answer.FinishReason=="length")throw new AgentOutputFailure(role+" reached its output limit.");throw new IOException(role+" did not return a confirmed complete answer.");}
            outcome("completed");return answer;
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){outcome("stage timeout");throw new IOException(role+" exceeded its stage timeout; downstream agents were not started.");}
    }

    internal static async Task RequireStage(OllamaClient client,string model,int context,string? digest,int startup,CancellationToken ct)
    {
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true)throw new IOException("Specialist coordination requires local Ollama.");
        var live=await ResourceReader.Residents(client.Http,ct);
        if(live==null||live.Any(r=>!string.Equals(r.Name,OllamaClient.RuntimeModel(model),StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Another model is resident. Release it explicitly before starting this stage.");
        if(live.Count==0||live[0].Context!=context)WorkflowRam.Require(startup,4,"Specialist stage");
        if(digest!=null&&await QualitySuite.Digest(client,model,ct)!=digest)throw new IOException("Specialist model identity changed.");
    }

    // Shared actual generation path: validate resident allocation and reserve before and after each text stage.
    internal static async Task<IntelligenceAnswer> GenerateChecked(OllamaClient client,string model,string digest,int context,int output,string prompt,bool benchmark,CancellationToken ct,System.Text.Json.Nodes.JsonObject? schema=null){
        async Task Guard(){
            ct.ThrowIfCancellationRequested();
            var resident=await ResourceReader.Residents(client.Http,ct);
            if(resident==null||resident.Count!=1||!string.Equals(resident[0].Name,OllamaClient.RuntimeModel(model),StringComparison.OrdinalIgnoreCase)||resident[0].Context!=context)throw new IOException("Unexpected model residency or context.");
            await client.EnforceMemoryBudget(model,ct);
            if(ResourceReader.Ram() is not {} ram||ram.Total-ram.Used<4UL*1073741824)throw new IOException("Specialist running RAM reserve not met.");
            if(await QualitySuite.Digest(client,model,ct)!=digest)throw new IOException("Specialist model identity changed.");
        }
        await Guard();
        var text=new System.Text.StringBuilder();
        await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=output,Thinking=false,Sampling=SamplingProfile.Preset(benchmark?"Deterministic":"Precise / coding"),Messages=[new(){Text=prompt}]},x=>text.Append(x),ct,false,responseSchema:schema);
        await Guard();
        return new IntelligenceAnswer(text.ToString(),client.LastChatFinishReason);
    }

    internal static async Task Check(CancellationToken ct)
    {
        AgentFeedback.Check();BasaltStageProvider.Check();await TaskSpecialistBenchmark.Check(ct);DynamicAgentPlan.Check();await AgentTaskGraph.Check(ct);
        var weak=new FitChoice(LocalModel.Fast,4096,"estimated",true,false,false,false,.99,"weak");
        var good=new FitChoice(LocalModel.Gemma,8192,"measured",true,true,false,false,.7,"good",FixtureReview:.9);
        var bad=new FitChoice(LocalModel.Large,16384,"no fit",false,true,false,false,1,"bad",FixtureReview:1);
        if(Select([weak,good,bad],8192,null,weak.Model.Id,true)!=good||Select([good],8192,good.Model.Id,null,true)!=null)
            throw new IOException("Measured delegation fixture.");
        int calls=0;string status="";
        async Task Reject(string? finish,string text){
            bool rejected=false;try{await CompleteStage("Review",8192,512,"task",_=>{calls++;return Task.FromResult(new IntelligenceAnswer(text,finish));},s=>status=s,ct);}
            catch(IOException){rejected=true;}
            if(!rejected)throw new IOException("Incomplete specialist output accepted.");
        }
        await Reject("length","partial");await Reject(null,"unknown");await Reject("stop","");
        if(calls!=3||status!="empty")throw new IOException("Stage outcome fixture.");
        using var cancel=new CancellationTokenSource();
        bool cancelled=false;try{await CompleteStage("Review",8192,512,"task",_=>{cancel.Cancel();return Task.FromResult(new IntelligenceAnswer("answer","stop"));},_=>{},cancel.Token);}
        catch(OperationCanceledException){cancelled=true;}
        if(!cancelled)throw new IOException("Cancelled specialist output accepted.");
    }
}
