using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class BasaltAuditAdvice{
    internal static string[] References(string report)=>Regex.Matches(report,@"`([^`\r\n]+:\d+)`").Select(m=>m.Groups[1].Value).Distinct(StringComparer.Ordinal).Take(20).ToArray();
    internal static JsonObject Schema(string[] refs)=>JsonNode.Parse("""{"type":"object","properties":{"checks":{"type":"array","maxItems":4,"items":{"type":"object","properties":{"reference":{"type":"string"},"suggestion":{"type":"string","maxLength":500}},"required":["reference","suggestion"],"additionalProperties":false}}},"required":["checks"],"additionalProperties":false}""")!.AsObject();
    internal static string Parse(string raw,string[] refs){
        using var doc=JsonDocument.Parse(DynamicAgentPlan.JsonBody(raw));var obj=doc.RootElement;
        if(obj.ValueKind!=JsonValueKind.Object||obj.EnumerateObject().Count()!=1||!obj.TryGetProperty("checks",out var a)||a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()>4)throw new IOException("Invalid advisory schema.");
        var rows=new List<string>();
        foreach(var x in a.EnumerateArray()){
            if(x.ValueKind!=JsonValueKind.Object||x.EnumerateObject().Count()!=2||!x.TryGetProperty("reference",out var r)||r.ValueKind!=JsonValueKind.String||!refs.Contains(r.GetString(),StringComparer.Ordinal)||!x.TryGetProperty("suggestion",out var s)||s.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(s.GetString())||s.GetString()!.Length>500||s.GetString()!.Any(char.IsControl))throw new IOException("Advisory contains an unverified reference or invalid check.");
            rows.Add("- "+s.GetString()+" Evidence: `"+r.GetString()+"`");
        }
        return rows.Count==0?"No additional checks proposed.":string.Join("\n",rows);
    }
    internal static void Check(){
        var refs=References("Evidence: `core.js:196` and `manifest.json:2`.");
        if(refs.Length!=2||!Parse("""{"checks":[{"reference":"core.js:196","suggestion":"Test cooldown recovery."}]}""",refs).Contains("core.js:196"))throw new IOException("Basalt audit evidence fixture.");
        bool rejected=false;try{Parse("""{"checks":[{"reference":"unknown.js:1","suggestion":"Invented"}]}""",refs);}catch(IOException){rejected=true;}
        if(!rejected)throw new IOException("Unknown advisory reference accepted.");
    }
}
