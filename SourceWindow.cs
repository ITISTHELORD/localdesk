using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalDesk;

// Size a growing turn against the server's measured prefix. The next tool result
// is new, so allow up to one token per UTF-8 byte plus message framing for it.
internal sealed class SourceWindow
{
    int measured,previousMessages;
    internal void Remember(JsonArray messages,int tokens){
        measured=tokens;
        previousMessages=messages.Count;
    }
    static int Bytes(JsonNode? n)=>Encoding.UTF8.GetByteCount(n?.ToJsonString()??"");
    internal void Fit(JsonArray messages,JsonArray tools,int context,Action<string> activity){
        // Match the native project reply allowance, including reasoning. Small
        // legacy profiles still use their original 2K reserve.
        long room=context-(context>=QwenProjectSession.Context?QwenProjectSession.ProjectOutput:2048);
        bool measuredPrefix=measured>0&&previousMessages>=2&&previousMessages<=messages.Count;
        if(measuredPrefix){
            long upper=measured+128;
            for(int i=previousMessages;i<messages.Count;i++)upper+=Bytes(messages[i])+64;
            if(upper<=room)return;
        }
        // Providers without usage metadata retain the conservative fallback.
        long limit=room*2-Bytes(tools);
        if(measuredPrefix&&measured>room-768)
            limit=Math.Min(limit,Math.Max(4096,Bytes(messages)-4608));
        long size=Bytes(messages);
        if(size<=limit)return;
        var results=messages.OfType<JsonObject>().Where(m=>m["role"]?.ToString()=="tool").ToArray();
        // Keep the new source intact for as long as possible. Never split a
        // tool-call pair, change an argument, or turn file text into instructions.
        int removed=0;
        var target=limit-Math.Min(3300,Math.Max(0,limit/6));
        for(int i=0;i<results.Length;i++){
            if(size<=target||size<=limit&&i>=results.Length-2)break;
            var part=results[i];
            var content=part["content"]?.ToString()??"";
            if(content.Length<640||!content.StartsWith("Source: ",StringComparison.Ordinal))continue;
            int before=Bytes(part);
            part["content"]=Excerpt(content,i>=results.Length-2?1400:560);
            int saved=before-Bytes(part);
            if(saved>0){removed++;size-=saved;}
        }
        // Fall back for exceptional batches. Preserve the most recent response last.
        foreach(var part in results){
            if(size<=limit)break;
            var content=part["content"]?.ToString()??"";
            if(content.Length<420)continue;
            int before=Bytes(part);
            part["content"]=Excerpt(content,300);
            size-=before-Bytes(part);removed++;
        }
        if(size>limit)throw new IOException("This request is too large for the project window. Narrow it to one feature or attach a smaller excerpt.");
        if(removed>0)activity("Condensed earlier source excerpts to leave room for the current step.");
        measured=0;
    }
    static string Excerpt(string s,int size){
        if(s.Length<=size+100)return s;
        int a=size*2/3,b=size-a;
        if(char.IsHighSurrogate(s[a-1]))a--;
        if(char.IsLowSurrogate(s[^b]))b--;
        return s[..a]+"\n[Middle omitted. Read a specific line range if needed.]\n"+s[^b..];
    }
    internal static int Input(JsonNode? body){
        static int Value(JsonNode? n)=>n is JsonValue v&&v.TryGetValue<int>(out int count)&&count is >0 and <2000000?count:0;
        int reported=Value(body?["usage"]?["prompt_tokens"]);
        if(reported>0)return reported;
        var timings=body?["timings"];
        return Value(timings?["prompt_n"])+Value(timings?["cache_n"]);
    }

    // Only rank lines from a file already opened through the normal source gate.
    // Prefer symbols in the user's latest request over headers and unrelated imports.
    internal static string[] Terms(string goal,string? query=null){
        const string marker="Current user request:\n";
        int start=goal.LastIndexOf(marker,StringComparison.Ordinal);
        string text=start>=0?goal[(start+marker.Length)..]:goal;
        int stop=text.IndexOf("\nRead-only file excerpts",StringComparison.Ordinal);
        if(stop>=0)text=text[..stop];
        // The UI passes only the current user text and, for short references,
        // search hints from this project. Keep maps and tool names out of ranking.
        if(!string.IsNullOrWhiteSpace(query))text=query;
        if(text.Length>1800)text=text[^1800..];
        return Regex.Matches(text,@"\b[A-Za-z][A-Za-z0-9_]{3,63}\b").Select(m=>m.Value)
            .Where(s=>s.Contains('_')||s.Skip(1).Any(char.IsUpper)||s.Any(char.IsDigit))
            .Where(s=>s is not ("LocalDesk" or "read_file" or "read_file_range" or "write_to_file" or "search_files" or "inspect_implementation" or "find_in_file"))
            .Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(10).ToArray();
    }
    internal static string? Select(string relative,string content,string[]? terms,CancellationToken ct){
        if(terms==null||terms.Length==0||content.Length<=12000)return null;
        var rows=content.Split('\n');
        var matches=new List<(int Line,int Score)>();
        for(int i=0;i<rows.Length;i++){
            ct.ThrowIfCancellationRequested();
            string line=rows[i];
            if(line.Length is 0 or >800||!terms.Any(t=>line.Contains(t,StringComparison.OrdinalIgnoreCase)))continue;
            int score=Regex.IsMatch(line,@"\b(?:public|private|internal|protected|fn|func|function|def|class|const|struct|enum|let|pub)\b")?3:1;
            if(line.TrimStart().StartsWith("//",StringComparison.Ordinal))continue;
            matches.Add((i,score));
        }
        if(matches.Count==0||matches.All(m=>m.Line<5&&m.Score==1))return null;
        var hits=matches.OrderByDescending(x=>x.Score).ThenBy(x=>x.Line).Take(4).ToArray();
        var chosen=new SortedSet<int>();
        int budget=2800;
        // Include each match first, then grow its neighborhood without dropping
        // later matching lines when a header or generated line is very long.
        for(int offset=0;offset<=15;offset++)foreach(var hit in hits){
            int pos=hit.Line+(offset<6&&offset%2==1?-((offset+1)/2):offset<6?offset/2:offset-3);
            if(pos<0||pos>=rows.Length||chosen.Contains(pos)||rows[pos].Length>800||rows[pos].Length+10>budget)continue;
            chosen.Add(pos);budget-=rows[pos].Length+10;
        }
        var b=new StringBuilder($"Source: {relative} (partial, {rows.Length} total lines). Matching sections. Use read_file_range for missing lines.\n");
        int prev=-1;
        foreach(int i in chosen){
            if(i!=prev+1)b.AppendLine("[…]");
            b.Append(i+1).Append(": ").AppendLine(rows[i].TrimEnd('\r'));prev=i;
        }
        return b.ToString();
    }
}
