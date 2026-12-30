using System.Text.Json;
using System.Text.Json.Nodes;
namespace LocalDesk;
// A limited local preflight, not a general JSON Schema validator or permission check.
internal static class McpArgumentReview
{
    internal static string[] Errors(JsonNode? schema,JsonObject args){
        var errors=new List<string>();
        if(args.ToJsonString().Length>32000)return ["Arguments exceed 32,000 characters."];
        if(schema is not JsonObject s)return [];
        if(s["required"] is JsonArray required)foreach(var n in required){
            if(n is JsonValue v&&v.TryGetValue<string>(out string? name)&&!args.ContainsKey(name!))errors.Add("Missing required argument: "+name);
        }
        var props=s["properties"] as JsonObject;
        if(props!=null)foreach(var kv in args){
            if(!props.TryGetPropertyValue(kv.Key,out var definition)){
                if(s["additionalProperties"] is JsonValue av&&av.TryGetValue<bool>(out bool allowed)&&!allowed)errors.Add("Unexpected argument: "+kv.Key);
                continue;
            }
            if(definition is not JsonObject d)continue;
            if(d["type"] is JsonValue t&&t.TryGetValue<string>(out string? type)){
                var kind=kv.Value?.GetValueKind()??JsonValueKind.Null;
                bool ok=type switch{
                    "string"=>kind==JsonValueKind.String,"object"=>kind==JsonValueKind.Object,"array"=>kind==JsonValueKind.Array,
                    "boolean"=>kind is JsonValueKind.True or JsonValueKind.False,"number"=>kind==JsonValueKind.Number,
                    "integer"=>kind==JsonValueKind.Number&&decimal.TryParse(kv.Value!.ToJsonString(),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out decimal number)&&decimal.Truncate(number)==number,
                    "null"=>kind==JsonValueKind.Null,_=>true};
                if(!ok)errors.Add("Argument "+kv.Key+" must be "+type+".");
            }
            if(d["enum"] is JsonArray choices&&!choices.Any(c=>JsonNode.DeepEquals(c,kv.Value)))errors.Add("Argument "+kv.Key+" is not an allowed enum value.");
        }
        return errors.Take(20).ToArray();
    }
    internal static void Check(){
        var s=JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"},"count":{"type":"integer"},"kind":{"enum":["a","b"]}},"required":["path"],"additionalProperties":false}""");
        if(Errors(s,JsonNode.Parse("""{"path":"x","count":2,"kind":"a"}""")!.AsObject()).Length!=0||
           Errors(s,JsonNode.Parse("""{"count":1.5,"kind":"c","extra":true}""")!.AsObject()).Length!=4)throw new IOException("MCP argument preflight fixture failed.");
    }
}
