using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
namespace LocalDesk;

// A selected archive becomes a new source folder, never a set of writes into an existing tree.
internal sealed class SourceSet
{
    internal const int MaxFiles=8192,MaxBytes=128*1024*1024,MaxMember=1024*1024;
    internal string Root {get;}
    internal int Count{get;private set;}
    internal int Skipped{get;private set;}
    long bytes;
    readonly HashSet<string> paths=new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationToken ct;
    readonly List<string> created=[];
    readonly List<string> dirs=[];
    SourceSet(string destination,CancellationToken cancel){
        ct=cancel;
        if(!Directory.Exists(destination)||!Path.IsPathFullyQualified(destination)||destination.StartsWith(@"\\")||WorkspaceScope.HasReparsePoint(destination))
            throw new IOException("Choose a regular local destination folder.");
        Root=Path.Combine(destination,"LocalDesk source "+DateTime.Now.ToString("yyyy-MM-dd HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
        if(Path.Exists(Root))throw new IOException("Choose a fresh destination.");
    }
    internal static bool Allowed(string name){
        if(name.Contains('\\')||!QwenZip.Safe(name))return false;
        return !name.Split('/').Any(s=>s.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Regex.IsMatch(s,@"^(?:CON|AUX|PRN|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\s*\.|$)",RegexOptions.IgnoreCase));
    }
    internal void Add(string name,long length,Stream stream){
        ct.ThrowIfCancellationRequested();
        if(!Allowed(name)||length<1||length>MaxMember){Skipped++;return;}
        var file=Path.GetFullPath(name,Root);
        if(WorkspaceScope.RelativeFile(Root,file)==null||WorkspaceScope.HasReparsePoint(file)||!paths.Add(file))throw new IOException("Unsafe or duplicate destination in source selection.");
        if(Count>=MaxFiles||bytes+length>MaxBytes)throw new IOException("Source import exceeds 8,192 files or 128 MiB. Choose a smaller project.");
        var body=new byte[checked((int)length)];stream.ReadExactly(body);
        if(stream.ReadByte()!=-1)throw new IOException("A source member changed size.");
        if(Array.IndexOf(body,(byte)0)>=0){Skipped++;return;}
        try{new UTF8Encoding(false,true).GetCharCount(body);}catch(DecoderFallbackException){Skipped++;return;}
        var parent=Path.GetDirectoryName(file)!;
        var missing=new Stack<string>();
        for(string? d=parent;d!=null&&!Directory.Exists(d);d=Path.GetDirectoryName(d))missing.Push(d);
        while(missing.TryPop(out var dir)){
            if(WorkspaceScope.HasReparsePoint(dir))throw new IOException("Linked directory in import.");
            Directory.CreateDirectory(dir);dirs.Add(dir);
        }
        if(WorkspaceScope.HasReparsePoint(file))throw new IOException("Linked file in import.");
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        created.Add(file);output.Write(body);Count++;bytes+=length;
    }
    internal static SourceSet Import(string[] files,string parent,CancellationToken token){
        if(files.Length is <1 or >100)throw new IOException("Choose up to 100 files or archives.");
        var batch=new SourceSet(parent,token);
        try{
            int id=0;
            foreach(string path in files){
                token.ThrowIfCancellationRequested();id++;
                if(!Path.IsPathFullyQualified(path)||!File.Exists(path)||path.StartsWith(@"\\")||WorkspaceScope.HasReparsePoint(path))throw new IOException("Choose regular local files.");
                if(QwenZip.Supports(path)){
                    var zip=new QwenZip(path,token);
                    var prefix=files.Length==1?"":id+"-"+Path.GetFileNameWithoutExtension(path)+"/";
                    zip.ImportInto(batch,prefix,token);
                }else{
                    using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    batch.Add(Path.GetFileName(path),f.Length,f);
                }
            }
            if(batch.Count==0)throw new IOException("No eligible UTF-8 source files. Select source files or a ZIP or 7z containing source.");
            return batch;
        }catch{
            // Roll back only entries created in this attempt. Never delete an existing tree.
            foreach(var file in batch.created.AsEnumerable().Reverse())try{if(!WorkspaceScope.HasReparsePoint(file))File.Delete(file);}catch{}
            foreach(var dir in batch.dirs.AsEnumerable().Reverse())try{if(!WorkspaceScope.HasReparsePoint(dir))Directory.Delete(dir,false);}catch{}
            throw;
        }
    }
    internal void Skip(int count)=>Skipped+=count;
}
internal sealed partial class QwenZip
{
    internal void ImportInto(SourceSet batch,string prefix,CancellationToken ct){
        var selected=Entries.Where(e=>e.Size<=SourceSet.MaxMember&&SourceSet.Allowed(prefix+e.Name)).ToArray();
        batch.Skip(Skipped+Entries.Length-selected.Length);
        if(selected.Length==0)return;
        if(selected.Length>SourceSet.MaxFiles||selected.Sum(e=>e.Size)>SourceSet.MaxBytes)throw new IOException("Choose an archive below 8,192 source files and 128 MiB of text.");
        using var guard=Open();
        if(IsSeven(path)){
            int seen=0;
            SevenArchive.Scan(path,selected,(e,b)=>{
                if(b==null||b.Length!=e.Size)throw new IOException("Incomplete archive entry.");
                using var f=new MemoryStream(b,false);
                batch.Add(prefix+e.Name,e.Size,f);seen++;
            },ct);
            if(seen!=selected.Length)throw new IOException("Incomplete 7z source set.");
        }else{
            using var zip=new ZipArchive(guard,ZipArchiveMode.Read);
            foreach(var e in selected){
                ct.ThrowIfCancellationRequested();var current=zip.Entries[e.Index];
                if(current.FullName.Replace('\\','/')!=e.Name||current.Length!=e.Size)throw new IOException("Archive changed.");
                using var f=current.Open();batch.Add(prefix+e.Name,e.Size,f);
            }
        }
    }
}
