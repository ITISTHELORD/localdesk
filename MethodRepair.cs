using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record MethodTarget(int File,int Start,int Length,string Name,string Body,string Context);
internal static class MethodRepair
{
    internal static MethodTarget? Select(string draft,ChatCompileResult? compile,string[] gaps){
        var sources=ChatAnswerChecks.Sources(draft);
        var points=new List<(int File,int Line)>();
        foreach(Match m in Regex.Matches(compile?.Detail??"", @"Source(\d+)\.cs\((\d+),\d+\): error CS\d+"))
            if(int.TryParse(m.Groups[1].Value,out int f)&&int.TryParse(m.Groups[2].Value,out int l))points.Add((f,l));
        points.AddRange(BehaviorEvidence.Risks(sources).Where(r=>gaps.Contains("risk-"+r.Id)).Select(r=>(r.File,r.Line)));
        foreach(var p in points){
            if(p.File<0||p.File>=sources.Length)continue;
            var root=CSharpSourceRoles.Parse(sources[p.File]);
            var method=root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(m=>m.Body!=null&&m.GetLocation().GetLineSpan().StartLinePosition.Line+1<=p.Line&&m.GetLocation().GetLineSpan().EndLinePosition.Line+1>=p.Line);
            if(method?.Body is not {} body||body.Span.Length>10000)continue;
            // Keep the entire containing type's declarations and actual neighboring
            // source if it fits. The model may replace only this method body.
            string context=sources[p.File];
            if(context.Length>18000)continue;
            return new(p.File,body.SpanStart,body.Span.Length,method.Identifier.ValueText,body.ToString(),context);
        }
        // Requirements without an explicit diagnostic line: target a uniquely
        // identifiable implementation method, not an arbitrary matching token.
        string? pattern=gaps.Any(g=>g.StartsWith("csv-",StringComparison.Ordinal))?@"^(?:Parse|ParseCsv|ParseRecords|ReadRecords|ParseRecord)(?:Async)?$":
            gaps.Any(g=>g is "lru-order" or "lru-capacity" or "lru-expiration" or "lru-factory")?@"^(?:GetOrAdd|GetOrCreate)(?:Async)?$":
            gaps.Any(g=>g is "kv-recovery")?@"^(?:LoadFromDisk|Load|Recover|Restore)(?:Async)?$":null;
        if(pattern!=null){
            var candidates=sources.SelectMany((s,i)=>CSharpSourceRoles.Parse(s).DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(m=>m.Body!=null&&Regex.IsMatch(m.Identifier.ValueText,pattern,RegexOptions.IgnoreCase)).Select(m=>(File:i,Method:m))).ToArray();
            if(candidates.Length==1){
                var (file,m)=candidates[0];var body=m.Body!;
                if(body.Span.Length<=10000&&sources[file].Length<=18000)return new(file,body.SpanStart,body.Span.Length,m.Identifier.ValueText,body.ToString(),sources[file]);
            }
        }
        return null;
    }
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"body":{"type":"string"}},"required":["body"],"additionalProperties":false}""")!.AsObject();
    internal static bool Apply(string draft,MethodTarget target,JsonNode? response,out string candidate,out string reason){
        candidate=draft;reason="Invalid replacement method body.";
        if(response is not JsonObject obj||obj["body"] is not JsonValue v||!v.TryGetValue<string>(out string? raw)||string.IsNullOrWhiteSpace(raw)||raw.Length>16000)return false;
        // Parse exactly one block; no trailing declarations, directives or fences.
        if(SyntaxFactory.ParseStatement(raw,consumeFullText:true) is not BlockSyntax block||block.ContainsDiagnostics||block.DescendantTrivia().Any(t=>t.IsDirective)||block.ToFullString().Trim()!=raw.Trim())return false;
        var locs=ChatAnswerChecks.SourceLocations(draft);
        if(target.File<0||target.File>=locs.Length)return false;
        var loc=locs[target.File];
        if(target.Start<0||target.Start+target.Length>loc.Length||loc.Text.Substring(target.Start,target.Length)!=target.Body)return false;
        int offset=loc.Start+target.Start;
        candidate=draft.Remove(offset,target.Length).Insert(offset,raw.Trim());
        if(candidate==draft||candidate.Length>120000||!CSharpSourceRoles.PreservesSyntax(draft,candidate)){candidate=draft;reason="Method syntax/preservation guard failed.";return false;}
        reason="";return true;
    }
    internal static void Check(){
        var f=new string((char)96,3);var draft=f+"csharp\npublic class Fixture { public int Get(){return missing;} public int Other(){return 2;} }\n"+f;
        var t=Select(draft,new("Compiler errors","Source0.cs(1,45): error CS0103",1,0,1),[]);
        if(t==null||!Apply(draft,t,new JsonObject{["body"]="{return 1;}"},out var result,out _)||!result.Contains("public int Other(){return 2;}")||!result.Contains("public int Get(){return 1;}"))throw new IOException("Method body fixture failed.");
        var csv=f+"csharp\nclass Parser { public string Parse(string s){return s;} }\n"+f;
        if(Select(csv,new("Compiled","",1,0),["csv-multiline"])?.Name!="Parse")throw new IOException("Missing requirement method target fixture failed.");
        if(Apply(draft,t,new JsonObject{["body"]="{return 1;} public int Inject()=>1;"},out _,out _))throw new IOException("Method injection accepted.");
    }
}
