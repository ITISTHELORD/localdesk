using System.Text.Json;
namespace LocalDesk;
public sealed partial class MainWindow
{
    // Use measured compiler proficiency, not a model name or an unrelated benchmark.
    // The selected chat model and limits are never modified.
    async Task<Conversation> ChooseCodingSpecialist(Conversation chat,ChatMessage user,ChatMessage reply,CancellationToken ct){
        if(!preferences.IntelligentTeams||!preferences.AutomaticModelHandoff)return chat;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(15));
        FitChoice? choice=null;int context=0,output=0;
        try{
            var residents=await ResourceReader.Residents(ollama.Http,limit.Token);
            if(residents==null||residents.Any(r=>r.Name!=OllamaClient.RuntimeModel(chat.Model)))return chat;
            var fits=await FindModelFits(limit.Token,chat.Model);
            var original=fits.FirstOrDefault(f=>f.Model.Id==chat.Model);
            double? Workflow(FitChoice f){
                var route=CodingWorkflow.Choose(user.Text,Math.Min(chat.OutputTokens,f.Context),chat.Messages.Count<=2&&string.IsNullOrWhiteSpace(chat.ContextSummary)&&string.IsNullOrWhiteSpace(chat.BridgeSummary),
                    preferences.CodingWorkflows.GetValueOrDefault(CodingWorkflow.Key(f.Model.Id,CodingWorkflow.Structured)),preferences.CodingWorkflows.GetValueOrDefault(CodingWorkflow.Key(f.Model.Id,CodingWorkflow.Components)),f.Digest);
                return CodingWorkflow.Score(preferences.CodingWorkflows.GetValueOrDefault(CodingWorkflow.Key(f.Model.Id,route)),f.Digest);
            }
            var taskReports=RegressionHistory.Read(store.Root);
            double? TaskScore(FitChoice f)=>Math.Min(f.Context,chat.ContextTokens)>=16384?RegressionHistory.Strength(taskReports,f.Model.Id,f.Digest,user.Text):null;
            double Rank(FitChoice f){
                double benchmark=CodingBenchmark.Score(preferences.CodingBenchmarks.GetValueOrDefault(f.Model.Id),f.Digest)??-1;
                double general=Workflow(f) is double observed&&benchmark>=0?0.65*benchmark+0.35*observed:benchmark;
                return TaskScore(f) is double task?general>=0?0.5*general+0.5*task:task:general;
            }
            double baseline=original!=null?Rank(original):-1;
            var inputs=chat.Messages.Skip(chat.CompactedMessageCount).Sum(m=>(long)m.Text.Length)+chat.ContextSummary.Length+(chat.LocalMemoryContext?.Length??0)+(chat.LocalSkillsContext?.Length??0)+4000;
            choice=fits.Where(f=>f.Fits&&f.Measured&&f.Model.Id!=chat.Model&&f.Context>=8192)
                .Where(f=>CodingBenchmark.Score(preferences.CodingBenchmarks.GetValueOrDefault(f.Model.Id),f.Digest) is double score&&score>=2d/3&&Rank(f)>baseline||TaskScore(f) is double task&&task>=0.8&&Rank(f)>baseline)
                .Where(f=>inputs/2+4096+1024<=Math.Min(f.Context,chat.ContextTokens))
                .OrderByDescending(Rank)
                .ThenByDescending(f=>CodingBenchmark.Current(preferences.CodingBenchmarks.GetValueOrDefault(f.Model.Id),f.Digest))
                .ThenByDescending(f=>CodingBenchmark.Score(preferences.CodingBenchmarks.GetValueOrDefault(f.Model.Id),f.Digest))
                .ThenByDescending(f=>f.Context).FirstOrDefault();
            if(choice==null){AddActivity("review","No higher-scoring measured coding specialist fits the selected task context and memory; keeping "+chat.Model+".");return chat;}
            context=Math.Min(choice.Context,chat.ContextTokens);output=Math.Min(chat.OutputTokens,(int)Math.Min(int.MaxValue,context-inputs/2-1024));
            if(output<4096)return chat;
        }catch(Exception e) when(!ct.IsCancellationRequested){AddActivity("review","Coding specialist selection unavailable: "+AdaptiveIntelligence.ClipReason(e.Message));return chat;}
        // Loading is governed by the real request cancellation token, not the short discovery timeout.
        try{
            var watch=System.Diagnostics.Stopwatch.StartNew();
            SetMiniPhase("Loading measured coding specialist");AddActivity("review","Selected "+choice.Model.Id+" by saved coding compiler/static and task-specific evidence (when sufficient)"+(preferences.CodingBenchmarks.GetValueOrDefault(choice.Model.Id) is {Version:2}?" (older general benchmark is provisional)":"")+". Temporary context "+context+" / output "+output+"; chat settings unchanged.");
            await WritingReliability.ReleaseManaged(ollama,choice.Model.Id,context,false,_=>{},ct);
            await ollama.Load(choice.Model.Id,ct,context);runCollector?.ModelLoad(watch.Elapsed.TotalSeconds);
            if(ResourceReader.Ram() is {} available&&available.Total-available.Used<4096UL*1048576UL)throw new IOException("Coding specialist would exceed the 4 GiB RAM reserve.");
            var view=new Conversation{Id=chat.Id,Title=chat.Title,Model=choice.Model.Id,Mode=chat.Mode,Project=chat.Project,ContextTokens=context,OutputTokens=output,TimeLimitMinutes=chat.TimeLimitMinutes,
                ContextSummary=chat.ContextSummary,BridgeSummary=chat.BridgeSummary,BridgeBoundary=chat.BridgeBoundary,CompactedMessageCount=chat.CompactedMessageCount,
                LocalMemoryContext=chat.LocalMemoryContext,LocalSkillsContext=chat.LocalSkillsContext,Thinking=false,EffortMode=chat.EffortMode,Sampling=chat.Sampling,Messages=chat.Messages.ToList()};
            loadedModel=null;reply.RunModel=choice.Model.Id;return view;
        }catch(Exception e) when(!ct.IsCancellationRequested){
            AddActivity("review","Specialist load failed; restoring selected model: "+AdaptiveIntelligence.ClipReason(e.Message));
            await WritingReliability.ReleaseManaged(ollama,chat.Model,chat.ContextTokens,false,_=>{},ct);
            await ollama.Load(chat.Model,ct,chat.ContextTokens);
            if(ResourceReader.Ram() is {} available&&available.Total-available.Used<4096UL*1048576UL){await WritingReliability.ReleaseManaged(ollama,"",8192,true,_=>{},ct);throw new IOException("Insufficient RAM for safe coding generation.");}
            loadedModel=null;return chat;
        }
    }
}
