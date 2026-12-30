using System.Text.Json;
namespace LocalDesk;
internal sealed record BrowserProposal(string Action,string Target,string? Value,string? Reason)
{
    internal static BrowserProposal Parse(string text)
    {
        text=text.Trim();
        if(text.StartsWith("```json",StringComparison.OrdinalIgnoreCase)&&text.EndsWith("```"))text=text[7..^3].Trim();
        if(text.Length>5000)throw new IOException("Browser proposal is too long.");
        var p=JsonSerializer.Deserialize<BrowserProposal>(text,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("No proposal returned.");
        if(p.Action is not ("navigate" or "click" or "fill" or "read" or "done")||p.Target==null||p.Target.Length>500||(p.Value?.Length??0)>1000||(p.Reason?.Length??0)>500)
            throw new IOException("Unsupported or oversized browser proposal.");
        if(p.Action=="navigate"&&!ReviewBrowser.ValidUrl(p.Target,out _))throw new IOException("Invalid navigation target.");
        if(p.Action is "click" or "fill" && (string.IsNullOrWhiteSpace(p.Target)||p.Target.Contains(">>")||p.Target.Contains("javascript:",StringComparison.OrdinalIgnoreCase)))throw new IOException("Invalid element selector.");
        return p;
    }
    internal static void Check()
    {
        if(Parse("""{"action":"click","target":"#apply","reason":"Open result"}""").Action!="click")throw new Exception("Browser proposal parser failed.");
        try{Parse("""{"action":"evaluate","target":"alert(1)"}""");throw new Exception("Arbitrary browser script accepted.");}catch(IOException){}
        try{Parse("""{"action":"navigate","target":"file:///C:/test"}""");throw new Exception("File URL accepted.");}catch(IOException){}
    }
}
