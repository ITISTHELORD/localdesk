using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace LocalDesk;
// A durable uncertainty marker, not a record of tool arguments or a result cache.
internal static class McpCallJournal
{
    static JsonNode? Canonical(JsonNode? n)=>n switch{
        JsonObject o=>new JsonObject(o.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>KeyValuePair.Create(x.Key,Canonical(x.Value)))),
        JsonArray a=>new JsonArray(a.Select(Canonical).ToArray()),_=>n?.DeepClone()
    };
    internal static string Key(string endpoint,string tool,JsonObject args)=>PersistentVectors.Hash(JsonSerializer.Serialize(new[]{endpoint,tool,Canonical(args)!.ToJsonString()}));
    static string Marker(string root,string key){
        if(key.Length!=64||!key.All(Uri.IsHexDigit))throw new IOException("Invalid call identity.");
        return Path.Combine(root,"mcp-uncertain",key+".pending");
    }
    internal static int CountPending(string root){
        try{
            var dir=Path.Combine(root,"mcp-uncertain");
            return Directory.Exists(dir)?Directory.EnumerateFiles(dir,"*.pending").Take(1001).Count():0;
        }catch(IOException){return -1;}catch(UnauthorizedAccessException){return -1;}
    }
    internal static bool Pending(string root,string key)=>File.Exists(Marker(root,key));
    internal static void Begin(string root,string key){
        var path=Marker(root,key);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var owner=Process.GetCurrentProcess();
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var bytes=System.Text.Encoding.UTF8.GetBytes(owner.Id+"|"+owner.StartTime.ToUniversalTime().Ticks);
        f.Write(bytes);f.Flush(true);
    }
    internal static void Complete(string root,string key)=>File.Delete(Marker(root,key));
    internal static void Acknowledge(string root,string key){
        var path=Marker(root,key);
        if(!File.Exists(path))return;
        var owner=File.ReadAllText(path).Split('|');
        if(owner.Length==2&&int.TryParse(owner[0],out int pid)&&long.TryParse(owner[1],out long ticks)&&pid!=Environment.ProcessId){
            try{using var p=Process.GetProcessById(pid);if(!p.HasExited&&p.StartTime.ToUniversalTime().Ticks==ticks)throw new IOException("The originating LocalDesk process is still running. Inspect it before clearing this marker.");}
            catch(ArgumentException){}
        }
        Complete(root,key);
    }
    internal static void Check(string root){
        string dir=Path.Combine(root,"mcp-journal-"+Guid.NewGuid().ToString("N"));
        try{
            var a=JsonNode.Parse("""{"b":2,"a":{"z":1,"x":2}}""")!.AsObject();
            var b=JsonNode.Parse("""{"a":{"x":2,"z":1},"b":2}""")!.AsObject();
            var key=Key("http://127.0.0.1:1/mcp","read",a);
            if(key!=Key("http://127.0.0.1:1/mcp","read",b)||key==Key("http://127.0.0.1:2/mcp","read",b))throw new IOException("Call identity fixture.");
            Begin(dir,key);if(CountPending(dir)!=1||!Pending(dir,key))throw new IOException("Durable call marker missing.");
            bool blocked=false;try{Begin(dir,key);}catch(IOException){blocked=true;}
            if(!blocked)throw new IOException("Duplicate dispatch was not blocked.");
            Acknowledge(dir,key);Begin(dir,key);Complete(dir,key);
            if(Pending(dir,key)||CountPending(dir)!=0)throw new IOException("Completed call marker retained.");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
