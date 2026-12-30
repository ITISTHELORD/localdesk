using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ComponentRegeneration
{
    internal static int Select(string draft,ChatCompileResult? compile,string[] gaps){
        var source=ChatAnswerChecks.Sources(draft);
        var match=Regex.Match(compile?.Detail??"",@"Source(\d+)\.cs\(\d+,\d+\): error CS\d+");
        if(match.Success&&int.TryParse(match.Groups[1].Value,out int f)&&f<source.Length)return source[f].Length<=14000?f:-1;
        string pattern=gaps.Contains("durability")?@"Save|Persist|Recover|Load":gaps.Contains("concurrency")?@"Semaphore|Process|Dispatch":gaps.Contains("cancellation")?@"CancellationToken|Cancel":gaps.Contains("backoff")?@"Retry|Delay":@"class ";
        return Enumerable.Range(0,source.Length).Where(i=>source[i].Length<=14000).OrderByDescending(i=>Regex.Matches(source[i],pattern,RegexOptions.IgnoreCase).Count).DefaultIfEmpty(-1).First();
    }
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"code":{"type":"string"}},"required":["code"],"additionalProperties":false}""")!.AsObject();
    internal static bool Apply(string draft,int index,JsonNode? response,out string candidate,out string reason){
        candidate=draft;reason="Invalid replacement component.";
        var sources=ChatAnswerChecks.Sources(draft);
        if(index<0||index>=sources.Length||response?["code"] is not JsonValue v||!v.TryGetValue<string>(out string? code)||code==null||code.Length>20000||code.Contains(new string((char)96,3))||!ChatAnswerChecks.IsSource(code))return false;
        string old=sources[index];
        // Regeneration may change internals but not remove or change the public API.
        if(CSharpSourceRoles.PublicApi(old).Except(CSharpSourceRoles.PublicApi(code)).Any()){reason="Regeneration changed public API.";return false;}
        var loc=ChatAnswerChecks.SourceLocations(draft)[index];
        candidate=draft.Remove(loc.Start,loc.Length).Insert(loc.Start,code.TrimEnd()+"\n");
        if(candidate==draft||candidate.Length>120000||!CodeRepairSections.PreservesCode(draft,candidate)){candidate=draft;reason="Component preservation guard failed.";return false;}
        reason="";return true;
    }
    internal static void Check(){
        var f=new string((char)96,3);var source="public class Fixture { public int Add(int x) => missing; }";
        var draft=f+"csharp\n"+source+"\n"+f;
        var replacement=new JsonObject{["code"]="public class Fixture { public int Add(int x) => x + 1; }"};
        if(!Apply(draft,0,replacement,out var result,out _)||!result.Contains("x + 1"))throw new IOException("Component repair fixture failed.");
        replacement["code"]="public class Fixture { public int Add() => 1; }";
        if(Apply(draft,0,replacement,out _,out _))throw new IOException("Changed API accepted.");
    }
}
