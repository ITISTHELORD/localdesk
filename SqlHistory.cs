using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace LocalDesk;

// One independently updated row per conversation. Legacy JSON remains an untouched migration backup.
internal static class SqlHistory
{
    static SqliteConnection Open(string root)
    {
        Directory.CreateDirectory(root);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(root,"chats.sqlite"), Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS chats(id TEXT PRIMARY KEY, payload TEXT NOT NULL, position INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
        return db;
    }
    internal static List<Conversation> Load(string root)
    {
        using var db = Open(root);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key='initialized'";
        if (cmd.ExecuteScalar() == null)
        {
            var legacy = SafeHistory.Load(Path.Combine(root,"chats.json"));
            Save(root, legacy);
            return legacy;
        }
        cmd.CommandText = "SELECT payload FROM chats ORDER BY position";
        using var reader = cmd.ExecuteReader();
        var result = new List<Conversation>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<Conversation>(reader.GetString(0))
            ?? throw new InvalidDataException("A saved chat is unreadable. Database preserved."));
        reader.Close();
        try { var backup=Path.Combine(root,"history-backups","latest.sqlite"); if(!File.Exists(backup)||File.GetLastWriteTimeUtc(backup).Date<DateTime.UtcNow.Date)Backup(root,backup); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException) { }
        return result;
    }
    internal static void Save(string root, List<Conversation> chats)
    {
        using var db = Open(root);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "CREATE TEMP TABLE live_ids(id TEXT PRIMARY KEY)";
        cmd.ExecuteNonQuery();
        for (int i=0;i<chats.Count;i++)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO live_ids VALUES($id); INSERT INTO chats(id,payload,position) VALUES($id,$payload,$pos) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload,position=excluded.position WHERE chats.payload<>excluded.payload OR chats.position<>excluded.position;";
            cmd.Parameters.AddWithValue("$id",chats[i].Id);
            cmd.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(chats[i]));
            cmd.Parameters.AddWithValue("$pos",i);
            cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM chats WHERE id NOT IN (SELECT id FROM live_ids); INSERT OR IGNORE INTO meta VALUES('initialized','1');";
        cmd.ExecuteNonQuery(); tx.Commit();
    }
    internal static void SaveOne(string root,Conversation chat,int position)
    {
        using var db=Open(root);using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO chats(id,payload,position) VALUES($id,$payload,$pos) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload,position=excluded.position WHERE chats.payload<>excluded.payload OR chats.position<>excluded.position;";
        cmd.Parameters.AddWithValue("$id",chat.Id);cmd.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(chat));cmd.Parameters.AddWithValue("$pos",position);cmd.ExecuteNonQuery();
    }
    internal static void Backup(string root,string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var source=Open(root))
            using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Pooling=false}.ToString()))
            {
                copy.Open(); source.BackupDatabase(copy);
                using var check=copy.CreateCommand();check.CommandText="PRAGMA integrity_check";
                if(!string.Equals(check.ExecuteScalar()?.ToString(),"ok",StringComparison.OrdinalIgnoreCase))throw new IOException("Backup integrity check failed.");
                check.CommandText="PRAGMA journal_mode=DELETE";check.ExecuteScalar();
            }
            File.Move(temp,target,true);
        }
        finally {foreach(var path in new[]{temp,temp+"-wal",temp+"-shm"})if(File.Exists(path))File.Delete(path);}
    }
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"sql-history-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var legacy=Path.Combine(dir,"chats.json");
        var first=new Conversation {Title="Legacy",Messages=[new ChatMessage{Text="Original content"}]};
        SafeHistory.Save(legacy,[first]); var original=File.ReadAllText(legacy);
        var chats=Load(dir);
        if(chats.Single().Messages.Single().Text!="Original content")throw new Exception("SQLite migration failed.");
        chats[0].Title="Updated"; chats.Add(new Conversation{Title="New"});
        Save(dir,chats);
        if(Load(dir).Count!=2||Load(dir)[0].Title!="Updated"||File.ReadAllText(legacy)!=original)
            throw new Exception("SQLite history save or legacy preservation failed.");
        chats[0].Title="Single record";SaveOne(dir,chats[0],0);
        if(Load(dir)[0].Title!="Single record"||Load(dir)[1].Title!="New")throw new Exception("Single chat save failed.");
        var backup=Path.Combine(dir,"history-backups","manual.sqlite");Backup(dir,backup);
        using(var verify=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=backup,Pooling=false}.ToString())){verify.Open();using var cmd=verify.CreateCommand();cmd.CommandText="SELECT count(*) FROM chats";if(Convert.ToInt32(cmd.ExecuteScalar())!=2)throw new Exception("History backup failed.");}
        Save(dir,[]);
        if(Load(dir).Count!=0)throw new Exception("Deleted chats reappeared after migration.");
    }
}
