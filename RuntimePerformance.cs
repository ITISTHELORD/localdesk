using System.Text.Json;
namespace LocalDesk;
internal sealed record AliasProfile(string Origin,string Alias,string SourceDigest,string AliasDigest,int Context);
public sealed partial class OllamaClient
{
    internal string? RuntimeCacheRoot {get;set;}
    internal int KeepAliveMinutes {get;set;}=10;
    internal string KeepAlive => Math.Clamp(KeepAliveMinutes,0,120)+"m";
    bool readProfiles;
    void ReadProfiles()
    {
        if(readProfiles||RuntimeCacheRoot==null)return;readProfiles=true;
        try{
            var path=Path.Combine(RuntimeCacheRoot,"runtime-profiles.json");
            if(!File.Exists(path)||new FileInfo(path).Length>1_000_000)return;
            foreach(var r in JsonSerializer.Deserialize<List<AliasProfile>>(File.ReadAllText(path))??[])
                if(r is not null&&r.Context is >=4096 and <=262144&&r.Origin is {Length:>0 and <256}&&r.Alias?.StartsWith("localdesk-",StringComparison.Ordinal)==true&&r.SourceDigest is {Length:>0}&&r.AliasDigest is {Length:>0})
                    runtimeProfiles[(r.Origin,r.Alias)]=(r.SourceDigest,r.AliasDigest,r.Context);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
    }
    void SaveProfiles()
    {
        if(RuntimeCacheRoot==null||Http.BaseAddress?.IsLoopback!=true)return;
        var path=Path.Combine(RuntimeCacheRoot,"runtime-profiles.json");var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(RuntimeCacheRoot);
            File.WriteAllText(temp,JsonSerializer.Serialize(runtimeProfiles.Take(500).Select(p=>new AliasProfile(p.Key.Origin,p.Key.Alias,p.Value.SourceDigest,p.Value.AliasDigest,p.Value.Context))));
            File.Move(temp,path,true);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static bool IsWarm(IEnumerable<ResidentMemory>? residents,string runtime,int context)=>residents?.Any(r=>r.Name.Equals(runtime,StringComparison.OrdinalIgnoreCase)&&r.Context==context&&r.Bytes>0)==true;
}
