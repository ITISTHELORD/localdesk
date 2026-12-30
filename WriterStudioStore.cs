using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace LocalDesk;

internal sealed record WriterPad(string Text,string Folder,string Exercise,string? Model,string Revision);
internal sealed record WriterTrial(string Model,string Digest,string Text,double Seconds,double? Rate,long? PeakBytes,long? PeakRam,long? PeakVram)
{
    internal string Metrics {
        get {
            string Size(long bytes)=>$"{bytes/1073741824d:F2} GiB";
            string memory=PeakRam is {} ram && PeakVram is {} vram?$"peak RAM {Size(ram)} · VRAM {Size(vram)}":
                PeakBytes is {} total?$"peak allocation {Size(total)}":"allocation unavailable";
            return $"{Seconds:F1} s · "+(Rate is {} rate?$"{rate:F1} tok/s":"rate unavailable")+" · "+memory;
        }
    }
}

internal sealed class WriterStudioStore(string root)
{
    string DraftPath=>Path.Combine(root,"writer-recovery.json");
    string VotesPath=>Path.Combine(root,"writer-choices.sqlite");
    internal WriterPad? ReadPad()=>File.Exists(DraftPath)?JsonSerializer.Deserialize<WriterPad>(File.ReadAllText(DraftPath))
        ??throw new IOException("Writing recovery file is unreadable."):null;

    internal void UpdatePad(string? expected,WriterPad? next)
    {
        Directory.CreateDirectory(root);
        using var guard=new FileStream(DraftPath+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        if(ReadPad()?.Revision!=expected)throw new IOException("Another window updated the recovered draft. Reopen Writer’s Space in a fresh session to use that version.");
        if(next==null){File.Delete(DraftPath);return;}
        string temp=DraftPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,next);file.Flush(true);}
            File.Move(temp,DraftPath,true);
        }finally{File.Delete(temp);}
    }

    SqliteConnection OpenVotes(){
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=VotesPath}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS votes (comparison TEXT PRIMARY KEY, task TEXT NOT NULL, model TEXT NOT NULL, digest TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS trials (comparison TEXT NOT NULL, task TEXT NOT NULL, model TEXT NOT NULL, digest TEXT NOT NULL,
                utc INTEGER NOT NULL, seconds REAL NOT NULL, rate REAL, peak INTEGER, ram INTEGER, vram INTEGER, PRIMARY KEY(comparison,model));
            CREATE INDEX IF NOT EXISTS trial_task ON trials(task,utc DESC);
            """;
        cmd.ExecuteNonQuery();return db;
    }
    internal void SaveTrials(string comparison,string task,IReadOnlyList<WriterTrial> trials){
        if(trials.Count!=2||trials[0].Model==trials[1].Model)throw new ArgumentException("Expected a complete pair.");
        using var db=OpenVotes();using var tx=db.BeginTransaction();
        long now=DateTime.UtcNow.Ticks;
        foreach(var trial in trials){
            using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.CommandText="INSERT OR REPLACE INTO trials VALUES ($c,$t,$m,$d,$utc,$s,$r,$p,$ram,$v)";
            cmd.Parameters.AddWithValue("$c",comparison);cmd.Parameters.AddWithValue("$t",task);
            cmd.Parameters.AddWithValue("$m",trial.Model);cmd.Parameters.AddWithValue("$d",trial.Digest);
            cmd.Parameters.AddWithValue("$utc",now);cmd.Parameters.AddWithValue("$s",trial.Seconds);
            cmd.Parameters.AddWithValue("$r",(object?)trial.Rate??DBNull.Value);
            cmd.Parameters.AddWithValue("$p",(object?)trial.PeakBytes??DBNull.Value);
            cmd.Parameters.AddWithValue("$ram",(object?)trial.PeakRam??DBNull.Value);
            cmd.Parameters.AddWithValue("$v",(object?)trial.PeakVram??DBNull.Value);cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    internal Dictionary<(string,string),WriterTrial> Latest(string task){
        var result=new Dictionary<(string,string),WriterTrial>();
        if(!File.Exists(VotesPath))return result;
        using var db=OpenVotes();using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT model,digest,seconds,rate,peak,ram,vram FROM
              (SELECT *,ROW_NUMBER() OVER (PARTITION BY model,digest ORDER BY utc DESC) AS position FROM trials WHERE task=$task)
            WHERE position=1
            """;
        cmd.Parameters.AddWithValue("$task",task);using var r=cmd.ExecuteReader();
        while(r.Read()){
            string model=r.GetString(0),digest=r.GetString(1);
            result[(model,digest)]=new(model,digest,"",r.GetDouble(2),r.IsDBNull(3)?null:r.GetDouble(3),
                r.IsDBNull(4)?null:r.GetInt64(4),r.IsDBNull(5)?null:r.GetInt64(5),r.IsDBNull(6)?null:r.GetInt64(6));
        }
        return result;
    }
    internal void Vote(string comparison,string task,WriterTrial trial){
        using var db=OpenVotes();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO votes VALUES ($id,$task,$model,$digest) ON CONFLICT(comparison) DO UPDATE SET model=excluded.model,digest=excluded.digest";
        cmd.Parameters.AddWithValue("$id",comparison);cmd.Parameters.AddWithValue("$task",task);
        cmd.Parameters.AddWithValue("$model",trial.Model);cmd.Parameters.AddWithValue("$digest",trial.Digest);cmd.ExecuteNonQuery();
    }
    internal Dictionary<(string,string),int> Counts(string task){
        var result=new Dictionary<(string,string),int>();
        if(!File.Exists(VotesPath))return result;
        using var db=OpenVotes();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT model,digest,COUNT(*) FROM votes WHERE task=$task GROUP BY model,digest";
        cmd.Parameters.AddWithValue("$task",task);using var reader=cmd.ExecuteReader();
        while(reader.Read())result[(reader.GetString(0),reader.GetString(1))]=reader.GetInt32(2);
        return result;
    }
}
