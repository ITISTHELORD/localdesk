using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record HarperFinding(int Section,int Start,int End,string Message,string[] Suggestions);
internal static class ProseTools
{
    internal static string Runtime=>Path.Combine(PreviewAssets.Runtime,"harper","lint.mjs");
    internal static string Node=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"nodejs","node.exe");
    internal static bool Available=>File.Exists(Runtime)&&File.Exists(Node);
    internal static string[] Names(IEnumerable<NativeDocument> docs)
    {
        return docs.SelectMany(d=>Regex.Matches(d.Text,@"\b\p{Lu}[\p{Ll}\p{M}]{2,}\b").Select(m=>m.Value))
            .GroupBy(n=>n,StringComparer.Ordinal).Where(g=>g.Count()>=3).OrderByDescending(g=>g.Count()).Take(200).Select(g=>g.Key).ToArray();
    }
    internal static async Task<HarperFinding[]> Lint(string[] sections,bool british,string[] names,CancellationToken ct)
    {
        if(!Available)throw new IOException("Harper or Node.js runtime unavailable.");
        if(sections.Length>100||sections.Any(s=>s.Length>30000)||sections.Sum(s=>s.Length)>400000)throw new IOException("Harper input exceeds local limits.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var psi=new ProcessStartInfo(Node){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=Path.GetDirectoryName(Runtime)!};
        psi.ArgumentList.Add(Runtime);psi.Environment.Remove("NODE_OPTIONS");
        using var proc=Process.Start(psi)??throw new IOException("Could not launch local Harper worker.");
        using var stop=timeout.Token.Register(()=>{try{if(!proc.HasExited)proc.Kill(true);}catch{}});
        var stdout=proc.StandardOutput.ReadToEndAsync(timeout.Token);var stderr=proc.StandardError.ReadToEndAsync(timeout.Token);
        await proc.StandardInput.WriteAsync(JsonSerializer.Serialize(new{sections,british,names}).AsMemory(),timeout.Token);proc.StandardInput.Close();
        await proc.WaitForExitAsync(timeout.Token);
        string output=await stdout;string error=await stderr;
        if(proc.ExitCode!=0||output.Length>1000000)throw new IOException("Harper failed: "+AdaptiveIntelligence.ClipReason(error));
        var findings=JsonSerializer.Deserialize<HarperFinding[]>(output,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??[];
        // Spans are Harper's code point indices; never blindly use these as UTF-16 offsets to edit a document.
        return findings.Where(f=>f.Section>=1&&f.Section<=sections.Length&&f.Start>=0&&f.End>=f.Start&&f.End<=sections[f.Section-1].Length&&f.Message.Length<=500).Take(1000).ToArray();
    }
    internal static string Voice(string text)
    {
        var sentences=Regex.Split(text,@"(?<=[.!?])\s+").Select(WritingQuality.Words).Where(n=>n>0).ToArray();
        if(sentences.Length==0)return "";
        var paras=text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Where(p=>!string.IsNullOrWhiteSpace(p)).ToArray();
        int words=Math.Max(1,WritingQuality.Words(text));double dash=1000.0*text.Count(c=>c=='—')/words;
        double dialogue=100.0*paras.Count(p=>p.TrimStart().StartsWith('“')||p.TrimStart().StartsWith('"'))/Math.Max(1,paras.Length);
        return $"Author voice sample: mean sentence length {sentences.Average():F1} words, {100.0*sentences.Count(n=>n<=8)/sentences.Length:F0}% short sentences (8 words or fewer), {100.0*sentences.Count(n=>n>=25)/sentences.Length:F0}% long sentences, {dash:F1} em dashes per thousand words, {dialogue:F0}% dialogue-opening paragraphs. Preserve natural variation rather than matching exact statistics. Do not introduce stock dramatic phrasing or generic filler; do not remove intentional stylistic choices.";
    }
    internal static string[] VoiceNotes(string source,string draft)
    {
        int a=Math.Max(1,WritingQuality.Words(source)),b=Math.Max(1,WritingQuality.Words(draft));
        double d1=1000.0*source.Count(c=>c=='—')/a,d2=1000.0*draft.Count(c=>c=='—')/b;
        var notes=new List<string>();
        if(d2>d1+8&&d2>2*d1)notes.Add($"Em dash use rose from {d1:F1} to {d2:F1} per 1,000 words; consider the author's punctuation rhythm.");
        foreach(var phrase in new[]{"a testament to","a flicker of","a sense of","the weight of","a stark reminder","in that moment","a quiet understanding"}){
            int before=Regex.Matches(source,Regex.Escape(phrase),RegexOptions.IgnoreCase).Count,after=Regex.Matches(draft,Regex.Escape(phrase),RegexOptions.IgnoreCase).Count;
            if(after>=3&&after>before+1)notes.Add($"Repeated phrase '{phrase}' ({after} occurrences; source {before}). Check whether repetition is intentional.");
        }
        return notes.ToArray();
    }
    internal static bool WrongDialect(string advice,string source,string goal)
    {
        if(Regex.IsMatch(goal,@"\b(?:American English|US spelling|American spelling|change (?:the )?dialect)\b",RegexOptions.IgnoreCase))return false;
        foreach(Match m in Regex.Matches(advice,@"\b(?:replace|change|correct)\s+['‘“""]?([\p{L}]+)['’”""]?\s+(?:with|to)\s+['‘“""]?([\p{L}]+)",RegexOptions.IgnoreCase)){
            var from=m.Groups[1].Value;var to=m.Groups[2].Value;
            if(WritingQuality.FixSpelling(source,to,goal).Equals(from,StringComparison.OrdinalIgnoreCase)&&!from.Equals(to,StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }
    internal static bool AlreadyPresent(WritingIssue issue,string source,string draft)
    {
        if(issue.Category!="OMISSION"||issue.SourceQuote.Length<12||!source.Contains(issue.SourceQuote,StringComparison.Ordinal))return false;
        // Exact normalised multiword evidence only. A matching phrase does not establish semantic context.
        string Norm(string v)=>string.Join(" ",Regex.Matches(v.ToLowerInvariant(),@"[\p{L}\p{N}]+").Select(x=>x.Value));
        var quote=Norm(issue.SourceQuote);return quote.Split(' ').Length>=5&&(" "+Norm(draft)+" ").Contains(" "+quote+" ",StringComparison.Ordinal);
    }
    internal static string Uncertainty(string text)
    {
        var spans=Regex.Split(text,@"(?<=[.!?])\s+|\n").Where(s=>Regex.IsMatch(s,@"\b(?:possibly|perhaps|probably|might|may|suspected|presumed|wondered|seemed|thought|believed|rumou?r|allegedly|unlikely|likely)\b",RegexOptions.IgnoreCase)).Select(s=>s.Trim()).Where(s=>s.Length>0).Take(10);
        return string.Join("\n",spans.Select(s=>s[..Math.Min(260,s.Length)]));
    }
    internal static void Check()
    {
        if(!WrongDialect("Replace 'sanitised' with 'sanitized'","The room was sanitised.","Rewrite chapter")||WrongDialect("Replace 'sanitised' with 'sanitized'","The room was sanitised.","Rewrite in American English"))throw new IOException("Dialect advice regression.");
        var issue=new WritingIssue("OMISSION","Restore labourers","one or two labourers carried the case","the case","the case");
        if(!AlreadyPresent(issue,"one or two labourers carried the case","One or two labourers carried the case.")||AlreadyPresent(issue,"one or two labourers carried the case","No labourers came."))throw new IOException("Omission evidence regression.");
        if(!Uncertainty("He thought flu might be aboard. He left.").Contains("might")||!Voice("A short sentence. Another much longer sentence.").Contains("mean sentence length"))throw new IOException("Voice/uncertainty fixture failed.");
    }
}
