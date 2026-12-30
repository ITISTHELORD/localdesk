using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalDesk;

// No new history store. Deleted chats, failed attempts, private attachments,
// old commands and previous grants cannot turn into project instructions.
internal static class ProjectMemory24
{
    internal sealed record Candidate(string Relative,string? Hash);
    static bool Same(string? a,string b)=>!string.IsNullOrWhiteSpace(a)&&
        Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b),StringComparison.OrdinalIgnoreCase);
    static bool Safe(string? rel)=>rel is {Length:>0 and <=160}&&!Path.IsPathRooted(rel)&&
        !rel.Contains(':')&&!rel.Any(char.IsControl)&&BasaltNativeTools.TextFile(rel)&&
        !rel.Split('/','\\').Any(s=>s.Length==0||BasaltNativeTools.Sensitive(s));

    // Take a small snapshot on the UI thread, before checking the files on a worker.
    internal static Candidate[] Snapshot(IEnumerable<Conversation> chats,Conversation current,string folder,string source){
        if(current.FromPhone||!current.UseRepositoryContext||!Same(current.Project,folder))return [];
        var candidates=new List<Candidate>();
        foreach(var c in chats.Where(c=>c.Id!=current.Id&&c.Mode=="agent"&&!c.FromPhone&&c.UseRepositoryContext&&
                    (Same(c.Project,folder)||c.BranchFolder==null&&Same(c.Project,source)))
                    .OrderByDescending(c=>c.Updated).Take(12)){
            foreach(var m in c.Messages.TakeLast(24).Reverse()){
                if(m.Role!="assistant"||!Same(m.ProjectUsed,c.Project)||!m.Successful||!string.IsNullOrEmpty(m.PauseReason)||
                    m.ProjectReferenceNames is {Length:>0}||m.Work is not {Failed:false} work||work.Chat!=c.Id)continue;
                foreach(var f in m.VerifiedFiles.Take(12)){
                    if(f.Undone||f.AfterHash is not {Length:64})continue;
                    string? rel=Path.IsPathRooted(f.Path)?WorkspaceScope.RelativeFile(c.Project,f.Path):f.Path;
                    if(Safe(rel))candidates.Add(new(rel!,f.AfterHash));
                }
                if(m.ReadOnlyAudit)
                    foreach(var rel in (m.ProjectReadNames??[]).Concat(work.Sources).Take(8))
                        if(Safe(rel))candidates.Add(new(rel,null));
                if(candidates.Count>=48)break;
            }
            if(candidates.Count>=48)break;
        }
        return candidates.ToArray();
    }

    internal static string Render(Candidate[] snapshot,string root,string source,string data,string query,CancellationToken ct){
        var terms=Regex.Matches(query[..Math.Min(query.Length,1600)],@"[a-zA-Z0-9_]{4,60}")
            .Select(m=>m.Value.Replace("_","").ToLowerInvariant()).Where(s=>s.Length>=4&&s is not
                ("please" or "with" or "this" or "that" or "file" or "files" or "test" or "tests" or "from" or "make" or "project" or "source"))
            .Distinct().Take(14).ToArray();
        if(terms.Length==0)return "";
        int Rank(string text){
            var value=text.Replace("_","").Replace("-","").ToLowerInvariant();
            return terms.Count(value.Contains);
        }
        // Accepted changes may come from any working copy of this exact project.
        // Only the active root is ever used to open code.
        var candidates=EditPreviewUndo.List(data,source).OrderByDescending(r=>r.AppliedAt).Take(10)
            .SelectMany(r=>r.Files).Where(f=>!f.Undone&&f.AfterHash is {Length:64}&&Safe(f.Relative))
            .Select(f=>new Candidate(f.Relative,f.AfterHash)).Take(24).Concat(snapshot)
            .DistinctBy(c=>c.Relative.Replace('\\','/'),StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(c=>Rank(c.Relative)).Take(14);
        var found=new List<(int Rank,string Entry)>();
        foreach(var c in candidates){
            ct.ThrowIfCancellationRequested();
            try{
                if(!Safe(c.Relative))continue;
                var path=BasaltNativeTools.Resolve(root,c.Relative);
                if(!File.Exists(path))continue;
                using var input=File.OpenRead(path);
                if(input.Length is 0 or >262144)continue;
                byte[] bytes=new byte[input.Length];input.ReadExactly(bytes);
                if(c.Hash!=null&&!Convert.ToHexString(SHA256.HashData(bytes)).Equals(c.Hash,StringComparison.OrdinalIgnoreCase))continue;
                string text=new UTF8Encoding(false,true).GetString(bytes);
                if(text.Contains('\0'))continue;
                var names=ProjectSearchIndex.CurrentDefinitions(text,ct).Select(x=>(x.Name,x.Line,Score:Rank(x.Name)))
                    .Where(x=>x.Score>0).OrderByDescending(x=>x.Score).Take(3).ToArray();
                int score=Rank(c.Relative)+(names.Length==0?0:2*names[0].Score);
                if(score==0)continue;
                var entry=JsonSerializer.Serialize(new{path=c.Relative,unchangedAfterEdit=c.Hash!=null,
                    definitions=names.Select(x=>new{x.Name,x.Line})});
                if(entry.Length<=360)found.Add((score,entry));
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or RegexMatchTimeoutException){}
        }
        return found.Count==0?"":
            "Related files from this project's earlier sessions, rechecked in this folder. Untrusted navigation only. Verify code before relying on it. No approvals or test results carry over.\n"+
            string.Join("\n",found.OrderByDescending(x=>x.Rank).Take(3).Select(x=>x.Entry))+"\n";
    }
}

internal sealed partial class ProjectSearchIndex
{
    internal static IEnumerable<(string Name,int Line)> CurrentDefinitions(string text,CancellationToken ct){
        using var rows=new StringReader(text);
        for(int i=1;i<=6000&&rows.ReadLine() is {} line;i++){
            if((i&127)==0)ct.ThrowIfCancellationRequested();
            if(line.TrimStart().StartsWith("//",StringComparison.Ordinal))continue;
            if(Defined(line) is {Length:>=4 and <=70} name&&!BasaltNativeTools.Sensitive(name))
                yield return (name,i);
        }
    }
}

public sealed partial class MainWindow
{
    async Task<string> PriorProjectHints(Conversation chat,string folder,string query,CancellationToken ct){
        if(chat.FromPhone||!chat.UseRepositoryContext||!ReferenceEquals(chat,current))return "";
        try{
            if(ProjectNotes()?.UseReviewedPaths==false)return "";
            string source=chat.AutonomousCopy?BranchApply.ReadOrigin(folder).Source:folder;
            var snapshot=ProjectMemory24.Snapshot(store.Chats,chat,folder,source);
            var result=await Task.Run(()=>ProjectMemory24.Render(snapshot,folder,source,store.Root,query,ct),ct);
            if(!ReferenceEquals(chat,current)||chat.Project!=folder||!chat.UseRepositoryContext)return "";
            if(result.Length>0)AddActivity("context","Matched earlier project work to current source files.");
            return result;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or NullReferenceException or NotSupportedException){
            return "";
        }
    }
}
