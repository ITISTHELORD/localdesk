using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
public sealed record WritingPerformance(int Samples,double Penalty,double SecondsPerHundredWords,int Failures);
public sealed record WritingRunEvidence(int Runs,double Penalty,double SecondsPerHundredWords,double FailureShare);
internal sealed record WritingIssue(string Category,string Correction,string SourceQuote,string DraftQuote,string Replacement);
internal static class WritingReliability
{
    internal static readonly string[] Categories=["FACT","OMISSION","STYLE","GRAMMAR","PACE","TRANSITION","LENGTH","COPY"];
    internal static JsonObject ReviewSchema()=>JsonNode.Parse("""
        {"type":"object","properties":{"issues":{"type":"array","maxItems":3,"items":{"type":"object","properties":{"category":{"type":"string","enum":["FACT","OMISSION","STYLE","GRAMMAR","PACE","TRANSITION","LENGTH","COPY"]},"correction":{"type":"string"},"source_quote":{"type":"string"},"draft_quote":{"type":"string"},"replacement":{"type":"string"}},"required":["category","correction","source_quote","draft_quote","replacement"],"additionalProperties":false}}},"required":["issues"],"additionalProperties":false}
        """)!.AsObject();
    internal static JsonObject ChapterSchema()=>JsonNode.Parse("""
        {"type":"object","properties":{"issues":{"type":"array","maxItems":5,"items":{"type":"object","properties":{"section":{"type":"integer"},"correction":{"type":"string"}},"required":["section","correction"],"additionalProperties":false}}},"required":["issues"],"additionalProperties":false}
        """)!.AsObject();
    internal static List<WritingIssue>? ParseReview(string raw)
    {
        try{
            var json=JsonNode.Parse(raw)?.AsObject();
            if(json?.Count!=1||json["issues"] is not JsonArray arr||arr.Count>3)return null;
            var result=new List<WritingIssue>();
            foreach(var item in arr){
                if(item is not JsonObject row||row.Count!=5)return null;
                string cat=row["category"]?.GetValue<string>()??"",fix=row["correction"]?.GetValue<string>()??"",source=row["source_quote"]?.GetValue<string>()??"",draft=row["draft_quote"]?.GetValue<string>()??"",replacement=row["replacement"]?.GetValue<string>()??"";
                if(!Categories.Contains(cat)||fix.Trim().Length<3||fix.Length>360||source.Length>500||draft.Length>500||replacement.Length>650)return null;
                result.Add(new(cat,fix,source,draft,replacement));
            }
            return result;
        }catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException){return null;}
    }
    internal static Dictionary<int,string>? ParseChapter(string raw,int count)
    {
        try{
            var json=JsonNode.Parse(raw)?.AsObject();
            if(json?.Count!=1||json["issues"] is not JsonArray arr||arr.Count>5)return null;
            var result=new Dictionary<int,string>();
            foreach(var item in arr){
                if(item is not JsonObject row||row.Count!=2)return null;
                int section=row["section"]?.GetValue<int>()??0;string fix=row["correction"]?.GetValue<string>()??"";
                if(section<1||section>count||fix.Trim().Length<3||fix.Length>360)return null;
                result[section-1]=(result.GetValueOrDefault(section-1,"")+" "+fix).Trim();
            }
            return result;
        }catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException){return null;}
    }
    internal static string ReviewText(IReadOnlyList<WritingIssue> issues)=>issues.Count==0?"PASS":string.Join("\n",issues.Select(x=>$"ISSUE | {x.Category} | {x.Correction}"));
    internal static string[] Numbers(string text)=>Regex.Matches(text,@"\b\d{2,}(?:[:.]\d+)?\b").Select(m=>m.Value).Distinct().ToArray();
    internal static bool HasNumber(string text,string n)=>Regex.IsMatch(text,@"(?<!\d)"+Regex.Escape(n)+@"(?!\d)");
    internal static string[] MissingNumbers(string source,string draft)=>Numbers(source).Where(n=>!HasNumber(draft,n)).ToArray();
    internal static string Checklist(string source)
    {
        var numbers=Numbers(source).Take(20).Select(n=>{
            int at=source.IndexOf(n,StringComparison.Ordinal);int start=Math.Max(0,at-70);
            return n+": "+source.Substring(start,Math.Min(150,source.Length-start)).Replace('\n',' ');
        });
        // Multiword capitalised entities and repeated capitalised words are hints, not verified character names.
        var entities=Regex.Matches(source,@"\b\p{Lu}[\p{Ll}’'-]+(?:[ \t]+\p{Lu}[\p{Ll}’'-]+){1,3}\b").Select(m=>m.Value).Distinct().Take(12);
        var repeated=Regex.Matches(source,@"(?<![\p{L}])\p{Lu}[\p{Ll}’'-]{2,}\b").Select(m=>m.Value).GroupBy(x=>x).Where(g=>g.Count()>=3&&!new[]{"The","This","That","When","They","There","Then","With","What","And","But","She","His","Her","After","Before","From","While","Once","Now","One","Two","For","Not","Well","He","Had","How","Which","Would","Some","Into","Upon"}.Contains(g.Key)).OrderByDescending(g=>g.Count()).Take(15).Select(g=>g.Key);
        return "Exact numeric source evidence:\n"+string.Join("\n",numbers)+"\nPossible names/terms to preserve if relevant: "+string.Join(", ",entities.Concat(repeated).Distinct());
    }
    internal static bool TryPatch(string source,string draft,WritingIssue issue,string goal,out string candidate)
    {
        candidate=draft;
        // Exact, unique anchors only. Never apply instructions or replace an entire section.
        string before=issue.DraftQuote, after=issue.Replacement, evidence=issue.SourceQuote;
        if(before.Length<8||before.Length>420||after.Length<4||after.Length>500||evidence.Length<8||!source.Contains(evidence,StringComparison.Ordinal))return false;
        int pos=draft.IndexOf(before,StringComparison.Ordinal);
        if(pos<0||draft.IndexOf(before,pos+before.Length,StringComparison.Ordinal)>=0||before.Length>=draft.Length||before.Length>Math.Max(40,draft.Length/3)||before==after)return false;
        if(Numbers(after).Any(n=>!HasNumber(evidence,n)&&!HasNumber(before,n)))return false;
        if(Math.Abs(WritingQuality.Words(after)-WritingQuality.Words(before))>45)return false;
        string proposed=draft[..pos]+after+draft[(pos+before.Length)..];
        if(!WritingGates.Accept(source,draft,proposed,goal,out _))return false;
        candidate=proposed;return true;
    }
    // Keep an unrelated user-loaded Ollama tag resident; release only LocalDesk runtime aliases.
    internal static async Task ReleaseManaged(OllamaClient client,string target,int context,bool force,Action<string> log,CancellationToken token)
    {
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true)return;
        var targetAlias=OllamaClient.RuntimeModel(target);
        var residents=await ResourceReader.Residents(client.Http,token);
        if(residents==null)return;
        var managed=residents.Where(x=>Regex.IsMatch(x.Name,@"^localdesk-(?:custom-[0-9a-f]{16}|qwen35-9b|qwen36-35b):current$",RegexOptions.IgnoreCase)).ToArray();
        if(managed.Length==0)return;
        var other=managed.Where(x=>force||!x.Name.Equals(targetAlias,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(other.Length==0)return;
        var gpu=await ResourceReader.Gpus(token);
        var capacity=gpu.Sum(g=>g.TotalMiB);var free=gpu.Sum(g=>g.TotalMiB-g.UsedMiB);
        bool alreadyWarm=managed.Any(m=>m.Name.Equals(targetAlias,StringComparison.OrdinalIgnoreCase)&&m.Context==context);
        bool pressure=capacity==0||capacity<=20000||free<6000||managed.Length>1;
        if(!force&&!pressure&&alreadyWarm)return;
        foreach(var resident in other){
            try{
                using var response=await client.Post("/api/generate",new{model=resident.Name,keep_alive=0},token);
                await OllamaClient.Check(response,token);
                log("Released managed model "+resident.Name+" before specialist "+target+".");
            }catch(Exception e) when(!token.IsCancellationRequested){log("Managed unload unavailable: "+AdaptiveIntelligence.ClipReason(e.Message));}
        }
    }
    internal static bool Transient(Exception e)
    {
        if(e is DocumentOutputLimitException or ModelMemoryBudgetException or OperationCanceledException)return false;
        return e is HttpRequestException or System.Net.Sockets.SocketException || Regex.IsMatch(e.Message,@"connection (?:was )?(?:forcibly closed|reset|refused)|wsarecv|broken pipe|unexpected eof|runner (?:process )?(?:terminated|exited|crashed)|connection.*closed|server.*(?:unavailable|503)|error was encountered while running the model",RegexOptions.IgnoreCase);
    }
    internal static void Record(Conversation chat,string key,double penalty,double seconds,int words,bool failure)
    {
        if(string.IsNullOrEmpty(key))return;
        var old=chat.WritingPerformance.GetValueOrDefault(key,new(0,0,0,0));
        if(failure){chat.WritingPerformance[key]=old with{Failures=Math.Min(30,old.Failures+1)};}
        else{
            int n=Math.Min(12,old.Samples);double latency=Math.Max(0,seconds)*100/Math.Max(words,1);
            chat.WritingPerformance[key]=new(Math.Min(13,n+1),(old.Penalty*n+Math.Clamp(penalty,0,5))/(n+1),(old.SecondsPerHundredWords*n+latency)/(n+1),Math.Max(0,old.Failures-1));
        }
        while(chat.WritingPerformance.Count>100)chat.WritingPerformance.Remove(chat.WritingPerformance.Keys.First());
    }
    internal static double Rank(Conversation chat,string key)
    {
        var p=chat.WritingPerformance.GetValueOrDefault(key);
        if(p==null)return .20;
        return (p.Penalty*p.Samples+.20*3)/(p.Samples+3)+Math.Min(.15,p.SecondsPerHundredWords/150)+Math.Min(.30,p.Failures*.07);
    }
    // One observation per completed writing run, not per section or cached draft.
    internal static void RecordRun(DeskSettings settings,string key,double penalty,double latency,double failures){
        if(string.IsNullOrWhiteSpace(key)||key.Length>100||!double.IsFinite(penalty)||!double.IsFinite(latency)||!double.IsFinite(failures))return;
        if(!settings.WritingRuns.ContainsKey(key)&&settings.WritingRuns.Count>=100)return;
        var old=settings.WritingRuns.GetValueOrDefault(key,new(0,0,0,0));
        int n=Math.Clamp(old.Runs,0,19);
        settings.WritingRuns[key]=new(n+1,(old.Penalty*n+Math.Clamp(penalty,0,5))/(n+1),
            (old.SecondsPerHundredWords*n+Math.Clamp(latency,0,1800))/(n+1),(old.FailureShare*n+Math.Clamp(failures,0,1))/(n+1));
    }
    internal static double? RunRank(DeskSettings settings,string key){
        if(!settings.WritingRuns.TryGetValue(key,out var r)||r.Runs<3)return null;
        return r.Penalty+Math.Min(.15,r.SecondsPerHundredWords/150)+Math.Min(.30,r.FailureShare*.30);
    }
    internal static void Check()
    {
        const string src="Wes selected a bottle of wine, labelled 1961. He showed it to Rose.";
        const string draft="Wes chose a vintage bottle of wine. He held it up for Rose.";
        var issue=new WritingIssue("OMISSION","Restore the vintage.","labelled 1961","a vintage bottle of wine","a bottle of wine from 1961");
        if(ParseReview("""{"issues":[]}""")?.Count!=0||ParseReview("""{"issues":[{"category":"FACT","correction":"Fix it","source_quote":"","draft_quote":"","replacement":""}]}""")?.Count!=1||ParseReview("""{"issues":[{"category":"bad"}]}""")!=null)throw new IOException("JSON reviewer fixtures failed.");
        if(ParseChapter("""{"issues":[{"section":1,"correction":"Tighten opening"}]}""",2)?.Count!=1||ParseChapter("""{"issues":[{"section":3,"correction":"Tighten opening"}]}""",2)!=null)throw new IOException("JSON chapter fixtures failed.");
        if(!TryPatch(src,draft,issue,"Rewrite chapter",out var patched)||!patched.Contains("1961")||TryPatch(src,draft,issue with{Replacement="a bottle of wine from 1962"},"Rewrite chapter",out _)||TryPatch(src,draft+" "+draft,issue,"Rewrite chapter",out _)||TryPatch(src,draft,issue with{SourceQuote="invented evidence"},"Rewrite chapter",out _))throw new IOException("Anchored correction fixtures failed.");
        if(!Checklist(src).Contains("1961")||MissingNumbers(src,draft).Single()!="1961"||!Transient(new IOException("wsarecv: connection was forcibly closed"))||Transient(new DocumentOutputLimitException()))throw new IOException("Writing reliability fixtures failed.");
        var settings=new DeskSettings();
        for(int i=0;i<2;i++)RecordRun(settings,"model-a",.08,12,0);
        if(RunRank(settings,"model-a")!=null)throw new IOException("Writing run threshold fixture.");
        RecordRun(settings,"model-a",.08,12,0);
        for(int i=0;i<3;i++)RecordRun(settings,"model-b",.6,20,.5);
        var persisted=JsonSerializer.Deserialize<DeskSettings>(JsonSerializer.Serialize(settings))!;
        if(!(RunRank(persisted,"model-a")<RunRank(persisted,"model-b"))||RunRank(persisted,"new-digest")!=null)throw new IOException("Cross-chat writing evidence fixture.");
        var chat=new Conversation();Record(chat,"key",.05,12,100,false);Record(chat,"key",0,0,0,true);
        var restored=JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(chat))!;
        if(restored.WritingPerformance["key"].Failures!=1||restored.WritingPerformance["key"].Samples!=1)throw new IOException("Writing performance persistence failed.");
    }
}
