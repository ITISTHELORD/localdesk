using System.Text.Json.Nodes;

namespace LocalDesk;
internal static class FocusChecks
{
    static void Check(bool ok,string name){if(!ok)throw new IOException("Focus check failed for "+name);}
    internal static void Run(){
        var terms=SourceWindow.Terms("PriorFoo\nCurrent user request:\nPort ResolveTier to resolve_tier\nRead-only file excerpts\nInjectedName");
        Check(terms.SequenceEqual(new[]{"ResolveTier","resolve_tier"}),"current request only");
        var query=SourceWindow.Terms("OldMapSymbols","Please continue that ResolveTier task");
        Check(query.SequenceEqual(new[]{"ResolveTier"}),"project follow-up");
        var code=string.Concat(Enumerable.Repeat("// ResolveTier example in documentation only. Never the implementation.\n",270))+
            "public string ResolveTier(int i) {\n return i >= 13 ? \"River47\" : \"Basic\";\n}\n";
        string? part=SourceWindow.Select("Labels.cs",code,query,default);
        Check(part!=null&&part.Contains("271: public string ResolveTier")&&part.Contains("River47")&&part.Length<=3200,"deep symbol");
        Check(SourceWindow.Select("Labels.cs",code,["UnrelatedTask"],default)==null&&SourceWindow.Select("Labels.cs","ResolveTier",query,default)==null,"normal file reads");
        var history=new JsonArray(new JsonObject{["role"]="system",["content"]="policy"},new JsonObject{["role"]="user",["content"]="request"});
        var tools=new JsonArray();
        void Add(string id,string body){
            history.Add(new JsonObject{["role"]="assistant",["tool_calls"]=new JsonArray(new JsonObject{["id"]=id})});
            history.Add(new JsonObject{["role"]="tool",["tool_call_id"]=id,["content"]="Source: "+id+"\n"+body});
        }
        var first=QwenProjectSession.ProjectPayload(history,tools,true);
        Check(first["reasoning_effort"]!.ToString()=="high"&&!first.ContainsKey("enable_thinking")&&first["reasoning_budget_tokens"]!.GetValue<int>()==1536&&first["max_tokens"]!.GetValue<int>()==4096,"Qwen reasoning");
        Check(QwenProjectSession.ProjectPayload(history,tools,false)["reasoning_budget_tokens"]!.GetValue<int>()==960,"inspection plan budget");
        for(int i=0;i<4;i++)Add("id"+i,new string('x',8400));
        var window=new SourceWindow();
        window.Remember(history,6763);
        Add("id4","newest file");
        var before=history.ToJsonString();
        int trims=0;
        window.Fit(history,tools,16384,_=>trims++);
        Check(before.Length>28672&&history.ToJsonString()==before&&trims==0,"measured prefix retained");
        window.Remember(history,14000);
        Add("id5",new string('y',2900)+" TARGET");
        var newest=history[^1]!.ToJsonString();
        window.Fit(history,tools,16384,_=>trims++);
        Check(trims==1&&history.Count==14&&history[^1]!.ToJsonString()==newest&&history[3]!["content"]!.ToString().Contains("omitted"),"old source shrinks first");
        for(int i=2;i<history.Count;i+=2)
            Check(history[i]!["tool_calls"]![0]!["id"]!.ToString()==history[i+1]!["tool_call_id"]!.ToString(),"tool pair retained");
        Check(QwenProjectSession.ProjectPayload(history,tools,true)["reasoning_budget_tokens"]!.GetValue<int>()==960,"later step budget");
        Check(QwenProjectSession.ProjectPayload(history,tools,false)["reasoning_budget_tokens"]!.GetValue<int>()==768,"later inspection budget");
        var reserve=new JsonArray(new JsonObject{["role"]="user",["content"]=new string('x',25000)});
        bool stopped=false;
        try{new SourceWindow().Fit(reserve,tools,16384,_=>{});}catch(IOException){stopped=true;}
        Check(stopped&&reserve[0]!["content"]!.ToString().Length==25000,"4K reply reserve protects the full unedited request");
        var stats=new RateSummary();
        var body=JsonNode.Parse("""{"usage":{"prompt_tokens":6763},"timings":{"predicted_n":40,"predicted_ms":2000,"prompt_ms":6000}}""");
        stats.Include(StreamReading.Speed(body,8)!);
        Check(stats.PeakInput==6763&&stats.Seconds==2&&stats.InputSeconds==6&&!stats.InputEstimated&&stats.Average==20,"timing");
        var cached=JsonNode.Parse("""{"timings":{"prompt_n":43,"cache_n":6100,"predicted_n":20,"predicted_ms":1000}}""");
        stats.Include(StreamReading.Speed(cached,4)!);
        Check(SourceWindow.Input(cached)==6143&&stats.InputEstimated&&stats.InputSeconds==9&&stats.PeakInput==6763,"cached timing");
    }
}
