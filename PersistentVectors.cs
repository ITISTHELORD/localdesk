using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalDesk;

internal static class PersistentVectors
{
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static string PathFor(string root,string folder) => Path.Combine(root,"document-index",Hash(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())+".json");
    sealed record Saved(string Model, Dictionary<string,float[]> Vectors);
    internal static Dictionary<string,float[]> Read(string path,string model)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>64L*1024*1024)return [];
            var saved=JsonSerializer.Deserialize<Saved>(File.ReadAllText(path));
            return saved?.Model==model && saved.Vectors is {Count:<=1200} && saved.Vectors.Values.All(v=>v is {Length:>0}&&v.All(float.IsFinite)) ? saved.Vectors : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
    internal static void Save(string path,string model,Dictionary<string,float[]> vectors)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=File.Create(temp))JsonSerializer.Serialize(stream,new Saved(model,vectors));
            if(new FileInfo(temp).Length<=64L*1024*1024)File.Move(temp,path,true);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    internal static void Check(string root)
    {
        var path=PathFor(root,root);
        Save(path,"model-a",new(){{Hash("example"),[1,2,3]}});
        if(Read(path,"model-a")[Hash("example")].Length!=3 || Read(path,"model-b").Count!=0)
            throw new Exception("Persistent vector cache failed.");
        File.WriteAllText(path,"""{"Model":"model-a","Vectors":{"bad":null}}""");
        if(Read(path,"model-a").Count!=0)throw new IOException("Invalid vector cache accepted.");
        File.WriteAllText(path,"""{"Model":"model-a","Vectors":null}""");
        if(Read(path,"model-a").Count!=0)throw new IOException("Invalid vector collection accepted.");
        File.Delete(path);
    }
}
