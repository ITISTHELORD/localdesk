using System.Security.Cryptography;
using System.Text.Json;

namespace LocalDesk;

internal sealed record ReviewedEdit(string Relative,string? BeforeHash,string? AfterHash,bool Undone=false);
internal sealed record ReviewedEditRun(string Id,string Source,string Backup,DateTimeOffset AppliedAt,List<ReviewedEdit> Files)
{
    public override string ToString()=>$"{AppliedAt.ToLocalTime():g}: {Files.Count} reviewed changes, {Files.Count(f=>f.Undone)} undone";
}

internal static class EditPreviewUndo
{
    static string DirectoryPath(string data)=>Path.Combine(data,"reviewed-branch-edits");
    static string PathFor(string data,string id)
    {
        if(id.Length!=32||!Guid.TryParseExact(id,"N",out _))throw new IOException("Invalid edit run identifier.");
        return Path.Combine(DirectoryPath(data),id+".json");
    }
    static string ScopedFile(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Contains(':'))throw new IOException("Invalid saved edit path.");
        var file=Path.GetFullPath(relative,root);
        if(WorkspaceScope.RelativeFile(root,file) is not { } inner||inner=="."||WorkspaceScope.HasReparsePoint(file))
            throw new IOException("This path is outside the project or linked.");
        return file;
    }
    static string? HashFile(string path)
    {
        if(Directory.Exists(path))throw new IOException("A folder now uses this path.");
        if(!File.Exists(path)) return null;
        using var s=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(s.Length>1024*1024)throw new IOException("The file exceeds the review limit.");
        return Convert.ToHexString(SHA256.HashData(s));
    }
    static void CheckBackupRoot(string data,ReviewedEditRun item)
    {
        var backupRoot=Path.Combine(data,"branch-backups");
        if(WorkspaceScope.RelativeFile(backupRoot,item.Backup) is not { } rel||rel=="."||
           WorkspaceScope.HasReparsePoint(item.Backup))
            throw new IOException("The original snapshot isn't in the local backup directory.");
    }

    internal static void Record(string data,ReviewedEditRun item)
    {
        CheckBackupRoot(data,item);
        Directory.CreateDirectory(DirectoryPath(data));
        string path=PathFor(data,item.Id);
        if(WorkspaceScope.HasReparsePoint(path))throw new IOException("The edit journal points through a link.");
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(item));File.Move(tmp,path,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }

    internal static IReadOnlyList<ReviewedEditRun> List(string data,string source)
    {
        if(!Directory.Exists(DirectoryPath(data))||WorkspaceScope.HasReparsePoint(DirectoryPath(data)))return [];
        var runs=new List<ReviewedEditRun>();
        foreach(string file in Directory.EnumerateFiles(DirectoryPath(data),"*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(120))
        {
            try
            {
                if(WorkspaceScope.HasReparsePoint(file)||new FileInfo(file).Length>262144)continue;
                if(JsonSerializer.Deserialize<ReviewedEditRun>(File.ReadAllText(file)) is {} item&&
                   item.Source.Equals(source,StringComparison.OrdinalIgnoreCase)&&item.Files.Any(f=>!f.Undone)&&
                   Path.GetFileNameWithoutExtension(file).Equals(item.Id,StringComparison.Ordinal))
                {CheckBackupRoot(data,item);runs.Add(item);}
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
        }
        return runs;
    }

    static void CheckEntry(ReviewedEditRun run,ReviewedEdit file)
    {
        if(file.Undone)throw new IOException("This edit is already undone.");
        if(file.BeforeHash==null&&file.AfterHash==null)throw new IOException("Invalid undo entry.");
        string target=ScopedFile(run.Source,file.Relative);
        if(HashFile(target)!=file.AfterHash)throw new IOException(file.Relative+" was changed later. Undo is blocked to protect it.");
        if(file.BeforeHash!=null&&HashFile(ScopedFile(run.Backup,file.Relative))!=file.BeforeHash)
            throw new IOException("The original backup for "+file.Relative+" is missing or changed.");
    }

    internal static void Validate(string data,ReviewedEditRun run)
    {
        CheckBackupRoot(data,run);
        foreach(var file in run.Files.Where(x=>!x.Undone))CheckEntry(run,file);
    }

    internal static void UndoEntry(string data,ReviewedEditRun run,ReviewedEdit file)
    {
        CheckBackupRoot(data,run);
        CheckEntry(run,file);
        string target=ScopedFile(run.Source,file.Relative);
        string parent=Path.GetDirectoryName(target)!;
        if(!Directory.Exists(parent))throw new IOException("The original directory is missing.");
        string temp=Path.Combine(parent,".localdesk-restore-"+Guid.NewGuid().ToString("N"));
        string displaced=temp+".previous";
        try
        {
            if(file.BeforeHash!=null)
            {
                File.Copy(ScopedFile(run.Backup,file.Relative),temp,false);
                if(HashFile(temp)!=file.BeforeHash)throw new IOException("The backup changed during undo.");
            }
            if(HashFile(target)!=file.AfterHash)throw new IOException("The project changed during undo.");
            if(file.AfterHash==null){File.Move(temp,target,false);return;}
            if(file.BeforeHash==null)File.Move(target,displaced,false);
            else File.Replace(temp,target,displaced);
            if(HashFile(displaced)==file.AfterHash){File.Delete(displaced);return;}
            if(file.BeforeHash==null&&!File.Exists(target))File.Move(displaced,target,false);
            else if(file.BeforeHash!=null&&HashFile(target)==file.BeforeHash)File.Replace(displaced,target,null);
            if(File.Exists(displaced))throw new IOException("Concurrent change preserved at "+displaced+".");
            throw new IOException("The project changed during undo and that change was restored.");
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    internal static void SelfCheck(string root)
    {
        var fixture=Directory.CreateDirectory(Path.Combine(root,"reviewed-edit-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Directory.CreateDirectory(Path.Combine(fixture,"original")).FullName;
        var branch=Directory.CreateDirectory(Path.Combine(fixture,"branch")).FullName;
        string original="a\r\nKeep\r\nb\r\n", proposed="A\r\nKeep\r\nB\r\n";
        var before=System.Text.Encoding.UTF8.GetBytes(original);var after=System.Text.Encoding.UTF8.GetBytes(proposed);
        File.WriteAllBytes(Path.Combine(source,"scene.txt"),before);File.WriteAllBytes(Path.Combine(branch,"scene.txt"),after);
        var plan=TextEditPreview.Create(before,after);
        if(plan.Hunks.Count!=2||System.Text.Encoding.UTF8.GetString(plan.Select(new HashSet<int>{0}).Content)!="A\r\nKeep\r\nb\r\n")
            throw new IOException("Independent edits were not preserved.");
        if(!plan.Select(new HashSet<int>{0,1}).Content.SequenceEqual(after))throw new IOException("Whole UTF-8/CRLF reconstruction failed.");
        var selected=plan.Select(new HashSet<int>{0});
        var backup=Path.Combine(fixture,"branch-backups","synthetic");
        var origin=new BranchOrigin(source,new Dictionary<string,string>{{"scene.txt",selected.BeforeHash}});
        var merge=new MergeFile("scene.txt",selected.BeforeHash,selected.BranchHash,null);
        var outcome=BranchApply.Apply(branch,origin,merge,backup,selected);
        if(File.ReadAllText(Path.Combine(source,"scene.txt"))!="A\r\nKeep\r\nb\r\n")throw new IOException("Selected hunks were not applied.");
        var run=new ReviewedEditRun(Guid.NewGuid().ToString("N"),source,backup,DateTimeOffset.UtcNow,[new ReviewedEdit("scene.txt",merge.Before,outcome)]);
        Record(fixture,run);
        if(List(fixture,source).Count!=1||List(fixture,branch).Count!=0)throw new IOException("Review history leaked between projects.");
        File.WriteAllText(Path.Combine(source,"scene.txt"),"later change");
        try{Validate(fixture,run);throw new InvalidOperationException("Accepted intervening edits.");}catch(IOException){}
        if(File.ReadAllText(Path.Combine(source,"scene.txt"))!="later change")throw new IOException("Intervening changes were overwritten.");
        File.WriteAllBytes(Path.Combine(source,"scene.txt"),selected.Content);
        Validate(fixture,run);UndoEntry(fixture,run,run.Files[0]);
        if(!File.ReadAllBytes(Path.Combine(source,"scene.txt")).SequenceEqual(before))throw new IOException("Original bytes were not restored.");
        File.WriteAllText(Path.Combine(root,"edit-preview-check.txt"),"PASS: hunk selection, per-project run archive, blocked stale undo, exact UTF-8/CRLF restoration.");
    }
}
