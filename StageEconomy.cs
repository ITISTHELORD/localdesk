namespace LocalDesk;
internal static class StageEconomy
{
    internal static int Budget(int maximum,int rows,int ceiling=1024)=>Math.Min(maximum,Math.Clamp(128+Math.Max(1,rows)*145,256,ceiling));
    internal static bool Reuse(string prompt,bool standalone,IEnumerable<ArchiveEvidence> supplied,IEnumerable<EvidenceReport.Finding> reviewed)
    {
        if(!standalone||SmartInference.Complex(prompt,false,false)||System.Text.RegularExpressions.Regex.IsMatch(prompt,@"\b(compare|calculate|explain why|implement|design|recommend|extract|convert|how to)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return false;
        var available=supplied.ToArray();var rows=reviewed.ToArray();
        return rows.Length>=2&&available.Length>0&&available.Select(e=>e.Archive).Distinct().All(a=>rows.Any(f=>f.Evidence.Archive==a))&&rows.Any(f=>f.Evidence.Observation==null);
    }
    internal static string? ObservedDescription(ArchiveEvidence e)
    {
        if(e.Observation is {} o)return o.Replace("USDA motion-related attribute ","").Replace(" has authored samples at "," — authored time samples: ").Replace(". Authored samples are not proof of a production-ready clip.","");
        if(e.Entry.EndsWith(".py",StringComparison.OrdinalIgnoreCase)){
            var match=System.Text.RegularExpressions.Regex.Match(e.Excerpt,@"bpy\.props\.\w+Property\(\s*name\s*=\s*['""]([^'""]{1,80})['""](?:(?!\bname\s*=|\bbpy\.props\.)[\s\S]){0,240}?options\s*=\s*\{[^}]{0,120}['""]ANIMATABLE['""][^}]*\}");
            if(match.Success)return "Defines the animatable "+match.Groups[1].Value+" property (code support, not an animation clip).";
        }
        return null;
    }
    internal static void Check()
    {
        if(Budget(4096,6)!=998||Budget(256,6)!=256)throw new Exception("Stage budget gate failed.");
        ArchiveEvidence[] e=[new("Z1","a.zip","sample.usda","text",true,"USDA motion-related attribute rotations has authored samples at 1, 10. Authored samples are not proof of a production-ready clip."),new("Z2","b.zip","readme.md","Renderer documentation",true)];
        EvidenceReport.Finding[] rows=[new(e[0],"Authored rotations","text"),new(e[1],"Renderer documentation","Renderer documentation")];
        if(!Reuse("look at these files",true,e,rows)||Reuse("compare these files",true,e,rows)||Reuse("look at these files",false,e,rows)||Reuse("look at these files",true,e,rows.Take(1)))throw new Exception("Early completion gate failed.");
    }
}
