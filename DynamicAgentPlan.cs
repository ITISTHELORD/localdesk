using System.Text.Json;
namespace LocalDesk;
internal sealed class AgentOutputFailure(string message):IOException(message);
internal static class DynamicAgentPlan
{
    // Accept a single complete JSON code fence, never surrounding prose or multiple payloads.
    internal static string JsonBody(string raw){
        var trimmed=raw.Trim();
        if(trimmed.StartsWith("```json\n",StringComparison.OrdinalIgnoreCase)||trimmed.StartsWith("```json\r\n",StringComparison.OrdinalIgnoreCase)||trimmed.StartsWith("```\n",StringComparison.Ordinal)||trimmed.StartsWith("```\r\n",StringComparison.Ordinal)){
            int start=trimmed.IndexOf('\n')+1;
            if(!trimmed.EndsWith("```",StringComparison.Ordinal))throw new AgentOutputFailure("Incomplete JSON fence.");
            return trimmed[start..^3].Trim();
        }
        return trimmed;
    }
    internal static System.Text.Json.Nodes.JsonObject? Schema(string id)=>id switch{
        "plan"=>System.Text.Json.Nodes.JsonNode.Parse("""{"type":"object","properties":{"subtasks":{"type":"array","maxItems":2,"items":{"type":"string","maxLength":400}}},"required":["subtasks"],"additionalProperties":false}""")!.AsObject(),
        "quality"=>System.Text.Json.Nodes.JsonNode.Parse("""{"type":"object","properties":{"coverage":{"type":"object","properties":{"status":{"type":"string","enum":["met","concern","uncertain"]},"reason":{"type":"string"}},"required":["status","reason"],"additionalProperties":false},"constraints":{"type":"object","properties":{"status":{"type":"string","enum":["met","concern","uncertain"]},"reason":{"type":"string"}},"required":["status","reason"],"additionalProperties":false},"consistency":{"type":"object","properties":{"status":{"type":"string","enum":["met","concern","uncertain"]},"reason":{"type":"string"}},"required":["status","reason"],"additionalProperties":false},"uncertainty":{"type":"object","properties":{"status":{"type":"string","enum":["met","concern","uncertain"]},"reason":{"type":"string"}},"required":["status","reason"],"additionalProperties":false}},"required":["coverage","constraints","consistency","uncertainty"],"additionalProperties":false}""")!.AsObject(),
        _=>null
    };
    internal static string[] Focus(string raw){
        try{
            if(raw.Length>16000)throw new IOException("Planner output too long.");
            using var doc=JsonDocument.Parse(JsonBody(raw));
            var obj=doc.RootElement;
            if(obj.ValueKind!=JsonValueKind.Object||obj.EnumerateObject().Count()!=1||!obj.TryGetProperty("subtasks",out var a)||a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()>2)throw new IOException("Expected zero to two text subtasks.");
            var rows=a.EnumerateArray().Select(v=>v.ValueKind==JsonValueKind.String?v.GetString()?.Trim():null).ToArray();
            if(rows.Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>400||s.Any(char.IsControl))||rows.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Length)throw new IOException("Invalid or duplicate subtask.");
            return rows.Select(s=>s!).ToArray();
        }catch(JsonException e){throw new AgentOutputFailure("Planner JSON invalid: "+e.Message);}
        catch(IOException e) when(e is not AgentOutputFailure){throw new AgentOutputFailure(e.Message);}
    }
    internal static string Quality(string raw){
        try{
            if(raw.Length>16000)throw new IOException("Quality report too long.");
            using var doc=JsonDocument.Parse(JsonBody(raw));var o=doc.RootElement;
            if(o.ValueKind!=JsonValueKind.Object||o.EnumerateObject().Count()!=4)throw new IOException("Expected four review criteria.");
            var parts=new List<string>();
            foreach(string k in new[]{"coverage","constraints","consistency","uncertainty"}){
                if(!o.TryGetProperty(k,out var v)||v.ValueKind!=JsonValueKind.Object||v.EnumerateObject().Count()!=2||
                   !v.TryGetProperty("status",out var st)||st.ValueKind!=JsonValueKind.String||st.GetString() is not ("met" or "concern" or "uncertain")||
                   !v.TryGetProperty("reason",out var reason)||reason.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(reason.GetString())||reason.GetString()!.Length>600)throw new IOException("Invalid quality criterion: "+k);
                parts.Add(k+": "+st.GetString()+" ? "+reason.GetString());
            }
            return string.Join("\n",parts);
        }catch(JsonException e){throw new AgentOutputFailure("Quality JSON invalid: "+e.Message);}
        catch(IOException e) when(e is not AgentOutputFailure){throw new AgentOutputFailure(e.Message);}
    }
    internal static AgentNode[] Expand(AgentNode[] nodes,string[] focus){
        var draft=nodes.Single(n=>n.Id=="draft");
        var extras=focus.Select((_,i)=>new AgentNode("focus"+(i+1),"Focused analysis "+(i+1),["plan"],draft.Model,draft.Digest)).ToArray();
        return nodes.Where(n=>!n.Id.StartsWith("focus",StringComparison.Ordinal)).SelectMany(n=>n.Id=="draft"?extras.Append(n with{DependsOn=["plan",..extras.Select(e=>e.Id)]}):[n]).ToArray();
    }
    internal static string Retry(string prompt)=>prompt+"\nRECOVERY: Previous text output was incomplete or invalid. Return a shorter complete response within the unchanged output budget. Preserve all original constraints. For JSON stages return only the requested JSON object.";
    internal static void Check(){
        if(Focus("```json\n{\"subtasks\":[]}\n```").Length!=0||Focus("""{"subtasks":["check edge cases","review requirements"]}""").Length!=2||Focus("""{"subtasks":[]}""").Length!=0)throw new IOException("Decomposition fixture.");
        foreach(string bad in new[]{"""{"subtasks":["a","a"]}""","""{"subtasks":["a","b","c"]}""","""{"subtasks":["a"],"execute":true}""","prefix\n```json\n{\"subtasks\":[]}\n```","{}```json\n{\"subtasks\":[]}\n```"}){
            bool rejected=false;try{Focus(bad);}catch(AgentOutputFailure){rejected=true;}if(!rejected)throw new IOException("Unsafe plan accepted.");
        }
        const string quality="""{"coverage":{"status":"met","reason":"all requested parts"},"constraints":{"status":"concern","reason":"format"},"consistency":{"status":"uncertain","reason":"not verified"},"uncertainty":{"status":"met","reason":"limitations stated"}}""";
        if(!Quality(quality).Contains("constraints: concern"))throw new IOException("Quality fixture.");
        bool q=false;try{Quality(quality.Replace("concern","approved"));}catch(AgentOutputFailure){q=true;}if(!q)throw new IOException("Invalid quality verdict accepted.");
    }
}
