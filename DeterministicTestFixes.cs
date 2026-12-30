using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class DeterministicTestFixes
{
    internal static string Propose(string answer,ChatCompileResult? compile,out string action){
        action="";
        if(compile?.Status!="Test compiler errors")return answer;
        var tests=ChatAnswerChecks.Blocks(answer).Where(ChatAnswerChecks.IsTest).ToArray();
        foreach(Match d in Regex.Matches(compile.Detail,@"Test(\d+)\.cs\((\d+),\d+\): error CS0815: Cannot assign void")){
            if(!int.TryParse(d.Groups[1].Value,out int f)||f>=tests.Length||!int.TryParse(d.Groups[2].Value,out int line))continue;
            string source=tests[f];var root=CSharpSourceRoles.Parse(source);
            if(root.DescendantNodes().Any(n=>n is BaseTypeDeclarationSyntax b&&b.Identifier.ValueText=="Task"||n is UsingDirectiveSyntax u&&u.Alias?.Name.Identifier.ValueText=="Task"))continue;
            foreach(var local in root.DescendantNodes().OfType<LocalDeclarationStatementSyntax>().Where(l=>l.GetLocation().GetLineSpan().StartLinePosition.Line+1==line)){
                if(!local.Declaration.Type.IsVar||local.Declaration.Variables.Count!=1||local.Parent is not BlockSyntax block)continue;
                var v=local.Declaration.Variables[0];
                if(v.Initializer?.Value is not AwaitExpressionSyntax a||a.Expression is not InvocationExpressionSyntax inv||BehaviorEvidence.Receiver(inv)!="Task"||BehaviorEvidence.Name(inv)!="WhenAll"||inv.ArgumentList.Arguments.Count!=1||inv.ArgumentList.Arguments[0].Expression is not IdentifierNameSyntax array)continue;
                var method=local.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();if(method==null)continue;
                if(!method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(q=>q.Identifier.ValueText==array.Identifier.ValueText&&q.SpanStart<local.SpanStart&&q.Initializer?.Value is ArrayCreationExpressionSyntax arr&&arr.Type.ElementType.ToString()=="Task"))continue;
                int at=block.Statements.IndexOf(local);if(at+1>=block.Statements.Count||block.Statements[at+1] is not ExpressionStatementSyntax next||next.Expression is not InvocationExpressionSyntax assertion||BehaviorEvidence.Receiver(assertion)!="Assert"||BehaviorEvidence.Name(assertion)!="True"||assertion.ArgumentList.Arguments.Count!=1||assertion.ArgumentList.Arguments[0].Expression is not BinaryExpressionSyntax eq||!eq.IsKind(SyntaxKind.EqualsExpression)||eq.Left is not MemberAccessExpressionSyntax length||length.Name.Identifier.ValueText!="Length"||length.Expression.ToString()!=v.Identifier.ValueText||eq.Right is not (IdentifierNameSyntax or LiteralExpressionSyntax))continue;
                if(method.DescendantNodes().OfType<IdentifierNameSyntax>().Count(n=>n.Identifier.ValueText==v.Identifier.ValueText)!=1)continue;
                int offset=answer.IndexOf(source,StringComparison.Ordinal);if(offset<0||answer.IndexOf(source,offset+source.Length,StringComparison.Ordinal)>=0)continue;
                string replacement="await Task.WhenAll("+array+").WaitAsync(global::System.TimeSpan.FromSeconds(10));\n        Assert.Equal("+eq.Right+", "+array+".Length);\n        Assert.All("+array+", task => Assert.True(task.IsCompletedSuccessfully));";
                action="Corrected non-generic Task.WhenAll assignment; retained count assertion and added bounded completion check.";
                return answer.Remove(offset+local.SpanStart,next.Span.End-local.SpanStart).Insert(offset+local.SpanStart,replacement);
            }
        }
        return answer;
    }
    internal static async Task Check(CancellationToken ct){
        var f=new string((char)96,3);string draft=f+"csharp\npublic class Library { }\n"+f+"\n\n"+f+"csharp\nusing System.Threading.Tasks; using Xunit; public class Tests { [Fact] public async Task Run(){ int count=1; var tasks=new Task[count]; tasks[0]=Task.CompletedTask;\nvar completed=await Task.WhenAll(tasks);\nAssert.True(completed.Length==count); } }\n"+f;
        var before=await ChatAnswerChecks.Compile("Write C# with xUnit tests",draft,ct,true);
        var next=Propose(draft,before,out var action);
        var after=await ChatAnswerChecks.Compile("Write C# with xUnit tests",next,ct,true);
        if(action.Length==0||after?.Status!="Test code compiled"||!ChatAnswerChecks.Sources(draft).SequenceEqual(ChatAnswerChecks.Sources(next)))throw new IOException("Targeted test repair failed: "+before+" / "+after);
    }
}
