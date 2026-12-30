using System.Text.Json.Nodes;

namespace LocalDesk;

internal static class ProjectProfile
{
    internal static readonly string[] EditTools=["editor","write_to_file","replace_in_file"];
    internal static readonly string[] ReviewedActions=[..EditTools,"configured checks"];

    internal static string? RelativeFolder(string root,string raw)
    {
        if(string.IsNullOrWhiteSpace(raw)) return null;
        raw=raw.Trim();
        if(Path.IsPathRooted(raw)||raw.Contains(':'))return null;
        try{
            var full=Path.GetFullPath(raw,root);
            var relative=WorkspaceScope.RelativeFile(root,full);
            if(relative is null || relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(WorkspaceScope.Excluded.Contains)
               || !Directory.Exists(full)||WorkspaceScope.HasReparsePoint(full)) return null;
            return relative;
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){return null;}
    }

    internal static bool MeetsScope(SavedProject profile,string name,JsonObject args,bool configuredCheck)
    {
        // Old projects retain their existing presets. A configured scope can only remove
        // exemptions from regular one-time review, and can never add a permission.
        if(!profile.LimitPresetScope)return true;
        if(!profile.PresetToolScope.Contains(configuredCheck?"configured checks":name,StringComparer.Ordinal))return false;
        if(configuredCheck)return profile.PresetFolders.Any(folder=>RelativeFolder(profile.Folder,folder)==".");
        if(args["path"] is not JsonValue v||!v.TryGetValue<string>(out var path)||string.IsNullOrWhiteSpace(path))return false;
        try{
            string full=Path.GetFullPath(path,profile.Folder);
            foreach(string item in profile.PresetFolders)
                if(RelativeFolder(profile.Folder,item) is {} folder &&
                   WorkspaceScope.RelativeFile(Path.GetFullPath(folder,profile.Folder),full) is {} relative && relative!=".")
                    return true;
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){}
        return false;
    }

    internal static string WritingRulesBlock(string text,int maximum)
    {
        var trimmed=(text??"").Trim();
        if(trimmed.Length==0||maximum<=0)return "";
        return "\n\nUser's writing and style rules for this project only:\n"+trimmed[..Math.Min(maximum,trimmed.Length)];
    }

    internal static void SelfCheck(string root)
    {
        var fixture=Path.Combine(root,"project-profiles-"+Guid.NewGuid().ToString("N"));
        var a=Directory.CreateDirectory(Path.Combine(fixture,"a")).FullName;
        var b=Directory.CreateDirectory(Path.Combine(fixture,"b")).FullName;
        Directory.CreateDirectory(Path.Combine(a,"chapters"));
        var profiles=new ProjectLibrary(fixture);
        var item=profiles.Remember(a);
        item.Model="project-model";
        item.WritingRules="Use the narrator's own voice";
        item.LimitPresetScope=true;
        item.PresetFolders=["chapters"];item.PresetToolScope=["editor"];
        profiles.Remember(b).WritingRules="Independent project";
        profiles.Save();
        profiles=new ProjectLibrary(fixture);
        item=profiles.Find(a)!;
        if(item.Model!="project-model"||!ProjectBrief.Build(item,a,8192).Contains(item.WritingRules,StringComparison.Ordinal)||
           ProjectBrief.Build(profiles.Find(b),b,8192).Contains(item.WritingRules,StringComparison.Ordinal))throw new IOException("Project settings were not isolated.");
        var args=new JsonObject{["path"]="chapters/chapter.md"};
        if(!MeetsScope(item,"editor",args,false)||MeetsScope(item,"write_to_file",args,false)||
           MeetsScope(item,"build check",args,true)||MeetsScope(item,"editor",new JsonObject{["path"]="draft.md"},false)||
           MeetsScope(item,"editor",new JsonObject{["path"]="../b/chapter.md"},false)||RelativeFolder(a,"../b")!=null)
            throw new IOException("Project scope widened.");
        item.PresetToolScope.Add("configured checks"); if(MeetsScope(item,"build check",args,true))throw new IOException("Folder-limited preset allowed a build.");
        item.PresetFolders.Add("."); if(!MeetsScope(item,"build check",args,true))throw new IOException("Explicit root preset was not recognized.");
        File.WriteAllText(Path.Combine(root,"project-profile-check.txt"),"PASS: per-project persistence, model pin, writing scope and restricted preset checks.");
    }
}
