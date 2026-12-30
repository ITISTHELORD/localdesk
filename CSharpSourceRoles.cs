using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class CSharpSourceRoles
{
    internal static CompilationUnitSyntax Parse(string text)=>CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
    internal static bool PreservesSyntax(string oldDraft,string newDraft){
        var old=ChatAnswerChecks.Sources(oldDraft);var next=ChatAnswerChecks.Sources(newDraft);
        if(next.Length<old.Length)return false;
        // Parse diagnostics are independent of compiler error cascades. A smaller
        // compiler error count must never hide newly introduced malformed syntax.
        for(int i=0;i<next.Length;i++){
            var before=i<old.Length?Parse(old[i]).GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error).GroupBy(d=>d.Id).ToDictionary(g=>g.Key,g=>g.Count()):new Dictionary<string,int>();
            var after=Parse(next[i]).GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error).GroupBy(d=>d.Id);
            if(after.Any(g=>g.Count()>before.GetValueOrDefault(g.Key)))return false;
        }
        return true;
    }
    internal static string[] DeclaredTypes(string text)=>Parse(text).DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
        .Select(t=>string.Join(".",t.Ancestors().Reverse().Select(a=>a is BaseNamespaceDeclarationSyntax n?n.Name.ToString():a is BaseTypeDeclarationSyntax b?b.Identifier.ValueText:"").Where(s=>s.Length>0).Append(t.Identifier.ValueText+(t is TypeDeclarationSyntax td?"#"+(td.TypeParameterList?.Parameters.Count??0):"#0")))).ToArray();
    internal static bool ValidComponent(string code,IEnumerable<string> earlier,out string reason){
        reason="";
        var syntax=Parse(code);
        if(!IsSource(code)||syntax.GetDiagnostics().Any(d=>d.Severity==DiagnosticSeverity.Error)){reason="Invalid production syntax or source role";return false;}
        var names=DeclaredTypes(code);
        if(names.Length==0){reason="No declared type";return false;}
        if(names.Distinct().Count()!=names.Length||names.Intersect(earlier.SelectMany(DeclaredTypes)).Any()){reason="Duplicate type declaration";return false;}
        if(syntax.DescendantNodes().OfType<GenericNameSyntax>().Any(g=>g.Identifier.ValueText=="Task"&&g.TypeArgumentList.Arguments.Any(a=>a.ToString()=="void"))){reason="Invalid Task<void> contract";return false;}
        return true;
    }
    internal static bool IsTest(string text){
        var root=Parse(text);
        return root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Name?.ToString() is "Xunit" or "NUnit.Framework" or "Microsoft.VisualStudio.TestTools.UnitTesting")
            ||root.DescendantNodes().OfType<AttributeSyntax>().Any(a=>a.Name.ToString().Split('.').Last() is "Fact" or "FactAttribute" or "Theory" or "TheoryAttribute" or "Test" or "TestAttribute" or "TestMethod" or "TestMethodAttribute");
    }
    internal static bool IsSource(string text){
        if(IsTest(text))return false;
        var root=Parse(text);
        return !root.Members.OfType<GlobalStatementSyntax>().Any()&&root.DescendantNodes().Any(n=>n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
    }
    internal static bool IsExample(string text)=>!IsTest(text)&&Parse(text).Members.OfType<GlobalStatementSyntax>().Any();
    internal static string[] PublicApi(string text)=>Parse(text).DescendantNodes().Where(n=>n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or MethodDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax or FieldDeclarationSyntax or EventDeclarationSyntax)
        .OfType<MemberDeclarationSyntax>().Where(n=>n.Modifiers.Any(SyntaxKind.PublicKeyword)||n.Parent is InterfaceDeclarationSyntax)
        .Select(n=>n switch {
            BaseTypeDeclarationSyntax t=>t.Kind()+":"+t.Identifier.ValueText,
            DelegateDeclarationSyntax d=>"delegate:"+d.Identifier.ValueText+":"+d.ParameterList.WithoutTrivia().ToFullString()+":"+d.ReturnType.WithoutTrivia(),
            MethodDeclarationSyntax m=>"method:"+m.Identifier.ValueText+":"+m.ParameterList.WithoutTrivia().ToFullString()+":"+m.ReturnType.WithoutTrivia(),
            ConstructorDeclarationSyntax c=>"ctor:"+c.Identifier.ValueText+":"+c.ParameterList.WithoutTrivia().ToFullString(),
            PropertyDeclarationSyntax p=>"prop:"+p.Identifier.ValueText+":"+p.Type.WithoutTrivia(),
            FieldDeclarationSyntax f=>"field:"+f.Declaration.WithoutTrivia(),
            _=>n.WithoutTrivia().ToFullString()
        }).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    internal static JsonObject Schema()=>JsonNode.Parse("""{"type":"object","properties":{"files":{"type":"array","minItems":1,"maxItems":12,"items":{"type":"object","properties":{"name":{"type":"string"},"code":{"type":"string"}},"required":["name","code"],"additionalProperties":false}},"notes":{"type":"string"}},"required":["files","notes"],"additionalProperties":false}""")!.AsObject();
    internal static string? Structured(string raw)=>Structured(raw,out _,out _,out _);
    internal static bool ValidName(string name)=>Regex.IsMatch(name,@"^[A-Za-z_][A-Za-z0-9_.-]{0,80}\.cs$");
    internal static string? Structured(string raw,out int tests,out int examples,out int invalid){
        tests=examples=invalid=0;
        try{
            if(JsonNode.Parse(raw) is not JsonObject node||node["files"] is not JsonArray files||files.Count is <1 or >12)return null;
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var result=new List<string>();var fence=new string((char)96,3);int total=0;
            foreach(var file in files){
                if(file is not JsonObject||file["name"] is not JsonValue n||!n.TryGetValue<string>(out string? name)||name==null||!ValidName(name)||!names.Add(name)||
                    file["code"] is not JsonValue c||!c.TryGetValue<string>(out string? code)||code==null||code.Contains(fence)){invalid++;continue;}
                total+=code.Length;if(total>100000){invalid++;break;}
                if(IsTest(code)){tests++;continue;}
                if(IsExample(code)){examples++;continue;}
                if(!IsSource(code)){invalid++;continue;}
                result.Add("### File: "+name+"\n\n"+fence+"csharp\n"+code.TrimEnd()+"\n"+fence);
            }
            if(result.Count==0)return null;
            // Do not display draft notes claiming features or tests that may have been discarded.
            if(invalid>0)result.Add("**Needs attention:** "+invalid+" invalid source entries were excluded. Implementation may be incomplete.");
            return string.Join("\n\n",result);
        }catch(System.Text.Json.JsonException){return null;}catch(InvalidOperationException){return null;}
    }
    internal static void Check(){
        const string src="namespace Demo { public class Scheduler { public void Run() {} } }";
        var fence=new string((char)96,3);
        string good=fence+"csharp\npublic class Fixture { void Run(){ try {} finally { Cleanup(); } } }\n"+fence;
        string broken=good.Replace("finally { Cleanup(); }","finally Cleanup(); }");
        if(PreservesSyntax(good,broken)||!PreservesSyntax(broken,good)||!PreservesSyntax(good,good))throw new IOException("Syntax regression guard failed.");
        const string example="using Demo;\nvar s = new Scheduler();\npublic class Handler {}\ns.Run();";
        if(!IsSource(src)||IsSource(example)||!IsExample(example)||IsTest("// using Xunit;\npublic class Foo {}")||!IsTest("using Xunit; public class Tests { [Fact] public void Test() {} }"))throw new IOException("Syntax role classification failed.");
        var json=new JsonObject{["files"]=new JsonArray(new JsonObject{["name"]="Scheduler.cs",["code"]=src}),["notes"]="Design notes."};
        var rendered=Structured(json.ToJsonString());
        if(rendered==null||!rendered.Contains("File: Scheduler.cs")||ChatAnswerChecks.Sources(rendered).Length!=1)throw new IOException("Structured file rendering failed.");
        ((JsonArray)json["files"]!).Add(new JsonObject{["name"]="Tests.cs",["code"]="using Xunit; public class Tests { [Fact] public void Test() {} }"});
        ((JsonArray)json["files"]!).Add(new JsonObject{["name"]="Example.cs",["code"]=example});
        var mixed=Structured(json.ToJsonString(),out var tests,out var examples,out var invalid);
        if(mixed==null||tests!=1||examples!=1||invalid!=0||ChatAnswerChecks.Sources(mixed).Length!=1||mixed.Contains("Tests.cs"))throw new IOException("Mixed structured source recovery failed.");
        json["files"]![0]!["name"]="../bad.cs";if(Structured(json.ToJsonString())!=null)throw new IOException("Unsafe source filename accepted.");
    }
}
