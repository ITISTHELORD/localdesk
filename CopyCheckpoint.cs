using System.Security.Cryptography;
using System.Text.Json;

namespace LocalDesk;

// One checkpoint per editable turn. Persist the before-image before committing each native edit.
// No directory scans, build outputs, chat transcripts or data are placed in the project.
internal sealed class CopyCheckpoint {
    internal sealed record Entry(string Relative,byte[]? Original,string Expected);
    internal sealed record Snapshot(string Owner,string Reply,string Request,string Project,CopyBuildNote? Previous,Entry[] Items);
    readonly Conversation chat;
    readonly string file,project;
    readonly ChatMessage reply;
    readonly string request;
    readonly CopyBuildNote? previous;
    readonly Dictionary<string,Entry> items=new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> Paths=>items.Keys;
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    internal CopyCheckpoint(string data,Conversation owner,ChatMessage message){
        _=new WorkingCopy(owner,data);
        if(owner.Messages.Count<2||owner.Messages[^1]!=message||message.Role!="assistant"||
            owner.Messages[^2].Role!="user"||message.ProjectUsed!=owner.Project||message.Work?.Chat!=owner.Id||
            !Guid.TryParseExact(message.Marker,"N",out _))throw new IOException("This checkpoint belongs to a different request.");
        chat=owner;project=owner.Project;reply=message;request=owner.Messages[^2].Marker;previous=owner.LastCopyBuild;
        file=Path.Combine(data,"copy-history",owner.Id,message.Marker+".json");
        if(WorkspaceScope.HasReparsePoint(file))throw new IOException("Checkpoint location unavailable.");
    }
    string Resolve(string relative){
        string path=BasaltNativeTools.Resolve(project,relative);
        if(!BasaltNativeTools.TextFile(path)||!AttachedFiles.HasTextExtension(path)||!Directory.Exists(Path.GetDirectoryName(path))||
            Directory.Exists(path)||relative.Split('/','\\').Contains("."))throw new IOException("Unsafe checkpoint path.");
        return path;
    }
    internal void Capture(string full,byte[]? before,byte[] after){
        string rel=Path.GetRelativePath(project,full);
        if(chat.Project!=project||chat.Messages[^1]!=reply||!string.Equals(Resolve(rel),full,StringComparison.OrdinalIgnoreCase)||
            before?.Length>131072||after.Length>131072)throw new IOException("Copy changed before checkpoint.");
        if(items.TryGetValue(rel,out var old)){
            if(before==null||old.Expected!=Hash(before))throw new IOException("An edited file changed outside this run. Review the copy.");
            before=old.Original;
        }else if(items.Count>=WorkingCopy.Limit)throw new IOException("Copy checkpoint limit reached.");
        var replacement=new Entry(rel,before,Hash(after));
        var all=items.Values.Where(x=>!StringComparer.OrdinalIgnoreCase.Equals(x.Relative,rel)).Append(replacement).ToArray();
        if(WorkspaceScope.HasReparsePoint(file))throw new IOException("Checkpoint folder changed.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(stream,new Snapshot(chat.Id,reply.Marker,request,project,previous,all));stream.Flush(true);
        }
        File.Move(tmp,file,items.Count!=0);
        items[rel]=replacement;reply.Work!.Restorable=true;
    }
    static void Replace(string full,byte[]? content,byte[]? expected){
        bool exists=File.Exists(full);
        if(WorkspaceScope.HasReparsePoint(full)||exists!=(expected!=null)||
            exists&&(new FileInfo(full).Length>131072||!File.ReadAllBytes(full).AsSpan().SequenceEqual(expected)))
            throw new IOException("A file changed during restore. Check the working copy.");
        if(content==null){File.Delete(full);return;}
        string temp=full+".desk-"+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(content);stream.Flush(true);}
            if(WorkspaceScope.HasReparsePoint(full)||exists&&(new FileInfo(full).Length>131072||!File.ReadAllBytes(full).AsSpan().SequenceEqual(expected)))
                throw new IOException("A file changed before restore.");
            File.Move(temp,full,exists);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    (Snapshot Snapshot,List<(string Path,Entry Item,byte[] Current)> Changes) Prepare(){
        if(chat.Project!=project||chat.Messages.Count<2||chat.Messages[^1]!=reply||chat.Messages[^2].Marker!=request||
            WorkspaceScope.HasReparsePoint(file)||!File.Exists(file)||new FileInfo(file).Length>3*1024*1024)
            throw new IOException("Checkpoint unavailable. Review the current copy.");
        var snap=JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(file));
        if(snap==null||snap.Owner!=chat.Id||snap.Project!=project||snap.Request!=request||snap.Reply!=reply.Marker||
            snap.Items is not {Length:>0 and <=WorkingCopy.Limit})throw new IOException("Mismatched checkpoint.");
        var list=new List<(string,Entry,byte[])>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in snap.Items){
            var path=Resolve(entry.Relative);
            if(!paths.Add(path)||entry.Original?.Length>131072||!File.Exists(path)||new FileInfo(path).Length>131072)
                throw new IOException("A checkpoint file is unavailable. Nothing restored.");
            var bytes=File.ReadAllBytes(path);
            if(Hash(bytes)!=entry.Expected)throw new IOException("Changed since this turn: "+entry.Relative+". Nothing restored.");
            list.Add((path,entry,bytes));
        }
        return (snap,list);
    }
    internal string[] Preview()=>Prepare().Changes.Select(x=>(x.Item.Original==null?"Remove new file · ":"Restore · ")+x.Item.Relative).ToArray();
    internal void Undo(Action persist){
        var (snapshot,changes)=Prepare();
        var last=chat.Messages.TakeLast(2).ToArray();var priorBuild=chat.LastCopyBuild;
        var activity=chat.Activity.ToList();
        string? session=chat.AgentSession;
        // A recovery copy also keeps the *new* files, including files created by the model.
        using(var backup=new FileStream(file+"."+Guid.NewGuid().ToString("N")+".undo",FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(backup,new{messages=last,files=changes.Select(x=>new{x.Item.Relative,x.Current})});backup.Flush(true);
        }
        int done=0;
        try{
            foreach(var x in changes){Replace(x.Path,x.Item.Original,x.Current);done++;}
            chat.Messages.RemoveRange(chat.Messages.Count-2,2);
            chat.LastCopyBuild=snapshot.Previous;chat.AgentSession=null;
            chat.Activity.Clear();
            persist();
        }catch{
            if(chat.Messages.LastOrDefault()!=reply)chat.Messages.AddRange(last);
            chat.Activity=activity;chat.LastCopyBuild=priorBuild;chat.AgentSession=session;
            var failures=new List<string>();
            foreach(var x in changes.Take(done).Reverse()){
                try{Replace(x.Path,x.Current,x.Item.Original);}catch{failures.Add(x.Item.Relative);}
            }
            if(failures.Count>0)throw new IOException("Restore interrupted. Recovery backup retained. Inspect "+string.Join(", ",failures));
            throw;
        }
    }
}