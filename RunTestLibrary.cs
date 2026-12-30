using System.Text;
using System.Text.Json;

namespace LocalDesk;

internal sealed record SavedRunTest(string Id, string Reply, DateTime CreatedUtc, string ReplayKind, bool? OriginalPassed, string OriginalOutcome,
    string? LastStatus=null, DateTime? LastReplayUtc=null);

internal sealed record RunReplayResult(string Status, string Reason)
{
    internal static RunReplayResult Skipped(string reason)=>new("Skipped",reason);
}

internal static class RunTestLibrary
{
    const int CaseLimit=36, MaxCaseBytes=4096, TextLimit=2*1024*1024;
    internal const string CaptureOnly="Capture only";
    static bool GuidKey(string? id)=>Guid.TryParseExact(id,"N",out _);
    static bool SafeKind(string? kind)=>kind is "Text present" or "Text absent";
    static bool AllowedStatus(string? status)=>status is null or "Passed" or "Failed" or "Skipped";

    static string? LocalFullPath(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)
            ||path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':')return null;
        try{
            var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var drive=Path.GetPathRoot(full);
            if(drive is null||new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))return null;
            return full;
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){return null;}
    }

    internal static bool MatchesProject(string? active,string? saved)
    {
        var path=LocalFullPath(active);
        return path!=null&&string.Equals(path,LocalFullPath(saved),StringComparison.OrdinalIgnoreCase);
    }
    internal static bool EligibleScope(string? project,string fallback)
    {
        var path=LocalFullPath(project);
        return path!=null&&!WorkspaceScope.IsBroad(path,fallback)&&!WorkspaceScope.HasReparsePoint(path)&&Directory.Exists(path);
    }

    static string ScopeFolder(string storeRoot,string chat,string project)
    {
        if(!GuidKey(chat)||LocalFullPath(project) is not { } target||LocalFullPath(storeRoot) is not { } root)
            throw new IOException("Choose a local project to use saved tests.");
        var directory=Path.Combine(root,"run-test-cases",PersistentVectors.Hash(chat+"|"+target.ToUpperInvariant()));
        if(WorkspaceScope.HasReparsePoint(directory))throw new IOException("Saved test folder cannot be linked.");
        return directory;
    }
    static string CasePath(string folder,string id)
    {
        if(!GuidKey(id))throw new IOException("Invalid test identity.");
        return Path.Combine(folder,id+".json");
    }
    static bool Valid(SavedRunTest t)=>GuidKey(t.Id)&&GuidKey(t.Reply)&&t.CreatedUtc!=default&&
        (t.ReplayKind==CaptureOnly&&t.OriginalPassed is null || SafeKind(t.ReplayKind)&&t.OriginalPassed.HasValue)&&
        (t.OriginalOutcome is "Completed" or "Needs attention" or "Interrupted")&&AllowedStatus(t.LastStatus)&&((t.LastStatus is null)==(t.LastReplayUtc is null));
    static SavedRunTest? Read(string file)
    {
        if(WorkspaceScope.HasReparsePoint(file))return null;
        try{
            var info=new FileInfo(file);
            if(!info.Exists||info.Length<1||info.Length>MaxCaseBytes)return null;
            var test=JsonSerializer.Deserialize<SavedRunTest>(File.ReadAllText(file));
            return test!=null&&Valid(test)&&Path.GetFileNameWithoutExtension(file)==test.Id?test:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }

    internal static SavedRunTest[] List(string storeRoot,string chat,string project)
    {
        var folder=ScopeFolder(storeRoot,chat,project);
        if(!Directory.Exists(folder))return [];
        return Directory.EnumerateFiles(folder,"*.json").Take(CaseLimit*3)
            .Select(Read).OfType<SavedRunTest>().OrderByDescending(t=>t.CreatedUtc).Take(CaseLimit).ToArray();
    }
    static void Write(string folder,SavedRunTest test,bool replace)
    {
        if(!Valid(test))throw new IOException("Invalid test record.");
        Directory.CreateDirectory(folder);
        var target=CasePath(folder,test.Id);
        if(WorkspaceScope.HasReparsePoint(target))throw new IOException("Test record cannot be linked.");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(file,test);
                file.Flush(true);
            }
            File.Move(temp,target,replace);
        }finally{
            try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    internal static string ReplayKind(ChatMessage reply,RunCheckpoint? pending)=>pending is not null||reply.Focused is null||
        !SafeKind(reply.CheckSetup?.FocusedCheck?.Kind)?CaptureOnly:reply.CheckSetup!.FocusedCheck!.Kind;

    internal static SavedRunTest Save(string storeRoot,string chat,string activeProject,ChatMessage reply,RunCheckpoint? pending)
    {
        if(!GuidKey(reply.Marker)||reply.Role!="assistant"||!MatchesProject(activeProject,reply.ProjectUsed)||
            !HasRunRecord(reply,pending))throw new IOException("This run has no saved outcome for the selected project.");
        var folder=ScopeFolder(storeRoot,chat,activeProject);
        var existing=List(storeRoot,chat,activeProject);
        var duplicate=existing.FirstOrDefault(x=>x.Reply==reply.Marker);
        var kind=ReplayKind(reply,pending);
        if(duplicate!=null){
            // Preserve a previously recorded safe check. A current pending run still blocks its replay.
            if(duplicate.ReplayKind!=CaptureOnly||kind==CaptureOnly)return duplicate;
            var updated=duplicate with{ReplayKind=kind,OriginalPassed=reply.Focused!.Passed,OriginalOutcome=Outcome(reply,pending)};
            Write(folder,updated,true);
            return updated;
        }
        if(existing.Length>=CaseLimit)throw new IOException("Saved test library is full; remove a case before adding another.");
        var test=new SavedRunTest(Guid.NewGuid().ToString("N"),reply.Marker,DateTime.UtcNow,kind,
            kind==CaptureOnly?null:reply.Focused!.Passed,Outcome(reply,pending));
        Write(folder,test,false);
        return test;
    }
    static string Outcome(ChatMessage reply,RunCheckpoint? pending)=>pending?.Reply==reply.Marker?"Interrupted":
        !reply.Successful||reply.PauseReason!=null||reply.BuildCheck is { ExitCode: not 0 }||reply.Focused is { Passed: false }?
            "Needs attention":"Completed";
    internal static bool HasRunRecord(ChatMessage reply,RunCheckpoint? checkpoint)
        =>reply.SummaryFromRun||reply.CompletedAt.HasValue||reply.BuildCheck!=null||reply.Focused!=null||
            reply.PauseReason!=null||checkpoint?.Reply==reply.Marker;
    internal static void RecordReplay(string storeRoot,string chat,string project,SavedRunTest test,RunReplayResult result)
    {
        var folder=ScopeFolder(storeRoot,chat,project);
        var current=Read(CasePath(folder,test.Id));
        if(current is null||current.Reply!=test.Reply)return;
        Write(folder,current with{LastReplayUtc=DateTime.UtcNow,LastStatus=result.Status},true);
    }
    internal static void Remove(string storeRoot,string chat,string project,string id)
    {
        var path=CasePath(ScopeFolder(storeRoot,chat,project),id);
        if(WorkspaceScope.HasReparsePoint(path))throw new IOException("Test record cannot be linked.");
        File.Delete(path);
    }

    internal static async Task<RunReplayResult> Replay(string activeProject,string fallback,SavedRunTest test,
        ChatMessage? original,RunCheckpoint? pending,CancellationToken cancel)
    {
        if(pending!=null)return RunReplayResult.Skipped("A saved project run needs review. No action was replayed.");
        if(!Valid(test)||!SafeKind(test.ReplayKind))return RunReplayResult.Skipped("This is an observation only. No command, tool or edit can be replayed.");
        if(original is null||original.Role!="assistant"||original.Marker!=test.Reply||!MatchesProject(activeProject,original.ProjectUsed)||
            !EligibleScope(activeProject,fallback)||original.Focused?.Passed!=test.OriginalPassed||
            original.CheckSetup?.FocusedCheck is not { } check||check.Kind!=test.ReplayKind)
            return RunReplayResult.Skipped("The original recorded check or its specific local project is no longer available.");
        if(check.RelativePath.Split('/','\\').Any(BasaltNativeTools.Sensitive))
            return RunReplayResult.Skipped("The recorded check refers to a private, excluded or non-local file.");
        try{
            var target=Verification.Target(activeProject,check);
            if(target==null||WorkspaceScope.HasReparsePoint(target))
                return RunReplayResult.Skipped("The original text-check file is missing, linked, unsupported or outside the project.");
            using var file=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read,4096,
                FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(file.Length>TextLimit)return RunReplayResult.Skipped("The original text-check file exceeds 2 MiB.");
            using var reader=new StreamReader(file,Encoding.UTF8,true);
            var contents=new char[Math.Min(TextLimit+1,(int)file.Length+1)];
            int count=await reader.ReadBlockAsync(contents.AsMemory(),cancel);
            if(count>TextLimit||reader.Peek()!=-1)return RunReplayResult.Skipped("The original text-check file exceeds the read limit.");
            var present=new string(contents,0,count).Contains(check.Expected,StringComparison.Ordinal);
            var passed=check.Kind=="Text present"?present:!present;
            return new(passed?"Passed":"Failed",passed==test.OriginalPassed?
                "The read-only result matches the original run. No other step was rerun.":
                "The read-only result differs from the original run. No other step was rerun.");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){
            return RunReplayResult.Skipped("The original file could not be opened safely. No other step was rerun.");
        }
    }
}

