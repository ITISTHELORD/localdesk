using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class EvidenceReview
{
    internal static bool Factual(WritingIssue issue)=>issue.Category is "FACT" or "OMISSION";
    internal static bool Unique(string text,string quote)=>quote.Length>=8&&quote.Length<=500&&text.IndexOf(quote,StringComparison.Ordinal) is int p&&p>=0&&text.IndexOf(quote,p+quote.Length,StringComparison.Ordinal)<0;
    internal static bool Anchored(WritingIssue issue,string source,string draft)
        =>issue.SourceQuote.Length>=8&&source.Contains(issue.SourceQuote,StringComparison.Ordinal)&&Unique(draft,issue.DraftQuote);
    internal static bool Advisory(WritingIssue issue)=>issue.Category is "STYLE" or "PACE" or "TRANSITION";
    // A name present elsewhere in the source collection is not evidence that it is invented.
    // This only refutes explicit claims that a name/term was invented, not claims about its use.
    internal static bool RefutedName(WritingIssue issue,EvidenceIndex index)
    {
        if(!Factual(issue)||!Regex.IsMatch(issue.Correction,@"\b(?:invented|invent|new name|not (?:present|mentioned|found)|does not appear|absent from (?:the )?original)\b",RegexOptions.IgnoreCase))return false;
        foreach(Match m in Regex.Matches(issue.Correction,@"['‘“""]([\p{L}\p{M}][\p{L}\p{M} -]{1,35})['’”""]")){
            var term=m.Groups[1].Value;
            if(!term.Contains(' ')&&index.ContainsTerm(term)&&Regex.IsMatch(issue.DraftQuote+issue.Correction,@"\b"+Regex.Escape(term)+@"\b",RegexOptions.IgnoreCase))return true;
        }
        return false;
    }
    internal static JsonObject VerdictSchema()=>JsonNode.Parse("""
    {"type":"object","properties":{"accepted":{"type":"array","items":{"type":"integer"},"maxItems":24}},"required":["accepted"],"additionalProperties":false}
    """)!.AsObject();
    internal static HashSet<int>? ParseVerdicts(string raw,int count)
    {
        try{
            var node=JsonNode.Parse(raw)?.AsObject();
            if(node?.Count!=1||node["accepted"] is not JsonArray arr||arr.Count>count)return null;
            var set=new HashSet<int>();
            foreach(var item in arr){int n=item?.GetValue<int>()??0;if(n<1||n>count||!set.Add(n))return null;}
            return set;
        }catch(Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException or FormatException){return null;}
    }
    internal static string Grammar(string text)
    {
        // Narrow, conservative narration rule: past reporting verb plus past-tense subordinate clause.
        // Leave quoted dialogue, prose without a past-tense cue and intentional tense changes alone.
        return Regex.Replace(text,@"\b([A-Z][\p{L}\p{M}]+)\s+swear(?=\s+(?:he|she)\s+(?:felt|heard|saw|thought|knew|had)\b)",m=>{
            int start=text.LastIndexOf('\n',Math.Max(0,m.Index-1))+1;
            string prefix=text[start..m.Index];
            int straight=prefix.Count(c=>c=='"');int open=prefix.Count(c=>c=='“'),close=prefix.Count(c=>c=='”');
            if(straight%2!=0||open>close)return m.Value;
            return m.Groups[1].Value+" swore";
        });
    }
    internal static string NormalizeGoal(string goal)
    {
        // Only a single trailing terminal punctuation mark after a letter or digit.
        // Do not collapse internal whitespace, quotes, multiple punctuation or question marks.
        return Regex.Replace(goal.Trim(),@"(?<=[\p{L}\p{N}])\.$","");
    }
    internal static void Check()
    {
        var index=new EvidenceIndex([new NativeDocument("one","Chapter One.docx","They travelled aboard the Lir.",true,null)]);
        var bad=new WritingIssue("FACT","The draft introduces an invented name 'Lir'.","","aboard the Lir","aboard the ship");
        if(!RefutedName(bad,index)||RefutedName(bad with{Correction="Lir is wrongly described as a planet."},index))throw new IOException("Cross-document name regression failed.");
        var good=new WritingIssue("OMISSION","Restore vintage","wine labelled 1961","a rare wine","wine from 1961");
        if(!Anchored(good,"The wine labelled 1961.","He chose a rare wine.")||Anchored(good,"The wine labelled 1962.","He chose a rare wine.")||Anchored(good,"The wine labelled 1961.","He chose a rare wine, a rare wine."))throw new IOException("Claim anchor regression failed.");
        if(Grammar("In that instant, Wes swear he felt a breeze.")!="In that instant, Wes swore he felt a breeze."||Grammar("“Wes swear he felt it,” she said.")!="“Wes swear he felt it,” she said."||Grammar("Wes swears he feels cold.")!="Wes swears he feels cold.")throw new IOException("Grammar regression failed.");
        if(ParseVerdicts("""{"accepted":[1,2]}""",2)?.Count!=2||ParseVerdicts("""{"accepted":[3]}""",2)!=null||ParseVerdicts("""{"accepted":[1,1]}""",2)!=null)throw new IOException("Review adjudication validation failed.");
        if(NormalizeGoal("Rewrite Chapter Four.")!=NormalizeGoal("Rewrite Chapter Four")||NormalizeGoal("Rewrite Chapter Four?")==NormalizeGoal("Rewrite Chapter Four"))throw new IOException("Goal normalisation failed.");
    }
}
