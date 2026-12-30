using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace LocalDesk;
internal static class OwnershipEvidence
{
    // Bounded structured path walk. Only direct, syntactically recognized
    // semaphore operations; no claims about aliases, interprocedural effects,
    // loop invariants or arbitrary exception paths.
    internal static IEnumerable<(SyntaxNode Node,string Detail)> Findings(MethodDeclarationSyntax method,HashSet<string> gates){
        if(method.Body==null)yield break;
        foreach(string gate in gates){
            var calls=BehaviorEvidence.Direct(method).OfType<InvocationExpressionSyntax>().Where(c=>BehaviorEvidence.Receiver(c).Replace("this.","")==gate).ToArray();
            if(!calls.Any(c=>BehaviorEvidence.Name(c) is "Wait" or "WaitAsync")||!calls.Any(c=>BehaviorEvidence.Name(c)=="Release"))continue;
            var findings=new List<(SyntaxNode,string)>();
            int steps=0;
            // Model normal and explicit return/throw exits; finally applies to both.
            List<(int Held,bool Exited)> Walk(StatementSyntax s,int held,bool exited=false){
                if(++steps>1500||exited)return [(held,exited)];
                switch(s){
                    case BlockSyntax b:
                        var states=new List<(int Held,bool Exited)>{(held,false)};
                        foreach(var child in b.Statements)states=states.SelectMany(x=>Walk(child,x.Held,x.Exited)).Distinct().Take(12).ToList();
                        return states;
                    case IfStatementSyntax i:
                        // Unknown conditions branch both ways, so findings are potential risks.
                        return Walk(i.Statement,held).Concat(i.Else==null?[(held,false)]:Walk(i.Else.Statement,held)).Distinct().ToList();
                    case TryStatementSyntax t:
                        var paths=Walk(t.Block,held);
                        // Exceptions can occur at the entry or after explicit acquisition/release;
                        // catch analysis remains conservative and does not invent a successful wait.
                        foreach(var c in t.Catches)paths.AddRange(Walk(c.Block,held));
                        if(t.Finally!=null)paths=paths.SelectMany(x=>Walk(t.Finally.Block,x.Held).Select(y=>(y.Held,x.Exited||y.Exited))).Distinct().ToList();
                        return paths;
                    case ReturnStatementSyntax or ThrowStatementSyntax:
                        return [(held,true)];
                    case ExpressionStatementSyntax e:
                        var expr=e.Expression is AwaitExpressionSyntax a?a.Expression:e.Expression;
                        if(expr is InvocationExpressionSyntax inv&&BehaviorEvidence.Receiver(inv).Replace("this.","")==gate){
                            string name=BehaviorEvidence.Name(inv);
                            if(name is "Wait" or "WaitAsync"&&inv.ArgumentList.Arguments.All(arg=>arg.Expression is not LiteralExpressionSyntax lit||!lit.IsKind(SyntaxKind.NumericLiteralExpression))){return [(Math.Min(2,held+1),false)];}
                            if(name=="Release"){
                                if(held==0)findings.Add((inv,"Possible release of "+gate+" without ownership on a structured control-flow path; pair each successful wait with exactly one release. Do not use semaphore counts as an ownership flag."));
                                return [(Math.Max(0,held-1),false)];
                            }
                        }
                        return [(held,false)];
                    default:return [(held,false)];
                }
            }
            Walk(method.Body,0);
            foreach(var risk in findings.GroupBy(x=>x.Item1.SpanStart).Select(g=>g.First()))yield return risk;
        }
    }
    internal static void Check(){
        var gates=new HashSet<string>{"gate"};
        bool Warn(string body)=>Findings(CSharpSourceRoles.Parse("class C{async Task Run(){"+body+"}}").DescendantNodes().OfType<MethodDeclarationSyntax>().Single(),gates).Any();
        if(!Warn("await gate.WaitAsync();try{gate.Release();await Work();await gate.WaitAsync();try{Work();}finally{gate.Release();}}finally{gate.Release();}")||
           !Warn("await gate.WaitAsync();try{if(hit){gate.Release();return;}}finally{gate.Release();}")||
           Warn("await gate.WaitAsync();try{if(hit)return;await Work();}finally{gate.Release();}"))
            throw new IOException("Semaphore ownership path regression.");
    }
}
