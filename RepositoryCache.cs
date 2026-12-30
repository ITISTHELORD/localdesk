using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record IndexedSource(long Bytes,DateTime Modified,string[] Lines);
internal static class RepositoryCache
{
    internal static string Location(string data,string root)=>Path.Combine(data,"repository-index",PersistentVectors.Hash(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())+".sqlite");
    internal static bool Allowed(string file)=>AllowedName(file) && !WorkspaceScope.HasReparsePoint(file);
    internal static bool AllowedName(string file)
    {
        var name=Path.GetFileName(file);
        return AttachedFiles.HasTextExtension(file)&&!name.StartsWith('.')&&!Regex.IsMatch(name,@"secret|credential|password|token|private.?key|\.min\.js$|\.lock$|^package-lock\.json$",RegexOptions.IgnoreCase);
    }
    static SqliteConnection Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var cmd=db.CreateCommand();cmd.CommandText="PRAGMA secure_delete=ON; CREATE TABLE IF NOT EXISTS sources(path TEXT PRIMARY KEY COLLATE NOCASE, bytes INTEGER, modified INTEGER, lines TEXT);";cmd.ExecuteNonQuery();return db;
    }
    internal static Dictionary<string,IndexedSource> Read(string path,string root)
    {
        var result=new Dictionary<string,IndexedSource>(StringComparer.OrdinalIgnoreCase);
        if(!File.Exists(path)||new FileInfo(path).Length>80L*1024*1024)return result;
        using var db=Open(path);using var cmd=db.CreateCommand();cmd.CommandText="SELECT path,bytes,modified,lines FROM sources LIMIT 4000";
        using var reader=cmd.ExecuteReader();while(reader.Read())
        {
            var relative=reader.GetString(0);if(Path.IsPathRooted(relative))continue;
            var file=Path.GetFullPath(Path.Combine(root,relative));if(WorkspaceScope.RelativeFile(root,file)==null||!File.Exists(file)||!Allowed(file))continue;
            var info=new FileInfo(file);if(info.Length!=reader.GetInt64(1)||info.LastWriteTimeUtc.Ticks!=reader.GetInt64(2))continue;
            var lines=JsonSerializer.Deserialize<string[]>(reader.GetString(3));if(lines!=null)result[file]=new(info.Length,info.LastWriteTimeUtc,lines);
        }
        return result;
    }
    internal static void Save(string path,string root,Dictionary<string,IndexedSource> documents,CancellationToken ct)
    {
        using var db=Open(path);using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="CREATE TEMP TABLE live(path TEXT PRIMARY KEY COLLATE NOCASE);";cmd.ExecuteNonQuery();
        foreach(var pair in documents)
        {
            ct.ThrowIfCancellationRequested();var rel=WorkspaceScope.RelativeFile(root,pair.Key);if(rel==null)continue;
            cmd.Parameters.Clear();cmd.CommandText="INSERT INTO live VALUES($p); SELECT count(*) FROM sources WHERE path=$p AND bytes=$b AND modified=$m;";
            cmd.Parameters.AddWithValue("$p",rel);cmd.Parameters.AddWithValue("$b",pair.Value.Bytes);cmd.Parameters.AddWithValue("$m",pair.Value.Modified.Ticks);
            if(Convert.ToInt32(cmd.ExecuteScalar())!=0)continue;
            cmd.CommandText="INSERT INTO sources VALUES($p,$b,$m,$l) ON CONFLICT(path) DO UPDATE SET bytes=excluded.bytes,modified=excluded.modified,lines=excluded.lines;";
            cmd.Parameters.AddWithValue("$l",JsonSerializer.Serialize(pair.Value.Lines));cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();cmd.CommandText="DELETE FROM sources WHERE path NOT IN (SELECT path FROM live);";cmd.ExecuteNonQuery();tx.Commit();
    }
    internal static void Check(string data,CancellationToken ct)
    {
        RepositoryImpact.Check(data);NativeResponsePreview.Check();
        var root=Path.Combine(data,"repository-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var source=Path.Combine(root,"Example.cs");var secret=Path.Combine(root,"credentials.json");
        File.WriteAllText(source,"class RepositoryFixture {}");File.WriteAllText(secret,"RepositoryFixture");
        var first=new ProjectSearchIndex(root,data);if(first.Search("RepositoryFixture",ct).Count!=1)throw new Exception("Repository exclusions failed.");
        var second=new ProjectSearchIndex(root,data);if(second.Search("RepositoryFixture",ct).Count!=1||second.ReusedFiles!=1)throw new Exception("Repository cache reuse failed.");
        File.WriteAllText(source,"class UpdatedRepositoryFixture {}");if(new ProjectSearchIndex(root,data).Search("UpdatedRepositoryFixture",ct).Count!=1)throw new Exception("Repository refresh failed.");
        File.Delete(source);if(new ProjectSearchIndex(root,data).Search("UpdatedRepositoryFixture",ct).Count!=0)throw new Exception("Deleted source remained indexed.");
    }
}
