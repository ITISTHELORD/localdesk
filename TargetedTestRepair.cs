using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record TestBodyTarget(int Offset,int Length,string Body,string Name,string Context);
internal static class TargetedTestRepair
{
    internal static TestBodyTarget? Select(string answer,ChatCompileResult check,string[] concerns,ISet<string>? skip=null){
        var tests=ChatAnswerChecks.Blocks(answer).Where(ChatAnswerChecks.IsTest).ToArray();
        for(int i=0;i<tests.Length;i++){
            string source=tests[i];int offset=answer.IndexOf(source,StringComparison.Ordinal);
            if(offset<0||answer.IndexOf(source,offset+source.Length,StringComparison.Ordinal)>=0||source.Length>18000)continue;
            var lines=Regex.Matches(check.Detail,@"Test"+i+@"\.cs\((\d+),\d+\): error CS\d+").Select(m=>int.Parse(m.Groups[1].Value)).ToArray();
            foreach(var m in CSharpSourceRoles.Parse(source).DescendantNodes().OfType<MethodDeclarationSyntax>()){
                if(m.Body is not {} body||body.Span.Length>8000||!m.AttributeLists.SelectMany(a=>a.Attributes).Any(a=>a.Name.ToString().Split('.').Last() is "Fact" or "FactAttribute" or "Theory" or "TheoryAttribute"))continue;
                if(skip?.Contains(m.Identifier.ValueText)==true)continue;
                if(!concerns.Any(c=>c.StartsWith(m.Identifier.ValueText+":",StringComparison.Ordinal))&&!lines.Any(l=>l>=m.GetLocation().GetLineSpan().StartLinePosition.Line+1&&l<=m.GetLocation().GetLineSpan().EndLinePosition.Line+1))continue;
                return new(offset+body.SpanStart,body.Span.Length,body.ToString(),m.Identifier.ValueText,source);
            }
        }
        return null;
    }
    internal static string? Apply(string answer,TestBodyTarget target,string raw){
        if(RepairSimplification.ParseResponse(raw,"body") is not JsonObject obj||obj["body"] is not JsonValue v||!v.TryGetValue<string>(out string? body)||string.IsNullOrWhiteSpace(body)||body.Length>12000)return null;
        if(SyntaxFactory.ParseStatement(body,consumeFullText:true) is not BlockSyntax block||block.ContainsDiagnostics||block.DescendantTrivia().Any(t=>t.IsDirective)||!block.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i=>BehaviorEvidence.Receiver(i)=="Assert"))return null;
        if(target.Offset<0||target.Offset+target.Length>answer.Length||answer.Substring(target.Offset,target.Length)!=target.Body)return null;
        string next=answer.Remove(target.Offset,target.Length).Insert(target.Offset,body.Trim());
        if(next==answer||!ChatAnswerChecks.Sources(next).SequenceEqual(ChatAnswerChecks.Sources(answer)))return null;
        var oldTests=ChatAnswerChecks.Blocks(answer).Where(ChatAnswerChecks.IsTest).ToArray();var newTests=ChatAnswerChecks.Blocks(next).Where(ChatAnswerChecks.IsTest).ToArray();
        if(oldTests.Length!=newTests.Length||newTests.Any(s=>CSharpSourceRoles.Parse(s).ContainsDiagnostics))return null;
        return next;
    }
    internal static string[] Identities(IEnumerable<string> blocks)=>blocks.SelectMany(s=>CSharpSourceRoles.Parse(s).DescendantNodes().OfType<MethodDeclarationSyntax>()
        .Where(m=>m.AttributeLists.SelectMany(a=>a.Attributes).Any(a=>a.Name.ToString().Split('.').Last() is "Fact" or "FactAttribute" or "Theory" or "TheoryAttribute"))
        .Select(m=>string.Join(".",m.Ancestors().Reverse().Select(a=>a is BaseNamespaceDeclarationSyntax n?n.Name.ToString():a is TypeDeclarationSyntax t?t.Identifier.ValueText:"").Where(x=>x.Length>0).Append(m.Identifier.ValueText))+"("+string.Join(",",m.ParameterList.Parameters.Select(p=>p.Type?.ToString()))+")")).ToArray();
    internal static void Check(){
        var f=new string((char)96,3);var draft=f+"csharp\npublic class Library{}\n"+f+"\n"+f+"csharp\nusing Xunit; class Tests { [Fact] public void Corrupt(){Assert.Null(null);} [Fact] public void Other(){Assert.True(true);} }\n"+f;
        if(Identities(ChatAnswerChecks.Blocks(draft).Where(ChatAnswerChecks.IsTest)).Length!=2)throw new IOException("Test identity fixture failed.");
        var t=Select(draft,new("Test code compiled","",1,1),["Corrupt: wrong expectation"]);
        if(t==null||Apply(draft,t,"{Assert.Throws<System.IO.IOException>(()=>Load());}") is not {} next||!next.Contains("Other(){Assert.True(true);}")||Apply(draft,t,"{ }")!=null)throw new IOException("Targeted test body fixture failed.");
    }
}
