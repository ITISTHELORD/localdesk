using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace LocalDesk;
internal static class SemanticRiskEvidence
{
    // Bounded syntax/data-flow signals. Do not equate absence of a signal with
    // proof of behavior. The compiler remains the authority for type resolution.
    internal static StaticRisk[] Risks(string[] sources){
        var risks=new List<StaticRisk>();
        for(int i=0;i<sources.Length;i++){
            var root=CSharpSourceRoles.Parse(sources[i]);
            foreach(var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                var calls=BehaviorEvidence.Direct(m).OfType<InvocationExpressionSyntax>().ToArray();
                void Add(string id,SyntaxNode n,string d)=>risks.Add(new(id,i,n.GetLocation().GetLineSpan().StartLinePosition.Line+1,d));
                // Indexing a list's last element without any preceding population
                // or guard in the same branch is a possible empty-list exception.
                if(m.Identifier.ValueText.StartsWith("Parse",StringComparison.OrdinalIgnoreCase)){
                    foreach(var access in BehaviorEvidence.Direct(m).OfType<ElementAccessExpressionSyntax>()){
                        if(access.Expression is not IdentifierNameSyntax list||access.ArgumentList.Arguments.Count!=1||access.ArgumentList.Arguments[0].Expression is not BinaryExpressionSyntax sub||!sub.IsKind(SyntaxKind.SubtractExpression)||sub.Left.ToString()!=list+".Count"||sub.Right.ToString()!="1")continue;
                        var initial=BehaviorEvidence.Direct(m).OfType<VariableDeclaratorSyntax>().FirstOrDefault(v=>v.Identifier.ValueText==list.Identifier.ValueText&&v.Initializer?.Value is ObjectCreationExpressionSyntax o&&o.Type.ToString().StartsWith("List<")&&o.ArgumentList?.Arguments.Count==0);
                        if(initial==null||initial.SpanStart>=access.SpanStart||calls.Any(c=>c.SpanStart>initial.SpanStart&&c.SpanStart<access.SpanStart&&BehaviorEvidence.Receiver(c)==list.ToString()&&BehaviorEvidence.Name(c)=="Add"))continue;
                        if(access.Ancestors().OfType<IfStatementSyntax>().Any(b=>b.Condition.ToString().Contains(list+".Count",StringComparison.Ordinal)))continue;
                        Add("csv-empty-index",access,"Last-element access may encounter an empty list on the initial delimiter/empty-field path. Track current field explicitly and avoid indexing an empty buffer.");break;
                    }
                }
                // A zero-initial-count semaphore allocated locally and immediately
                // waited on cannot progress unless a separate owner releases it.
                foreach(var local in BehaviorEvidence.Direct(m).OfType<VariableDeclaratorSyntax>()){
                    if(local.Initializer?.Value is not ObjectCreationExpressionSyntax creation||creation.Type.ToString().Split('.').Last()!="SemaphoreSlim"||creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression.ToString()!="0")continue;
                    var gate=local.Identifier.ValueText;
                    var wait=calls.FirstOrDefault(c=>c.SpanStart>local.SpanStart&&BehaviorEvidence.Receiver(c)==gate&&BehaviorEvidence.Name(c) is "Wait" or "WaitAsync");
                    if(wait!=null&&!calls.Any(c=>c.SpanStart<wait.SpanStart&&BehaviorEvidence.Receiver(c)==gate&&BehaviorEvidence.Name(c)=="Release")&&BehaviorEvidence.Direct(m).OfType<IdentifierNameSyntax>().Count(n=>n.Identifier.ValueText==gate)==calls.Count(c=>BehaviorEvidence.Receiver(c)==gate))
                        Add("zero-count-local-gate",wait,"A method-local semaphore starts at zero and is waited on before any visible release or handoff. This may block indefinitely.");
                }
            }
        }
        return risks.Take(8).ToArray();
    }
    internal static void Check(){
        var unsafeCode="class Parser { void Parse(){var fields=new List<string>(); if(c==','){Use(fields[fields.Count-1]);fields.Add(\"\");}} }";
        if(!Risks([unsafeCode]).Any(r=>r.Id=="csv-empty-index")||Risks([unsafeCode.Replace("if(c==',')","if(fields.Count>0)")]).Length!=0)throw new IOException("Empty buffer semantic risk fixture failed.");
        if(!Risks(["class C{async Task Run(){var gate=new SemaphoreSlim(0);await gate.WaitAsync();gate.Release();}}"]).Any(r=>r.Id=="zero-count-local-gate"))throw new IOException("Zero gate fixture failed.");
    }
}
