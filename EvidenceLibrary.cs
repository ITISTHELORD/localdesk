using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalDesk;

internal sealed record LibrarySource(string Folder,string Relative,int Line,int Part,string Location,string Text);
internal sealed record LibraryRefresh(int Changed,int Unchanged,int Removed,int Skipped,int Partial,int Unsupported,bool Limited)
{
    internal string Summary=>$"{Changed} indexed, {Unchanged} unchanged, {Removed} removed, {Skipped} unreadable, {Partial} partially indexed, {Unsupported} unsupported."+(Limited?" Folder exceeds scan limits.":"");
}

internal sealed class EvidenceLibrary
{
    const int MaxFolders=12,MaxFiles=180,MaxEntries=6000,MaxPassages=600,MaxChars=180000;
    static readonly Regex Coordinates=new(@"^\[(Page \d+|Table \d+ row \d+)\]|^(sheet\d+ row \d+):",RegexOptions.IgnoreCase);
    static readonly Regex Words=new(@"[\p{L}\p{N}]+");
    static readonly string[] Stop=["the","and","for","about","what","when","where","who","which","this","that","with","can","you","did","does","are","was","were","how","from","have","find","show","named","name"];
    readonly string file,fallback,dataRoot;
    internal EvidenceLibrary(string root,string fallback)
    {
        file=Path.Combine(root,"evidence-library-v1.db");this.fallback=fallback;
        dataRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }
    SqliteConnection Open()
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false,DefaultTimeout=3}.ToString());
        try{
            db.Open();
            using var schema=Cmd(db,null,"""
               PRAGMA foreign_keys=ON;
               PRAGMA secure_delete=ON;
               CREATE TABLE IF NOT EXISTS folders (path TEXT COLLATE NOCASE PRIMARY KEY);
               CREATE TABLE IF NOT EXISTS files (
                 folder TEXT COLLATE NOCASE NOT NULL REFERENCES folders(path) ON DELETE CASCADE,
                 relative TEXT COLLATE NOCASE NOT NULL, stamp TEXT NOT NULL, outcome INTEGER NOT NULL,
                 PRIMARY KEY(folder,relative));
               CREATE VIRTUAL TABLE IF NOT EXISTS hits USING fts5(
                 folder UNINDEXED, relative UNINDEXED, line UNINDEXED, part UNINDEXED, location UNINDEXED,
                 body, filename, tokenize='unicode61 remove_diacritics 2');
               """);
            schema.ExecuteNonQuery();return db;
        }catch{db.Dispose();throw;}
    }
    static SqliteCommand Cmd(SqliteConnection db,SqliteTransaction? tx,string sql,params (string Name,object Value)[] p)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
        foreach(var (name,value) in p)cmd.Parameters.AddWithValue(name,value);
        return cmd;
    }
    static string Canonical(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    static bool Within(string root,string path)=>root.Equals(path,StringComparison.OrdinalIgnoreCase)||WorkspaceScope.RelativeFile(root,path)!=null;
    string Validate(string folder)
    {
        var path=Canonical(folder);
        if(WorkspaceScope.IsBroad(path,fallback)||path.StartsWith(@"\\",StringComparison.Ordinal)
            ||(OperatingSystem.IsWindows()&&new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            ||!Directory.Exists(path)||WorkspaceScope.HasReparsePoint(path)
            ||Within(dataRoot,path)||Within(path,dataRoot))
            throw new IOException("Choose a specific local folder, not a drive, linked folder, network share, or LocalDesk data folder.");
        return path;
    }
    internal string[] Folders()
    {
        if(!File.Exists(file))return [];
        using var db=Open();using var cmd=Cmd(db,null,"SELECT path FROM folders ORDER BY path COLLATE NOCASE;");
        using var rows=cmd.ExecuteReader();var list=new List<string>();
        while(rows.Read())list.Add(rows.GetString(0));
        return list.ToArray();
    }
    internal bool Enrolled(string folder)=>Folders().Any(path=>path.Equals(Canonical(folder),StringComparison.OrdinalIgnoreCase));
    internal string Add(string folder)
    {
        var path=Validate(folder);
        using var db=Open();using var tx=db.BeginTransaction();
        using var cmd=Cmd(db,tx,"SELECT path FROM folders;");
        using(var rows=cmd.ExecuteReader()){
            int count=0;
            while(rows.Read()){
                var existing=rows.GetString(0);count++;
                if(existing.Equals(path,StringComparison.OrdinalIgnoreCase))return existing;
                if(Within(existing,path)||Within(path,existing))throw new IOException("An indexed folder already contains, or is within, this folder.");
            }
            if(count>=MaxFolders)throw new IOException($"Up to {MaxFolders} folders can be indexed.");
        }
        using var add=Cmd(db,tx,"INSERT INTO folders(path) VALUES($folder);",("$folder",path));
        add.ExecuteNonQuery();tx.Commit();return path;
    }
    static void ClearHits(SqliteConnection db,SqliteTransaction tx,string folder,string? relative=null)
    {
        const string prefix="DELETE FROM hits WHERE folder=$folder COLLATE NOCASE";
        using var cmd=relative==null?Cmd(db,tx,prefix,("$folder",folder)):
            Cmd(db,tx,prefix+" AND relative=$file COLLATE NOCASE",("$folder",folder),("$file",relative));
        cmd.ExecuteNonQuery();
    }
    internal string[] IndexedFiles(string folder)
    {
        folder=Validate(folder);
        if(!File.Exists(file))return [];
        using var db=Open();using var cmd=Cmd(db,null,
            "SELECT relative FROM files WHERE folder=$folder AND outcome IN (0,1) ORDER BY relative COLLATE NOCASE;",
            ("$folder",folder));
        using var rows=cmd.ExecuteReader();var list=new List<string>();
        while(rows.Read())list.Add(rows.GetString(0));
        return list.ToArray();
    }
    internal LibrarySource[] ReadIndexedFile(string folder,string relative,CancellationToken ct,out bool partial)
    {
        folder=Validate(folder);
        if(!IndexedFiles(folder).Contains(relative,StringComparer.OrdinalIgnoreCase))
            throw new IOException("The chapter is not among the readable indexed files.");
        if(Path.IsPathRooted(relative)||!UniversalDocuments.Supported(relative))throw new IOException("Unsupported chapter type.");
        var path=Path.GetFullPath(Path.Combine(folder,relative));
        if(WorkspaceScope.RelativeFile(folder,path)==null||!Readable(path))throw new IOException("The selected chapter is missing or no longer safe to read.");
        var before=Stamp(path);var result=ReadPassages(folder,relative,ct,out partial);
        if(!Readable(path)||Stamp(path)!=before)throw new IOException("The selected chapter changed during the comparison.");
        return result;
    }
    internal void Remove(string folder)
    {
        using var db=Open();using var tx=db.BeginTransaction();ClearHits(db,tx,folder);
        using var cmd=Cmd(db,tx,"DELETE FROM folders WHERE path=$folder;",("$folder",folder));
        cmd.ExecuteNonQuery();tx.Commit();
        using var compact=Cmd(db,null,"VACUUM;");compact.ExecuteNonQuery();
    }
    static string Stamp(string path)
    {
        var info=new FileInfo(path);
        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{info.CreationTimeUtc.Ticks}";
    }
    static bool Readable(string path)=>UniversalDocuments.ReadablePath(path)&&!WorkspaceScope.HasReparsePoint(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.Offline);
    internal static LibrarySource[] ReadPassages(string folder,string relative,CancellationToken ct,out bool partial)
    {
        if(Path.IsPathRooted(relative))throw new IOException("Invalid source reference.");
        var path=Path.GetFullPath(Path.Combine(folder,relative));
        if(WorkspaceScope.RelativeFile(folder,path)==null||!Readable(path))throw new IOException("Source cannot be read safely.");
        bool native=UniversalDocuments.NativeFormat(path);string body;
        if(native){var doc=UniversalDocuments.Read(path,ct,MaxChars,locations:true);body=doc.Text;partial=!doc.Complete;}
        else{
            using var reader=new StreamReader(path);var chars=new char[MaxChars];
            int n=reader.ReadBlock(chars);body=new string(chars,0,n);partial=!reader.EndOfStream;
        }
        using var lines=new StringReader(body);
        var results=new List<LibrarySource>();
        var section="";int line=0,first=0,last=0;
        var block=new StringBuilder();
        void Flush()
        {
            if(block.Length==0)return;
            string range=first==last?$"line {first}":$"lines {first}-{last}";
            results.Add(new(folder,relative,first,0,range,block.ToString().TrimEnd()));block.Clear();
        }
        while(lines.ReadLine() is {} row)
        {
            ct.ThrowIfCancellationRequested();line++;
            if(results.Count>=MaxPassages){partial=true;break;}
            if(native)
            {
                var marker=Coordinates.Match(row);string location=section;
                if(marker.Success){
                    location=marker.Value.Trim('[',']',':');
                    if(location.StartsWith("Page ",StringComparison.OrdinalIgnoreCase))section=location;
                    row=row[marker.Length..];
                }
                if(string.IsNullOrWhiteSpace(row)||row.StartsWith("[No text extracted;",StringComparison.Ordinal))continue;
                location=location.Length>0?$"{location}, extracted line {line}":$"extracted line {line}";
                row=row.Trim();
                for(int offset=0;offset<row.Length;offset+=1400){
                    if(results.Count>=MaxPassages){partial=true;break;}
                    results.Add(new(folder,relative,line,offset/1400,location,row.Substring(offset,Math.Min(1400,row.Length-offset))));
                }
            }
            else
            {
                if(row.Length>800){
                    Flush();
                    for(int offset=0;offset<row.Length;offset+=800){
                        if(results.Count>=MaxPassages){partial=true;break;}
                        results.Add(new(folder,relative,line,offset/800,$"line {line}",row.Substring(offset,Math.Min(800,row.Length-offset))));
                    }
                    continue;
                }
                if(block.Length>0&&(row.Length==0||line-first>=8||block.Length+row.Length>1000))Flush();
                if(row.Trim().Length==0)continue;
                if(block.Length==0)first=line;
                last=line;block.AppendLine(row);
            }
        }
        if(results.Count<MaxPassages)Flush();else if(block.Length>0)partial=true;
        return results.ToArray();
    }
    internal LibraryRefresh Refresh(string folder,CancellationToken ct,bool rebuild=false)
    {
        folder=Validate(folder);
        using var db=Open();using var tx=db.BeginTransaction();
        using(var gate=Cmd(db,tx,"SELECT count(*) FROM folders WHERE path=$folder;",("$folder",folder)))
            if(Convert.ToInt32(gate.ExecuteScalar())!=1)throw new IOException("Select and add this folder before indexing it.");
        var known=new Dictionary<string,(string Stamp,int Outcome)>(StringComparer.OrdinalIgnoreCase);
        using(var cmd=Cmd(db,tx,"SELECT relative,stamp,outcome FROM files WHERE folder=$folder;",("$folder",folder)))
        using(var rows=cmd.ExecuteReader())while(rows.Read())known[rows.GetString(0)]=(rows.GetString(1),rows.GetInt32(2));

        var pending=new Stack<(string Path,int Depth)>();pending.Push((folder,0));
        var candidates=new List<string>();bool limited=false;int visits=0,failures=0,unsupported=0;
        var options=new EnumerationOptions{AttributesToSkip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint,IgnoreInaccessible=false};
        while(pending.TryPop(out var dir)&&!limited){
            ct.ThrowIfCancellationRequested();
            try{
                if(WorkspaceScope.HasReparsePoint(dir.Path))continue;
                foreach(var entry in new DirectoryInfo(dir.Path).EnumerateFileSystemInfos("*",options)){
                    ct.ThrowIfCancellationRequested();
                    if(++visits>MaxEntries){limited=true;break;}
                    if(entry is DirectoryInfo sub){
                        if(WorkspaceScope.Excluded.Contains(sub.Name))continue;
                        if(dir.Depth<8)pending.Push((sub.FullName,dir.Depth+1));
                        else failures++;
                    }else if(UniversalDocuments.Visible(entry.FullName)){
                        if(!UniversalDocuments.Supported(entry.FullName)){unsupported++;continue;}
                        if(candidates.Count>=MaxFiles){limited=true;break;}
                        candidates.Add(entry.FullName);
                    }
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){failures++;}
        }
        var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int changed=0,unchanged=0,skipped=failures,partial=0,removed=0;
        foreach(var path in candidates.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string rel=Path.GetRelativePath(folder,path);active.Add(rel);
            string stamp="";int outcome=2;LibrarySource[] passages=[];
            try{
                if(!Readable(path))throw new IOException("Unsupported or oversized source.");
                stamp=Stamp(path);
                if(!rebuild&&known.TryGetValue(rel,out var old)&&old.Stamp==stamp&&old.Outcome!=2){
                    unchanged++;if(old.Outcome==1)partial++;continue;
                }
                passages=ReadPassages(folder,rel,ct,out bool incomplete);
                if(!Readable(path)||Stamp(path)!=stamp)throw new IOException("The source changed while indexing.");
                outcome=passages.Length==0?2:incomplete?1:0;
            }catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is not OutOfMemoryException){passages=[];outcome=2;}
            ClearHits(db,tx,folder,rel);
            using(var meta=Cmd(db,tx,"INSERT OR REPLACE INTO files VALUES($f,$r,$s,$o);",("$f",folder),("$r",rel),("$s",stamp),("$o",outcome)))meta.ExecuteNonQuery();
            if(outcome==2){skipped++;continue;}
            if(outcome==1)partial++;
            using var row=Cmd(db,tx,"INSERT INTO hits VALUES($f,$r,$l,$p,$loc,$body,$name);",
                ("$f",folder),("$r",rel),("$l",0),("$p",0),("$loc",""),("$body",""),("$name",Path.GetFileName(rel)));
            foreach(var passage in passages){
                ct.ThrowIfCancellationRequested();row.Parameters["$l"].Value=passage.Line;row.Parameters["$p"].Value=passage.Part;
                row.Parameters["$loc"].Value=passage.Location;row.Parameters["$body"].Value=passage.Text;row.ExecuteNonQuery();
            }
            changed++;
        }
        // Never present missing or unscanned paths as freshly verified sources.
        foreach(var stale in known.Keys.Where(k=>!active.Contains(k))){
            ct.ThrowIfCancellationRequested();ClearHits(db,tx,folder,stale);
            using var remove=Cmd(db,tx,"DELETE FROM files WHERE folder=$f AND relative=$r;",("$f",folder),("$r",stale));
            remove.ExecuteNonQuery();removed++;
        }
        ct.ThrowIfCancellationRequested();tx.Commit();return new(changed,unchanged,removed,skipped,partial,unsupported,limited);
    }
    internal LibrarySource[] Find(string folder,string query,CancellationToken ct)
    {
        var terms=Words.Matches(query[..Math.Min(query.Length,2000)]).Select(m=>m.Value)
            .Where(s=>s.Length is >=2 and <=64&&!Stop.Contains(s,StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
        if(terms.Length==0||!File.Exists(file))return [];
        folder=Validate(folder);
        using var db=Open();
        using var cmd=Cmd(db,null,"""
            SELECT relative,line,part,location,body FROM hits 
            WHERE hits MATCH $query AND folder=$f COLLATE NOCASE
            ORDER BY bm25(hits,0,0,0,0,0,1.0,0.2), relative,line,part LIMIT 60;
            """,("$query",string.Join(" OR ",terms.Select(t=>"\""+t+"\""))),("$f",folder));
        using var rows=cmd.ExecuteReader();var results=new List<LibrarySource>();
        var seen=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        while(rows.Read()){
            ct.ThrowIfCancellationRequested();var rel=rows.GetString(0);
            if(seen.GetValueOrDefault(rel)>=3)continue;
            results.Add(new(folder,rel,rows.GetInt32(1),rows.GetInt32(2),rows.GetString(3),rows.GetString(4)));
            seen[rel]=seen.GetValueOrDefault(rel)+1;if(results.Count==16)break;
        }
        return results.ToArray();
    }
    internal string VerifySource(LibrarySource item,CancellationToken ct)
    {
        var folder=Validate(item.Folder);
        if(!Enrolled(folder)||Path.IsPathRooted(item.Relative))throw new IOException("That source is no longer in scope.");
        var path=Path.GetFullPath(Path.Combine(folder,item.Relative));
        if(WorkspaceScope.RelativeFile(folder,path)==null||!Readable(path))throw new IOException("The original source is unavailable.");
        var before=Stamp(path);var parts=ReadPassages(folder,item.Relative,ct,out _);
        if(!parts.Any(p=>p.Line==item.Line&&p.Part==item.Part&&p.Location==item.Location&&p.Text==item.Text)
            ||!Readable(path)||Stamp(path)!=before)throw new IOException("The source changed. Search again to refresh the citation.");
        return path;
    }
}
