using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ArchiveProtocol
{
    internal static JsonObject SearchSchema()=>JsonNode.Parse("""{"type":"object","properties":{"queries":{"type":"array","minItems":1,"maxItems":2,"items":{"type":"string","minLength":3,"maxLength":160}}},"required":["queries"],"additionalProperties":false}""")!.AsObject();
    internal static JsonObject ReviewSchema()=>JsonNode.Parse("""{"type":"object","properties":{"findings":{"type":"array","maxItems":6,"items":{"type":"object","properties":{"evidence_id":{"type":"string"},"entry":{"type":"string"},"finding":{"type":"string"}},"required":["evidence_id","entry","finding"],"additionalProperties":false}}},"required":["findings"],"additionalProperties":false}""")!.AsObject();
    static JsonObject? Object(string raw)
    {
        if(raw.Length>16000)return null;
        try{int a=raw.IndexOf('{'),b=raw.LastIndexOf('}');return a>=0&&b>=a?JsonNode.Parse(raw[a..(b+1)]) as JsonObject:null;}catch(System.Text.Json.JsonException){return null;}
    }
    static string Value(JsonNode? n)=>n is JsonValue v&&v.TryGetValue<string>(out var s)?s:"";
    internal static string[] Queries(string raw)
    {
        var node=Object(raw);
        if(node?["queries"] is not JsonArray a)return [];
        return a.Select(Value).Select(x=>x.Trim()).Where(x=>x.Length is >=3 and <=160&&!x.Any(char.IsControl)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
    }
    internal static string[] Fallback(string task)
    {
        string q=Regex.Replace(task,@"\s+"," ").Trim();
        if(Regex.IsMatch(q,@"animat|keyframe|skelet|motion|\brig\b",RegexOptions.IgnoreCase))return ["timeSamples SkelAnimation keyframe blendShapeWeights","animation tutorial example pipeline readme"];
        if(q.Length>140)q=q[..140];
        return [q.Length>=3?q+" examples":"documentation examples","readme overview usage configuration"];
    }
    internal static bool Matches(ArchiveEvidence e,string name)
    {
        name=name.Trim().Replace('\\','/');
        if(name.StartsWith(e.Archive+" / ",StringComparison.OrdinalIgnoreCase))name=name[(e.Archive.Length+3)..].Trim();
        return name.Length>0&&(e.Entry.Equals(name,StringComparison.OrdinalIgnoreCase)||e.Entry.EndsWith("/"+name,StringComparison.OrdinalIgnoreCase));
    }
    internal static string Review(string raw,IReadOnlyList<ArchiveEvidence> evidence,out int rejected)
    {
        rejected=0;var o=Object(raw);if(o?["findings"] is not JsonArray a){rejected=1;return "";}
        var rows=new List<string>();
        foreach(var f in a.Take(6)){
            if(f is not JsonObject row){rejected++;continue;}
            string id=Value(row["evidence_id"]).Trim().Trim('[',']').Trim().ToUpperInvariant(),entry=Value(row["entry"]),claim=Value(row["finding"]);
            var e=evidence.FirstOrDefault(e=>e.Id==id);
            if(e==null||!Matches(e,entry)||claim.Length==0||claim.Length>700){rejected++;continue;}
            rows.Add($"[{id}] {e.Entry}: {claim}");
        }
        return string.Join("\n",rows);
    }
    internal static string? CheckClaims(string answer,IReadOnlyList<ArchiveEvidence> evidence)
    {
        var issues=new List<string>();
        foreach(var line in answer.Split('\n').Take(300)){
            var ids=Regex.Matches(line,@"\[(Z\d+)\]").Select(m=>m.Groups[1].Value).Distinct().ToArray();
            if(ids.Length==0)continue;
            var files=Regex.Matches(line,@"\x60([^\x60\r\n]{1,400})\x60").Select(m=>m.Groups[1].Value).Where(s=>!s.StartsWith(".")&&Regex.IsMatch(s,@"\.(?:usda|usdc|usd|usdz|blend|fbx|bvh|abc|gltf|glb|obj|py|h|hpp|cpp|json|rst|md|txt|glsl)$",RegexOptions.IgnoreCase)).ToArray();
            var known=evidence.Where(e=>ids.Contains(e.Id)).ToArray();
            foreach(var file in files)if(!known.Any(e=>Matches(e,file)))issues.Add($"Citation/filename mismatch: {file} not supported by {string.Join(", ",ids)}.");
        }
        return issues.Count>0?string.Join(" ",issues.Take(4)):null;
    }
    internal static bool NeedsNative(string task)=>Regex.IsMatch(task,@"animat|keyframe|scene|asset|motion|skelet|blend|\busd\b|\busdc\b|inspect|analy[sz]e|contents?|metadata|model|rig",RegexOptions.IgnoreCase);
    internal static FitChoice? Reviewer(IEnumerable<FitChoice> choices,string primary,string? preferred,IEnumerable<ResidentMemory>? resident,int maximum)
    {
        var eligible=choices.Where(f=>f.Fits&&f.Context>=4096&&f.Model.Id!=primary).ToArray();
        if(!string.IsNullOrWhiteSpace(preferred)&&eligible.FirstOrDefault(f=>f.Model.Id==preferred) is {} selected)return selected;
        var warm=eligible.Where(f=>resident?.Any(r=>r.Name.Equals(OllamaClient.RuntimeModel(f.Model.Id),StringComparison.OrdinalIgnoreCase)&&r.Context is >=4096&&r.Context<=Math.Min(f.Context,maximum))==true).OrderByDescending(f=>f.Quality??-1).ThenByDescending(f=>f.Model.Id==LocalModel.Gemma.Id).FirstOrDefault();
        var learned=eligible.Where(f=>f.ReviewReliability.HasValue).OrderByDescending(f=>f.ReviewReliability).ThenByDescending(f=>f.Quality??-1).FirstOrDefault();
        if(learned!=null&&(warm==null||learned.ReviewReliability>=((warm.ReviewReliability??0.5)+0.15)))return learned;
        return warm??eligible.Where(f=>f.ConcurrentFit).OrderByDescending(f=>f.ReviewReliability??0.5).ThenByDescending(f=>f.FixtureReview??0.5).ThenByDescending(f=>f.Quality??-1).FirstOrDefault()??eligible.OrderByDescending(f=>f.FixtureReview??0.5).ThenByDescending(f=>f.Quality??-1).ThenByDescending(f=>f.Model.Id==LocalModel.Gemma.Id).ThenByDescending(f=>f.Measured).FirstOrDefault();
    }
    internal static int ReviewerContext(FitChoice fit,IEnumerable<ResidentMemory>? resident,int maximum)
    {
        int cap=Math.Min(fit.Context,maximum);
        var warm=resident?.FirstOrDefault(r=>r.Name.Equals(OllamaClient.RuntimeModel(fit.Model.Id),StringComparison.OrdinalIgnoreCase)&&r.Context is >=4096&&r.Context<=cap)?.Context;
        return warm??Math.Min(cap,8192);
    }
    internal static string Capabilities(bool trusted)
    {
        bool usd=File.Exists(NativeAssetDecoders.UsdPython),blend=NativeAssetDecoders.Blender()!=null;
        return "Local capabilities: ZIP inventory, bounded text search, binary signatures and GLB JSON metadata are enabled. Native USD layer parser: "+(usd?"installed":"unavailable")+"; Blender action metadata parser: "+(blend?"installed":"unavailable")+". Native decoding: "+(trusted?"user enabled for trusted archives":"disabled by user trust policy; do not infer binary contents")+"." ;
    }
    internal static string? Completion(string answer,IReadOnlyList<ArchiveEvidence> supplied,IReadOnlyList<ArchiveCoverage> coverage)
    {
        if(coverage.Count==0)return "No archive could be inventoried.";
        var omitted=coverage.Where(c=>!answer.Contains(c.Name,StringComparison.OrdinalIgnoreCase)&&!supplied.Where(e=>e.Archive==c.Name).Any(e=>answer.Contains("["+e.Id+"]",StringComparison.Ordinal))).Select(c=>c.Name).ToArray();
        if(omitted.Length>0)return "Answer omitted archive(s): "+string.Join(", ",omitted)+". Address each archive separately, including limits.";
        if(coverage.Any(c=>c.Files>0&&c.TextRead==0&&c.BinaryProbes==0))return "At least one archive has no content observations; do not conclude what its contents contain.";
        if(Regex.IsMatch(answer,@"\b(?:BlenderMalt[^\r\n]{0,80}Animation Data Present|\.blend[^\r\n]{0,100}contains animation data)\b",RegexOptions.IgnoreCase)&&supplied.Any(e=>e.Entry.EndsWith(".blend",StringComparison.OrdinalIgnoreCase)&&e.Observation?.Contains("not decoded")==true)&&!supplied.Any(e=>e.Observation?.StartsWith("Decoded Blender")==true))return "Animation content in the Blender asset is unverified; distinguish rendering support from actual motion data.";
        if(CheckClaims(answer,supplied) is {} wrong)return wrong;
        if(supplied.Count>0&&coverage.Any(c=>c.TextRead>0)&&!Regex.IsMatch(answer,@"\[Z\d+\]"))return "No observed entry citations.";
        if(Regex.IsMatch(answer,@"\b(?:actual\s+)?animation data (?:is|are) (?:stored|contained|present|in)\b",RegexOptions.IgnoreCase)&&supplied.Any(e=>e.Entry.EndsWith(".blend",StringComparison.OrdinalIgnoreCase)&&e.Observation?.Contains("not decoded")==true)&&!supplied.Any(e=>e.Observation?.StartsWith("Decoded Blender")==true))return "Do not assert animation is present inside an undecoded Blender file.";
        return null;
    }
    internal static void Check()
    {
        if(!NeedsNative("inspect animation assets")||NeedsNative("count filenames only"))throw new Exception("Native tool selection failed.");
        var choices=new[]{new FitChoice(LocalModel.Gemma,8192,"fit",true,true,false,true),new FitChoice(LocalModel.Large,16384,"fit",true,true,true,true)};
        var resident=new[]{new ResidentMemory(OllamaClient.RuntimeModel(LocalModel.Gemma.Id),100,100,4096)};
        if(Reviewer(choices,LocalModel.Fast.Id,null,resident,16384)?.Model!=LocalModel.Gemma||ReviewerContext(choices[0],resident,16384)!=4096||Reviewer(choices,LocalModel.Fast.Id,LocalModel.Large.Id,resident,16384)?.Model!=LocalModel.Large)throw new Exception("Resident reviewer selection failed.");
        if(Queries("""{"queries":["rig","motion"]}""").Length!=2||Queries("[OpenUSD.zip \"animation\"]").Length!=0||Fallback("animation information").Length!=2)throw new Exception("Archive structured search checks failed.");
        ArchiveEvidence[] e=[new("Z1","a.zip","dir/clip.usda","timeSamples",true),new("Z2","b.zip","defaults.blend","signature",false)];
        if(CheckClaims("[Z2] \u0060clip.usda\u0060",e)==null||CheckClaims("[Z1] \u0060clip.usda\u0060",e)!=null)throw new Exception("Citation pairing checks failed.");
        var valid=Review("""{"findings":[{"evidence_id":"Z1","entry":"dir/clip.usda","finding":"time samples"},{"evidence_id":"Z2","entry":"clip.usda","finding":"incorrect"}]}""",e,out int rejected);
        if(rejected!=1||!valid.Contains("time samples")||valid.Contains("incorrect"))throw new Exception("Structured reviewer validation failed.");
        var normalized=Review("""{"findings":[{"evidence_id":"[Z1]","entry":"a.zip / dir/clip.usda","finding":"time samples"},{"evidence_id":"[Z2]","entry":"a.zip / dir/clip.usda","finding":"incorrect"}]}""",e,out int normalizedRejected);
        if(normalizedRejected!=1||!normalized.Contains("[Z1] dir/clip.usda"))throw new Exception("Reviewer reference normalization failed.");
    }
}
