using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
public sealed record WritingCacheEntry(string Text,string Kind);
internal static class WritingGates
{
    internal sealed record Metrics(int OriginalWords,int DraftWords,double CopyShare,double LengthError,int MissingNumbers,bool Empty)
    {
        internal double Penalty=> (Empty?10:0)+LengthError+Math.Max(0,CopyShare-.40)*1.5+MissingNumbers*.12;
    }
    static string[] Tokens(string s)=>Regex.Matches(s.ToLowerInvariant(),@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
    internal static bool Substantive(string goal)=>Regex.IsMatch(goal,@"\b(?:rewrite|rework|improve|revise|polish)\b",RegexOptions.IgnoreCase)
        &&!Regex.IsMatch(goal,@"\b(?:proofread|typos only|grammar only|minimal changes|light edit|copyedit|copy-edit|verbatim|keep the wording)\b",RegexOptions.IgnoreCase);
    // Fraction of original words covered by matching contiguous 12-word runs.
    // Ignore short source dialogue/phrases; this is a heuristic, not literary quality proof.
    internal static double CopyShare(string source,string draft)
    {
        const int n=12;
        var a=Tokens(source);var b=Tokens(draft);
        if(a.Length<n||b.Length<n)return 0;
        var set=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<=b.Length-n;i++)set.Add(string.Join(" ",b,i,n));
        var covered=new bool[a.Length];
        for(int i=0;i<=a.Length-n;i++)if(set.Contains(string.Join(" ",a,i,n)))for(int j=i;j<i+n;j++)covered[j]=true;
        return covered.Count(x=>x)/(double)a.Length;
    }
    internal static Metrics Measure(string source,string draft,string goal)
    {
        int a=WritingQuality.Words(source), b=WritingQuality.Words(draft);
        var nums=Regex.Matches(source,@"\b\d{2,}(?:[:.]\d+)?\b").Select(m=>m.Value).Distinct().ToArray();
        int missing=nums.Count(n=>!Regex.IsMatch(draft,@"(?<!\d)"+Regex.Escape(n)+@"(?!\d)"));
        double error=WritingQuality.AdjustLength(goal)||a<80?0:Math.Abs(b/(double)Math.Max(1,a)-1);
        return new(a,b,Substantive(goal)?CopyShare(source,draft):0,error,missing,b<Math.Min(30,Math.Max(1,a/3)));
    }
    internal static string Feedback(string source,string draft,string goal)
    {
        var m=Measure(source,draft,goal);
        var issues=new List<string>();
        var length=WritingQuality.LengthFeedback(source,draft,goal);if(length.Length>0)issues.Add(length);
        if(m.CopyShare>.55&&m.OriginalWords>=100)issues.Add($"Excessive verbatim overlap ({m.CopyShare:P0} of source words in matching 12-word runs). Improve sentence structure, clarity and flow; preserve factual details and distinctive dialogue, not entire unchanged passages.");
        if(m.Empty)issues.Add("Draft is substantially incomplete.");
        if(m.MissingNumbers>0&&!WritingQuality.AdjustLength(goal))issues.Add("Missing exact numeric details: "+string.Join(", ",WritingReliability.MissingNumbers(source,draft))+". Restore these only in their source-supported context.");
        return string.Join("\n",issues);
    }
    internal static bool Accept(string source,string old,string candidate,string goal,out string reason)
    {
        var a=Measure(source,old,goal);var b=Measure(source,candidate,goal);
        if(b.Empty||b.MissingNumbers>a.MissingNumbers||b.LengthError>Math.Max(.12,a.LengthError+.04)||b.CopyShare>Math.Max(.55,a.CopyShare+.04)||b.Penalty>a.Penalty+.025){
            reason=$"Rejected regression (copy {a.CopyShare:P0} to {b.CopyShare:P0}; words {a.DraftWords} to {b.DraftWords}; missing numeric details {a.MissingNumbers} to {b.MissingNumbers}).";return false;
        }
        if(old.Trim()==candidate.Trim()||(Substantive(goal)&&Tokens(old).SequenceEqual(Tokens(candidate)))){reason="Revision unchanged after normalisation.";return false;}
        reason=$"Accepted candidate by deterministic checks (copy {b.CopyShare:P0}, {b.DraftWords} words).";return true;
    }
    internal static string? Structured(string raw)
    {
        var lines=raw.Trim().Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(l=>l.Trim()).Where(l=>l.Length>0).ToArray();
        if(lines.Length==1&&WritingQuality.ClearReview(lines[0]))return "PASS";
        if(lines.Length is <1 or >3)return null;
        if(lines.Any(l=>!Regex.IsMatch(l,@"^ISSUE\s*\|\s*(?:FACT|OMISSION|STYLE|GRAMMAR|PACE|TRANSITION|LENGTH|COPY)\s*\|\s*\S.{2,300}$",RegexOptions.IgnoreCase)))return null;
        return string.Join("\n",lines);
    }
    internal static string Key(string kind,string digest,string model,int context,int budget,SamplingProfile sampling,string prompt)
        =>PersistentVectors.Hash(JsonSerializer.Serialize(new{version=1,kind,digest,model,context,budget,sampling,prompt}));
    internal static void Remember(Conversation chat,string key,string text,string kind)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>50000)return;
        chat.WritingCache[key]=new(text,kind);
        while(chat.WritingCache.Count>160||chat.WritingCache.Values.Sum(e=>e.Text.Length)>750000)chat.WritingCache.Remove(chat.WritingCache.Keys.First());
    }
    internal static void Check()
    {
        var src=string.Join(" ",Enumerable.Range(1,150).Select(i=>"word"+i));
        var changed=string.Join(" ",Enumerable.Range(1,150).Select(i=>i%4==0?"changed"+i:"word"+i));
        // Use natural-language fixture for overlap and candidate quality.
        var text=string.Join(" ",Enumerable.Range(1,30).Select(i=>"The old observatory stood silent beside the abandoned station."));
        var prose=string.Join(" ",Enumerable.Range(1,30).Select(i=>"Beside the deserted station stood an ancient observatory, silent and still."));
        if(CopyShare(text,text)<.99||CopyShare(text,prose)>.2||Feedback(text,text,"Rewrite chapter")==""||Feedback(text,text,"Proofread chapter")!=""||Accept(text,prose,text,"Rewrite chapter",out _)||Accept(text,prose,"Short.","Rewrite chapter",out _))throw new Exception("Writing gates fixture failed.");
        if(Structured("PASS")!="PASS"||Structured("ISSUE | GRAMMAR | Correct the verb.")==null||Structured("PASS but fix it")!=null)throw new Exception("Structured reviewer fixture failed.");
        var profile=SamplingProfile.Preset("Creative writing");var chat=new Conversation();
        var key=Key("draft","digest","model",8192,2048,profile,text);
        Remember(chat,key,prose,"draft");
        var restored=JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(chat))!;
        if(!restored.WritingCache.ContainsKey(key)||Key("draft","new digest","model",8192,2048,profile,text)==key||Key("draft","digest","model",8192,2048,profile,text+" changed")==key)throw new Exception("Writing cache fixture failed.");
    }
}
