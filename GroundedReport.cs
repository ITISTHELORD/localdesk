using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class GroundedReport
{
    internal static string Id(string raw)=>raw.Trim().Trim('[',']').Trim().ToUpperInvariant();
    internal static JsonObject Schema(IReadOnlyList<ArchiveEvidence> evidence,bool reviewer=false)
    {
        var schema=EvidenceReport.Schema();
        var props=schema["properties"]!["findings"]!["items"]!["properties"]!.AsObject();
        props["evidence_id"]=new JsonObject{["type"]="string",["enum"]=new JsonArray(evidence.Select(e=>(JsonNode?)JsonValue.Create(e.Id)).ToArray())};
        return schema;
    }
    internal static string NormalizeId(string raw,IReadOnlyList<ArchiveEvidence> supplied)
    {
        string id=Id(raw);
        if(Regex.IsMatch(id,@"^\d+$")){
            // Bare numbers are IDs, never positional indexes. No guessing between rows.
            string candidate="Z"+id;
            if(supplied.Any(e=>e.Id==candidate))return candidate;
        }
        return id;
    }
    internal static bool Limited(ArchiveEvidence e)=>e.Observation is {} o&&(o.Contains("signature",StringComparison.OrdinalIgnoreCase)||o.Contains("not decoded",StringComparison.OrdinalIgnoreCase)||o.Contains("candidate",StringComparison.OrdinalIgnoreCase)||o.StartsWith("Decoder status"));
    internal static bool Inventory(ArchiveEvidence e)=>e.Id.StartsWith("I",StringComparison.Ordinal);
    internal static string? Check(ArchiveEvidence e,string claim,string quote)
    {
        if(Limited(e))return "Binary signature is not decoded content; use the deterministic observation instead.";
        if(Inventory(e))return "Inventory totals are rendered directly from the measured directory.";
        if(Regex.IsMatch(claim,@"\b(?:production.ready|ready.to.use|fully rigged|all animations|no animation|no keyframes|guarantees?)\b",RegexOptions.IgnoreCase))return "Unsupported broad conclusion.";
        if(Regex.IsMatch(claim,@"\b(?:frames?|time codes?|samples?)\s+(?:at\s+)?-?\d",RegexOptions.IgnoreCase)&&e.Observation?.StartsWith("USDA motion-related")==true){
            var declared=Regex.Match(e.Observation,@"samples at (.*?)(?:\. Authored)");
            if(declared.Success){
                var allowed=Regex.Matches(declared.Groups[1].Value,@"-?\d+(?:\.\d+)?").Select(m=>m.Value).ToHashSet();
                var stated=Regex.Matches(claim,@"(?:\bframes?|\btime codes?|\bsamples?)\s+(?:at\s+)?(-?\d+(?:\.\d+)?)(?:\s*(?:,|and|to)\s*(-?\d+(?:\.\d+)?))*",RegexOptions.IgnoreCase);
                foreach(Match m in stated)foreach(Group g in m.Groups.Cast<Group>().Skip(1))foreach(Capture n in g.Captures)if(!allowed.Contains(n.Value))return "Reported time code not in observed samples.";
            }
        }
        return null;
    }
    internal static ArchiveEvidence InventoryEvidence(ArchiveCoverage c,int index)=>new("I"+index,c.Name,"Directory inventory",$"{c.Files} file entries; "+c.Formats,c.InventoryComplete,"Observed directory inventory: "+c.Files+" file entries.");
    internal static string[] CleanQueries(IEnumerable<string> queries,IEnumerable<string> names)
    {
        return queries.Select(q=>{
            foreach(var n in names)q=q.Replace(n," ",StringComparison.OrdinalIgnoreCase);
            q=Regex.Replace(q,@"\bsite:\s*"," ",RegexOptions.IgnoreCase);
            return Regex.Replace(q,@"\s+"," ").Trim();
        }).Where(q=>q.Length>=3).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
    }
    internal static bool CoResident(long? freeGpu,long? primaryVram,long? reviewerVram,bool measured)
        =>measured&&freeGpu is >=0&&primaryVram is >0&&reviewerVram is >0&&reviewerVram<=Math.Max(0,freeGpu.Value-(1L<<30));
    internal static void SelfCheck()
    {
        ArchiveEvidence[] e=[new("Z7","a.zip","file.usda","text",true),new("Z19","b.zip","file.blend","binary",false,"Binary signature confirmed")];
        if(NormalizeId("7",e)!="Z7"||NormalizeId("1",e)=="Z7"||Check(e[1],"Contains animation","binary")==null)throw new Exception("Grounded reference gates failed.");
        if(Schema(e)["properties"]!["findings"]!["items"]!["properties"]!["evidence_id"]!["enum"]!.AsArray().Count!=2)throw new Exception("Constrained IDs missing.");
        if(CoResident(3L<<30,6L<<30,4L<<30,true)||!CoResident(6L<<30,6L<<30,4L<<30,true)||CoResident(6L<<30,6L<<30,4L<<30,false))throw new Exception("Residency gate failed.");
        if(CleanQueries(["site:a.zip motion","b.zip keyframes"],["a.zip","b.zip"])[0]!="motion")throw new Exception("Query cleanup failed.");
    }
}
