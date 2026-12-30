using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ToolIntentRank
{
    static HashSet<string> Words(string text)=>Regex.Matches(Regex.Replace(text,@"([a-z])([A-Z])","$1 $2"),@"[\p{L}\p{N}]{2,}")
        .Select(m=>m.Value.ToLowerInvariant()).Where(w=>!new[]{"the","and","for","with","from","this","that","can","please","tool","use","get","want","would"}.Contains(w)).Take(80).ToHashSet();
    static readonly string[][] Equivalents=[
        ["search","find","locate","lookup"],["repository","repo","codebase"],["file","files","document","documents"],
        ["directory","directories","folder","folders"],["read","view","inspect"],["list","enumerate"],["image","picture","photo"],
        ["calculate","calculator","arithmetic"],["weather","forecast"],["transcribe","transcription"],["symbol","symbols"]];
    static bool Related(string term,HashSet<string> words)=>Equivalents.Any(g=>g.Contains(term)&&g.Any(words.Contains));
    internal static int Score(string query,string name,string description,string schema){
        var q=Words(query);var n=Words(name);var d=Words(description);var s=Words(schema);
        return q.Sum(w=>n.Contains(w)?8:d.Contains(w)?4:Related(w,n)?3:Related(w,d)?2:s.Contains(w)?1:0);
    }
    internal static void Check(){
        if(Score("locate repo documents","search_files","find repository content","")<=Score("locate repo documents","weather","forecast","")||Score("inspect folder","readDirectory","", "")==0)throw new IOException("Tool synonym fixture failed.");
        if(Score("search repository files","search_files","find source code","path")<=Score("search repository files","weather","temperature forecast","city")||Score("please","search_files","","")!=0)throw new IOException("Tool ranking fixture failed.");
    }
}
