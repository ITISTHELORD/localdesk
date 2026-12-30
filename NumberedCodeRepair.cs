using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal sealed record CodeSpan(int File,int Start,int End);
internal sealed record NumberedPacket(string Text,IReadOnlyList<CodeSpan> Spans);
internal static class NumberedCodeRepair
{
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"findings":{"type":"array","items":{"type":"string"},"maxItems":4},"edits":{"type":"array","maxItems":4,"items":{"type":"object","properties":{"file":{"type":"integer"},"start":{"type":"integer"},"end":{"type":"integer"},"replacement":{"type":"string"}},"required":["file","start","end","replacement"],"additionalProperties":false}}},"required":["findings","edits"],"additionalProperties":false}""")!.AsObject();
    static string[] Lines(string s)=>s.Split('\n');
    internal static NumberedPacket Packet(string draft,ChatCompileResult? compile,string[] gaps,int cap,int pass){
        var source=ChatAnswerChecks.Sources(draft);
        var candidates=new List<CodeSpan>();var dependencies=new List<CodeSpan>();
        foreach(Match m in Regex.Matches(compile?.Detail??"", @"Source(\d+)\.cs\((\d+),\d+\): error CS\d+")){
            if(!int.TryParse(m.Groups[1].Value,out int f)||f>=source.Length||!int.TryParse(m.Groups[2].Value,out int l)||l<1)continue;
            candidates.Add(new(f,Math.Max(1,l-7),Math.Min(Lines(source[f]).Length,l+8)));
        }
        if(candidates.Count>0){
            var symbols=new HashSet<string>(StringComparer.Ordinal);
            foreach(var s in candidates.ToArray()){
                var lines=Lines(source[s.File]);
                foreach(string line in lines.Skip(s.Start-1).Take(s.End-s.Start+1))
                    foreach(Match m in Regex.Matches(line,@"\b([A-Za-z_]\w*)\s*\("))
                        if(m.Groups[1].Value is not ("if" or "while" or "for" or "foreach" or "catch" or "using" or "nameof" or "return" or "lock" or "new"))symbols.Add(m.Groups[1].Value);
            }
            // Small implementations fit as a whole; larger implementations retain
            // error windows plus related declarations, delegate signatures and call sites.
            if(source.Sum(x=>x.Length)*1.25<cap-500)
                for(int f=0;f<source.Length;f++)candidates.Add(new(f,1,Lines(source[f]).Length));
            else for(int f=0;f<source.Length;f++){
                var lines=Lines(source[f]);
                for(int j=0;j<lines.Length;j++){
                    if(symbols.Any(n=>Regex.IsMatch(lines[j],@"\b"+Regex.Escape(n)+@"\s*\("))||
                        Regex.IsMatch(lines[j],@"\b(?:Func|Action|CancellationTokenSource)\s*<")){
                        var dependency=new CodeSpan(f,Math.Max(1,j-3),Math.Min(lines.Length,j+5));candidates.Add(dependency);dependencies.Add(dependency);
                    }
                    if(candidates.Count>=40)break;
                }
            }
        }
        if(candidates.Count==0){
            foreach(var risk in BehaviorEvidence.Risks(source).Where(r=>gaps.Contains("risk-"+r.Id))){
                var window=new CodeSpan(risk.File,Math.Max(1,risk.Line-10),Math.Min(Lines(source[risk.File]).Length,risk.Line+12));
                candidates.Add(window);dependencies.Add(window);
            }
            if(source.Sum(s=>s.Length)*1.4<cap-500)
                for(int f=0;f<source.Length;f++)candidates.Add(new(f,1,Lines(source[f]).Length));
            string pattern=gaps.Contains("cancellation")?@"Cancel|CancellationToken|WaitAsync|Task\.Delay":gaps.Contains("durability")?@"Save|Load|Store|Persist":gaps.Contains("backoff")?@"Retry|Backoff|Delay":@"public |private ";
            for(int f=0;f<source.Length;f++){
                var lines=Lines(source[f]);
                var hits=Enumerable.Range(0,lines.Length).Where(j=>Regex.IsMatch(lines[j],pattern,RegexOptions.IgnoreCase)).ToArray();
                foreach(int j in hits.Skip(Math.Min(pass*3,Math.Max(0,hits.Length-3))).Take(8))
                    candidates.Add(new(f,Math.Max(1,j-5),Math.Min(lines.Length,j+9)));
            }
        }
        var merged=new List<CodeSpan>();
        foreach(var s in candidates.OrderBy(s=>s.File).ThenBy(s=>s.Start)){
            if(merged.Count>0&&merged[^1].File==s.File&&merged[^1].End+1>=s.Start)
                merged[^1]=merged[^1] with {End=Math.Max(merged[^1].End,s.End)};
            else merged.Add(s);
        }
        var text=new StringBuilder("Numbered source excerpts. File and line numbers refer to the current draft. Replace inclusive line ranges; omit line-number prefixes from replacement text.\n");
        var spans=new List<CodeSpan>();
        // Preserve diagnostic windows even when dependency context fills the cap.
        var errors=new List<CodeSpan>();
        foreach(Match m in Regex.Matches(compile?.Detail??"", @"Source(\d+)\.cs\((\d+),\d+\): error CS\d+")){
            if(int.TryParse(m.Groups[1].Value,out int f)&&int.TryParse(m.Groups[2].Value,out int l)&&f<source.Length)errors.Add(new(f,Math.Max(1,l-7),Math.Min(Lines(source[f]).Length,l+8)));
        }
        foreach(var s in errors.Concat(dependencies).Concat(merged)){
            var lines=Lines(source[s.File]);
            for(int start=s.Start;start<=s.End;start+=24){
                int end=Math.Min(s.End,start+23);
                string header=$"\nSource{s.File}.cs lines {start}-{end}\n";
                string body=string.Join("\n",Enumerable.Range(start,end-start+1).Select(i=>$"{i}: {lines[i-1].TrimEnd('\r')}"));
                if(spans.Any(x=>x.File==s.File&&x.Start<=start&&x.End>=end))continue;
                if(text.Length+header.Length+body.Length+1>cap)break;
                text.Append(header).Append(body).Append('\n');spans.Add(new(s.File,start,end));
            }
        }
        return new(text.ToString(),spans);
    }
    internal static bool Apply(string draft,NumberedPacket packet,JsonNode? parsed,out string result,out string reason){
        result=draft;reason="No numbered edits returned.";
        if(parsed?["edits"] is not JsonArray edits||edits.Count is <1 or >4)return false;
        var source=ChatAnswerChecks.Sources(draft);
        var replacements=new List<(int File,int Start,int End,string Text)>();
        foreach(var edit in edits){
            if(edit?["file"] is not JsonValue fv||!fv.TryGetValue<int>(out int f)||edit?["start"] is not JsonValue sv||!sv.TryGetValue<int>(out int a)||edit?["end"] is not JsonValue ev||!ev.TryGetValue<int>(out int b)||edit?["replacement"] is not JsonValue rv||!rv.TryGetValue<string>(out string? replacement)||replacement==null){reason="Malformed numbered edit.";return false;}
            if(f<0||f>=source.Length||a<1||b<a||b-a>47||replacement.Length>8500||replacement.Contains(new string((char)96,3))||!Enumerable.Range(a,b-a+1).All(i=>packet.Spans.Any(s=>s.File==f&&s.Start<=i&&i<=s.End))){reason="Edit outside displayed source range or size bounds.";return false;}
            if(replacements.Any(x=>x.File==f&&a<=x.End&&b>=x.Start)){reason="Overlapping numbered edits.";return false;}
            replacements.Add((f,a,b,replacement));
        }
        var locations=ChatAnswerChecks.SourceLocations(draft);
        foreach(var group in replacements.GroupBy(x=>x.File).OrderByDescending(g=>g.Key)){
            string original=source[group.Key];var lines=Lines(original).ToList();
            foreach(var e in group.OrderByDescending(x=>x.Start)){
                if(e.End>lines.Count){reason="Invalid source line.";return false;}
                string repl=e.Text.Replace("\r\n","\n").TrimEnd('\r','\n');
                if(original.Contains("\r\n"))repl=repl.Replace("\n","\r\n");
                var newLines=Lines(repl).ToList();
                if(original.Contains("\r\n")&&e.End<lines.Count&&newLines.Count>0)newLines[^1]+="\r";
                lines.RemoveRange(e.Start-1,e.End-e.Start+1);lines.InsertRange(e.Start-1,newLines);
            }
            var loc=locations[group.Key];
            result=result.Remove(loc.Start,loc.Length).Insert(loc.Start,string.Join("\n",lines));
        }
        if(result==draft||result.Length>120000||!CodeRepairSections.PreservesCode(draft,result)){result=draft;reason="No change or code preservation guard failed.";return false;}
        reason="";return true;
    }
    // Only the exact framework TimeSpan default expression and matching direct assignment.
    // Nullable defaults preserve the original omitted-argument value; no arbitrary rewrites.
    internal static string FixDefaults(string draft,ChatCompileResult? compile){
        if(compile?.Status!="Compiler errors")return draft;
        var source=ChatAnswerChecks.Sources(draft);
        var output=draft;
        foreach(var file in Regex.Matches(compile.Detail,@"Source(\d+)\.cs\((\d+),\d+\): error CS1736: Default parameter value for '(\w+)'").Cast<Match>().GroupBy(m=>int.Parse(m.Groups[1].Value))){
            if(file.Key>=source.Length)continue;
            var original=source[file.Key];var code=original;
            foreach(var m in file){
                string name=m.Groups[3].Value;
                string pattern=@"\bTimeSpan\s+"+Regex.Escape(name)+@"\s*=\s*(TimeSpan\.From(?:Milliseconds|Seconds|Minutes|Hours|Days)\(\s*\d+(?:\.\d+)?\s*\))";
                var matches=Regex.Matches(code,pattern);
                var assignment=new Regex(@"(?m)^([ \t]*_\w+\s*=\s*)"+Regex.Escape(name)+@"(\s*;)");
                if(matches.Count!=1||assignment.Matches(code).Count!=1)continue;
                int actualLine=code.Take(matches[0].Index).Count(c=>c=='\n')+1;
                if(!int.TryParse(m.Groups[2].Value,out int reportedLine)||actualLine!=reportedLine)continue;
                string value=matches[0].Groups[1].Value;
                code=Regex.Replace(code,pattern,"TimeSpan? "+name+" = null");
                code=assignment.Replace(code,x=>x.Groups[1].Value+name+" ?? "+value+x.Groups[2].Value,1);
            }
            if(code==original)continue;
            int at=output.IndexOf(original,StringComparison.Ordinal);
            if(at>=0&&output.IndexOf(original,at+original.Length,StringComparison.Ordinal)<0)output=output.Remove(at,original.Length).Insert(at,code);
        }
        return output;
    }
    internal static bool RemovesBlockingDefaults(ChatCompileResult? before,ChatCompileResult? after)
        =>before?.Status=="Compiler errors"&&before.Detail.Contains("error CS1736")&&after is {Status:"Compiled" or "Compiler errors"}&&!after.Detail.Contains("error CS1736");
    internal static void Check(){
        var f=new string((char)96,3);
        string source="public class Fixture {\r\n    private System.TimeSpan _delay;\r\n    public Fixture(System.TimeSpan delay = TimeSpan.FromSeconds(1)) {\r\n        _delay = delay;\r\n    }\r\n}\r\n";
        var draft=f+"csharp\r\n"+source+f+"\r\n";
        var error=new ChatCompileResult("Compiler errors","Source0.cs(3,40): error CS1736: Default parameter value for 'delay' must be a compile-time constant",1,0,1);
        // qualified type is preserved by matching only the TimeSpan suffix
        if(!FixDefaults(draft,error).Contains("_delay = delay ?? TimeSpan.FromSeconds(1);"))throw new IOException("Default fix regression.");
        var packet=Packet(draft,error,[],4000,0);
        var edit=new JsonObject{["edits"]=new JsonArray(new JsonObject{["file"]=0,["start"]=4,["end"]=4,["replacement"]="        _delay = System.TimeSpan.Zero;"})};
        if(!Apply(draft,packet,edit,out var answer,out _)||!answer.Contains("_delay = System.TimeSpan.Zero;\r\n"))throw new IOException("Numbered CRLF repair regression.");
        edit["edits"]![0]!["start"]=99;if(Apply(draft,packet,edit,out _,out _))throw new IOException("Out-of-range edit accepted.");
        var repeated=f+"csharp\npublic class Fixture {}\n"+f+"\n\n"+f+"csharp\npublic class Fixture {}\n"+f;
        var repeatedPacket=new NumberedPacket("",[new CodeSpan(0,1,1),new CodeSpan(1,1,1)]);
        var repeatedEdit=new JsonObject{["edits"]=new JsonArray(new JsonObject{["file"]=1,["start"]=1,["end"]=1,["replacement"]="public class Second {}"})};
        if(!Apply(repeated,repeatedPacket,repeatedEdit,out var distinct,out _)||ChatAnswerChecks.Sources(distinct)[0].Contains("Second")||!ChatAnswerChecks.Sources(distinct)[1].Contains("Second"))throw new IOException("Duplicate source offset regression.");
        var distant="public class Fixture {\n    public void Start(){ Run(1); }\n"+string.Concat(Enumerable.Repeat("    // unrelated filler line\n",700))+"    private void Run(string argument) {}\n}\n";
        var dependency=Packet(f+"csharp\n"+distant+f,new("Compiler errors","Source0.cs(2,30): error CS1503",1,0,1),[],5000,0);
        if(!dependency.Text.Contains("private void Run(string argument)")||!dependency.Text.Contains("Run(1)")||dependency.Text.Length>5000)throw new IOException("Dependency-aware repair packet failed.");
        if(!RemovesBlockingDefaults(error,new("Compiler errors","error CS0103",1,0,4)))throw new IOException("Blocking error progression regression.");
    }
}
