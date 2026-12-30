namespace LocalDesk;
internal static class AgentFeedback
{
    internal static bool Valid(string? s)=>s is null or "Helpful" or "Needs improvement";
    internal static double? Preference(IEnumerable<AgentTaskRun> runs,string scope,string kind,int context,int output,FitChoice f,FitChoice? draft=null){
        if(string.IsNullOrWhiteSpace(f.Digest))return null;
        var ratings=runs.Where(r=>r.Status=="Complete"&&string.Equals(r.Scope,scope,StringComparison.OrdinalIgnoreCase)&&r.Kind==kind&&r.Context==context&&r.Output==output)
            .Where(r=>draft==null?r.DraftRating!=null&&Matches(r,"draft",f):r.WorkflowRating!=null&&Matches(r,"draft",draft)&&Matches(r,"review",f))
            .OrderByDescending(r=>r.UpdatedUtc).DistinctBy(r=>string.Join(" ",r.Goal.ToLowerInvariant().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))).Take(20)
            .Select(r=>draft==null?r.DraftRating:r.WorkflowRating).ToArray();
        if(ratings.Length<3)return null;
        return (ratings.Count(r=>r=="Helpful")+2d)/(ratings.Length+4d);
    }
    static bool Matches(AgentTaskRun r,string id,FitChoice f)=>r.Nodes.Any(n=>n.Id==id&&n.Model==f.Model.Id&&n.Digest==f.Digest);
    // Small preference signal; ratings are not correctness or benchmark measurements.
    internal static double? Blend(double? benchmark,double? preference)=>preference is double p?Math.Clamp((benchmark??.5)+.10*(p-.5),0,1):benchmark;
    internal static string[] History(IEnumerable<AgentTaskRun> runs)=>runs.Where(r=>r.Status=="Complete").Take(30).Select(r=>{
        string quality="No model evaluation";
        var q=r.Results.FirstOrDefault(x=>x.Id=="quality");
        if(q!=null)quality=DynamicAgentPlan.Quality(q.Text);
        return $"{r.UpdatedUtc.ToLocalTime():g} | {r.Kind} | {r.Results.Length} stages | {AgentDiscussion.Clip(r.Goal,80)}\nDraft feedback: {r.DraftRating??"Not rated"} | Team feedback: {r.WorkflowRating??"Not rated"}\n"+quality;
    }).ToArray();
    internal static void Check(){
        var a=new FitChoice(LocalModel.Fast,8192,"fixture",true,true,false,false,.8,"a");
        var b=new FitChoice(LocalModel.Gemma,8192,"fixture",true,true,false,false,.8,"b");
        AgentTaskRun Make(string goal)=>AgentTaskGraph.New("scope",goal,8192,512,a,b,true,false);
        AgentTaskRun Complete(AgentTaskRun r)=>r with{Status="Complete",Results=r.Nodes.Select(n=>new AgentNodeResult(n.Id,"fixture result",1)).ToArray(),DraftRating="Helpful",WorkflowRating="Needs improvement"};
        var runs=new[]{Complete(Make("Write a story A")),Complete(Make("Write a story B")),Complete(Make("Write a story C"))};
        if(Preference(runs,"scope","Writing",8192,512,a) is not >.5||Preference(runs,"scope","Writing",8192,512,b,a) is not <.5||
           Preference(runs,"other","Writing",8192,512,a)!=null||Preference(runs,"scope","Writing",8192,512,a with{Digest="changed"})!=null||
           Preference([runs[0],runs[0],runs[0]],"scope","Writing",8192,512,a)!=null||Preference(runs,"scope","Writing",8192,1024,a)!=null)throw new IOException("Feedback isolation fixture.");
        var dir=Path.Combine(Path.GetTempPath(),"LocalDesk-feedback-"+Guid.NewGuid().ToString("N"));
        try{
            var r=runs[0] with{DraftRating=null,WorkflowRating=null};
            AgentTaskGraph.Save(dir,r);var rated=AgentTaskGraph.Rate(dir,r,true,"Helpful");
            if(AgentTaskGraph.Read(dir,"scope").Single().DraftRating!="Helpful")throw new IOException("Persisted rating fixture.");
            var cleared=AgentTaskGraph.Rate(dir,rated,true,null);
            if(cleared.DraftRating!=null||AgentTaskGraph.Read(dir,"scope").Single().DraftRating!=null)throw new IOException("Feedback removal fixture.");
            bool stale=false;try{AgentTaskGraph.Rate(dir,rated,false,"Helpful");}catch(IOException){stale=true;}
            if(!stale)throw new IOException("Stale rating accepted.");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
