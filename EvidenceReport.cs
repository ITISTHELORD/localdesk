using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
namespace LocalDesk;
internal static class EvidenceReport
{
    internal static string? Motion(string text,out int index)
    {
        index=0;
        foreach(Match m in Regex.Matches(text,@"(?m)^\s*[\w\[\]]+\s+([\w:]+)\.timeSamples\s*=\s*\{([^}]{1,12000})\}")){
            var property=m.Groups[1].Value;
            if(!Regex.IsMatch(property,@"rotation|translation|xformOp|points|blendShapeWeights|scales",RegexOptions.IgnoreCase))continue;
            var keys=Regex.Matches(m.Groups[2].Value,@"(?:^|[\r\n,])\s*(-?\d+(?:\.\d+)?)\s*:\s*").Select(x=>x.Groups[1].Value).Distinct().Take(40).ToArray();
            if(keys.Length<2)continue;
            index=m.Index;
            return $"USDA motion-related attribute {property} has authored samples at {string.Join(", ",keys.Take(8))}{(keys.Length>8?", …":"")}. Authored samples are not proof of a production-ready clip.";
        }
        return null;
    }
    internal static int Rank(ArchiveEvidence e,string task)
    {
        var obs=e.Observation??"";var text=e.Excerpt;var name=e.Entry;
        int score=obs.StartsWith("USDA motion-related")?220:obs.StartsWith("Decoded")?180:obs.StartsWith("USDA")?75:obs.Length>0?5:15;
        if(name.Contains("/.Dependencies",StringComparison.OrdinalIgnoreCase))score-=50;
        if(name.Contains("/doxygen/",StringComparison.OrdinalIgnoreCase)||name.Contains("/tutorial",StringComparison.OrdinalIgnoreCase))score+=25;
        if(Path.GetFileName(name).StartsWith("readme",StringComparison.OrdinalIgnoreCase))score+=60;
        if(Regex.IsMatch(task,@"animat|motion|skelet|keyframe|rig",RegexOptions.IgnoreCase)){
            if(Regex.IsMatch(text,@"(?:rotations|translations|xformOp:\w+|blendShapeWeights)\.timeSamples",RegexOptions.IgnoreCase))score+=90;
            if(text.Contains("ANIMATABLE",StringComparison.Ordinal))score+=35;
            if(text.Contains("offline rendering for",StringComparison.OrdinalIgnoreCase))score+=45;
        }
        return score;
    }
    static string Kind(ArchiveEvidence e)
    {
        if(e.Observation?.StartsWith("USDA motion-related")==true)return e.Observation.Split(" has authored",StringSplitOptions.None)[0];
        if(e.Entry.EndsWith(".blend",StringComparison.OrdinalIgnoreCase))return "Blender asset";
        if(Path.GetFileName(e.Entry).StartsWith("readme",StringComparison.OrdinalIgnoreCase))return "Documentation";
        return e.Observation?.StartsWith("Decoded")==true?"Native metadata":e.Observation?.StartsWith("USDA")==true?"USDA declaration":e.Observation!=null?"Signature":"Source text";
    }
    internal static ArchiveEvidence[] Strongest(IEnumerable<ArchiveEvidence> evidence,string task,int per=4)=>evidence.GroupBy(e=>e.Archive).SelectMany(g=>{
        var ranked=g.OrderByDescending(e=>Rank(e,task)).DistinctBy(e=>e.Entry).ToArray();
        return ranked.DistinctBy(Kind).Take(per).Concat(ranked).DistinctBy(e=>e.Entry).Take(per);
    }).ToArray();
    internal static string Cite(ArchiveEvidence e)=>"["+e.Id+"] "+Safe(e.Archive)+" / "+Safe(e.Entry);
    static string Safe(string s)=>s.Replace((char)96,(char)39).Replace("\r"," ").Replace("\n"," ").Replace("<","&lt;").Replace(">","&gt;");
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"findings":{"type":"array","maxItems":8,"items":{"type":"object","properties":{"evidence_id":{"type":"string"},"finding":{"type":"string","maxLength":480},"quote":{"type":"string","maxLength":180}},"required":["evidence_id","finding","quote"],"additionalProperties":false}}},"required":["findings"],"additionalProperties":false}""")!.AsObject();
    internal sealed record Finding(ArchiveEvidence Evidence,string Claim,string Quote);
    internal static string Normalize(string s)=>Regex.Replace(s.Trim(),@"\s+"," ");
    internal static List<Finding> Parse(string raw,IReadOnlyList<ArchiveEvidence> supplied,out int rejected)
    {
        rejected=0;var rows=new List<Finding>();
        try{
            if(raw.Length>24000){rejected=1;return rows;}
            int a=raw.IndexOf('{'),b=raw.LastIndexOf('}');if(a<0||b<a){rejected=1;return rows;}
            if((JsonNode.Parse(raw[a..(b+1)]) as JsonObject)?["findings"] is not JsonArray findings){rejected=1;return rows;}
            foreach(var item in findings.Take(8)){
                if(item is not JsonObject row){rejected++;continue;}
                string Value(string key)=>row[key] is JsonValue v&&v.TryGetValue<string>(out var s)?s:"";
                var id=GroundedReport.NormalizeId(Value("evidence_id"),supplied);
                var e=supplied.FirstOrDefault(e=>e.Id==id);
                var claim=Value("finding").Trim();var quote=Normalize(Value("quote"));
                if(e==null||claim.Length is <5 or >480||quote.Length is <5 or >180||!Normalize(e.Excerpt).Contains(quote,StringComparison.Ordinal)||ArchiveProtocol.CheckClaims("["+id+"] "+claim,[e])!=null||Regex.IsMatch(claim,@"\[(?:Z\d+)\]")){rejected++;continue;}
                if(GroundedReport.Check(e,claim,quote)!=null){rejected++;continue;}
                if(rows.Any(r=>r.Evidence.Id==id)){rejected++;continue;}
                rows.Add(new(e,claim,quote));
            }
        }catch(Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException){rejected++;}
        return rows;
    }
    internal static string Render(IEnumerable<Finding> findings,IEnumerable<ArchiveEvidence> evidence,IEnumerable<ArchiveCoverage> coverage,string task)
    {
        var all=evidence.ToArray();var rows=findings.ToArray();var inventories=coverage.ToArray();
        var sb=new StringBuilder("## Investigation findings\n");
        if(Regex.IsMatch(task,@"animat|motion|keyframe|skelet",RegexOptions.IgnoreCase)){
            var motion=all.Where(e=>e.Observation?.StartsWith("USDA motion-related")==true).Select(e=>e.Archive).Distinct().ToArray();
            if(motion.Length>0)sb.AppendLine("Found actual authored motion-related samples in "+string.Join(", ",motion.Select(Safe))+". Animation tooling and file-format support are distinct from playable animation clips.");
        }
        for(int i=0;i<inventories.Length;i++){
            var c=inventories[i];
            sb.AppendLine("\n**"+Safe(c.Name)+"**");
            sb.AppendLine($"{c.Files:N0} file entries inventoried ({(c.InventoryComplete?"complete directory inventory":"partial inventory")}) [I{i+1}].");
            var verified=Strongest(all.Where(e=>e.Archive==c.Name&&!GroundedReport.Inventory(e)),task,4);
            var interpreted=rows.Where(f=>f.Evidence.Archive==c.Name).ToArray();
            foreach(var e in verified){
                var matching=interpreted.FirstOrDefault(f=>f.Evidence.Id==e.Id);
                string? description=StageEconomy.ObservedDescription(e)??matching?.Claim;
                if(description!=null&&InvestigationMath.Explain(e) is {} math)description+=". "+math;
                if(description==null)continue; // Exact raw excerpts remain available in the evidence panel.
                sb.AppendLine("- **"+Safe(Path.GetFileName(e.Entry))+"** — "+Safe(description).TrimEnd('.')+" ["+e.Id+"].");
            }
            foreach(var f in interpreted.Where(f=>!verified.Any(e=>e.Id==f.Evidence.Id)).Take(4))
                sb.AppendLine("- "+(StageEconomy.ObservedDescription(f.Evidence) is {} observed?Safe(Path.GetFileName(f.Evidence.Entry))+" — "+Safe(observed):Safe(f.Claim))+" ["+f.Evidence.Id+"].");
            if(verified.All(e=>StageEconomy.ObservedDescription(e)==null&&!interpreted.Any(f=>f.Evidence.Id==e.Id)))sb.AppendLine("- Selected content is available in Archive evidence; no supported summary was retained.");
        }
        if(all.Any(e=>e.Observation?.StartsWith("USDA motion-related")==true)&&Regex.IsMatch(task,@"animat|motion|keyframe|skelet",RegexOptions.IgnoreCase))sb.AppendLine("\n**Conclusion:** The sampled USD assets are useful examples to inspect in a compatible USD workflow. Test and documentation fixtures are not necessarily standalone production animations; rendering support alone does not establish that a Blender asset contains keyframes.");
        sb.AppendLine("\nOpen Archive evidence for exact paths, excerpts and directory inventory records. Interpretations are excerpt-linked, not independent semantic proof. Unread or undecoded entries remain unknown.");
        return sb.ToString();
    }
    internal static void Check()
    {
        var text="#usda 1.0\nquatf[] rotations.timeSamples = {\n  1: [(1,0,0,0)],\n  10: [(0.7071,0.7071,0,0)]\n}";
        if(Motion(text,out _) is not { } m||!m.Contains("1, 10"))throw new Exception("Motion evidence detection failed.");
        ArchiveEvidence[] e=[new("Z1","a.zip","generic.h","header",true),new("Z2","a.zip","rig.usda",text,true,m),new("Z3","b.zip","defaults.blend","binary not decoded",false,"binary not decoded")];
        if(Strongest(e,"animation",1)[0].Id!="Z2")throw new Exception("Motion evidence ranking failed.");
        var good=Parse("""{"findings":[{"evidence_id":"[Z2]","finding":"Rotation samples authored","quote":"rotations.timeSamples"},{"evidence_id":"Z1","finding":"Imagined content","quote":"missing"}]}""",e,out int rejected);
        if(rejected!=1||good.Count!=1||!Render(good,e,[new("a.zip",2,2,2,2,0,"",true)],"animation").Contains("rig.usda**"))throw new Exception("Evidence report verification failed.");
    }
}
public sealed record RoleObservation(int Accepted,int Rejected,int Runs,double Seconds);
internal static class RoleLearning
{
    internal static void Record(DeskSettings s,string role,string? digest,int accepted,int rejected,double seconds)
    {
        if(string.IsNullOrWhiteSpace(digest)||digest.Length>100)return;
        var key=role+"|"+digest;var prev=s.RoleResults.GetValueOrDefault(key)??new(0,0,0,0);
        if(s.RoleResults.Count>=256&&!s.RoleResults.ContainsKey(key))return;
        if(prev.Runs>=1000)prev=new(prev.Accepted/2,prev.Rejected/2,prev.Runs/2,prev.Seconds/2);
        s.RoleResults[key]=new(prev.Accepted+Math.Clamp(accepted,0,8),prev.Rejected+Math.Clamp(rejected,0,8),prev.Runs+1,prev.Seconds+Math.Clamp(seconds,0,300));
    }
    internal static double? Score(DeskSettings s,string role,string? digest)
    {
        if(digest==null||!s.RoleResults.TryGetValue(role+"|"+digest,out var r)||r.Runs<3)return null;
        return (r.Accepted+2.0)/(r.Accepted+r.Rejected+4.0);
    }
    internal static void Check()
    {
        var s=new DeskSettings();for(int i=0;i<3;i++){Record(s,"archive-review","a",5,0,10);Record(s,"archive-review","b",0,5,5);}
        if(!(Score(s,"archive-review","a")>Score(s,"archive-review","b"))||Score(s,"archive-review","new")!=null)throw new Exception("Role learning checks failed.");
    }
}
internal static class ArchiveTrust
{
    internal static async Task<string> Hash(string path,CancellationToken ct)
    {
        await using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(f,ct));
    }
    internal static async Task<bool> IsTrusted(DeskSettings s,string path,CancellationToken ct)
    {
        try{return s.TrustedArchives.TryGetValue(Path.GetFullPath(path),out var expected)&&expected==await Hash(path,ct);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static async Task Check(string root,CancellationToken ct)
    {
        var path=Path.Combine(root,"trust-"+Guid.NewGuid().ToString("N")+".zip");try{await File.WriteAllTextAsync(path,"old",ct);var s=new DeskSettings();s.TrustedArchives[path]=await Hash(path,ct);if(!await IsTrusted(s,path,ct))throw new Exception("Archive trust failed.");await File.WriteAllTextAsync(path,"new",ct);if(await IsTrusted(s,path,ct))throw new Exception("Modified archive retained trust.");}finally{File.Delete(path);}
    }
}
