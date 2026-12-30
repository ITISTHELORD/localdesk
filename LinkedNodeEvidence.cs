using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace LocalDesk;
internal static class LinkedNodeEvidence
{
    internal sealed record Finding(int File,int Start,int Length,string Node,int Line);
    internal static Finding[] Inspect(string[] sources){
        if(sources.Length==0||sources.Length>12||sources.Sum(s=>s.Length)>100000||!sources.Any(s=>s.Contains("LinkedList")&&s.Contains(".Remove")&&(s.Contains(".AddFirst")||s.Contains(".AddLast"))))return [];
        var hits=new List<Finding>();
        try{
            var trees=sources.Select(s=>CSharpSyntaxTree.ParseText(s)).ToArray();
            var comp=CSharpCompilation.Create("LinkedNodeInspection",trees,TypedRiskEvidence.RuntimeReferences,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            for(int i=0;i<trees.Length;i++){
                var model=comp.GetSemanticModel(trees[i]);
                foreach(var block in trees[i].GetRoot().DescendantNodes().OfType<BlockSyntax>().Take(500)){
                    for(int j=0;j+2<block.Statements.Count;j++){
                        if(block.Statements[j] is not ExpressionStatementSyntax rem||rem.Expression is not InvocationExpressionSyntax remove||
                           block.Statements[j+1] is not ExpressionStatementSyntax add||add.Expression is not InvocationExpressionSyntax insert||
                           block.Statements[j+2] is not ReturnStatementSyntax)continue;
                        if(remove.Expression is not MemberAccessExpressionSyntax rm||insert.Expression is not MemberAccessExpressionSyntax ins||
                           rm.Expression.ToString()!=ins.Expression.ToString()||remove.ArgumentList.Arguments.Count!=1||insert.ArgumentList.Arguments.Count!=1)continue;
                        if(model.GetSymbolInfo(remove).Symbol is not IMethodSymbol r||model.GetSymbolInfo(insert).Symbol is not IMethodSymbol a||
                           r.Name!="Remove"||a.Name is not ("AddFirst" or "AddLast")||r.ContainingType.OriginalDefinition.ToDisplayString()!="System.Collections.Generic.LinkedList<T>"||
                           !SymbolEqualityComparer.Default.Equals(r.ContainingType,a.ContainingType)||r.Parameters.Length!=1||r.Parameters[0].Type is not INamedTypeSymbol nt||nt.OriginalDefinition.ToDisplayString()!="System.Collections.Generic.LinkedListNode<T>"||
                           a.ReturnsVoid||!SymbolEqualityComparer.Default.Equals(a.ReturnType,nt))continue;
                        if(remove.ArgumentList.Arguments[0].Expression is not MemberAccessExpressionSyntax node||
                           insert.ArgumentList.Arguments[0].Expression is not MemberAccessExpressionSyntax value||value.Name.Identifier.ValueText!="Value"||
                           value.Expression.ToString()!=node.ToString())continue;
                        // Require a stable local/parameter receiver, field or auto-property
                        // node, and a field list receiver. Avoid rewriting arbitrary getters.
                        if(node.Expression is not IdentifierNameSyntax id||model.GetSymbolInfo(id).Symbol is not (ILocalSymbol or IParameterSymbol)||
                           model.GetSymbolInfo(rm.Expression).Symbol is not IFieldSymbol||
                           model.GetSymbolInfo(node).Symbol is not (IFieldSymbol or IPropertySymbol))continue;
                        if(model.GetSymbolInfo(node).Symbol is IPropertySymbol prop&&
                           !prop.DeclaringSyntaxReferences.Any(sr=>sr.GetSyntax() is ParameterSyntax||sr.GetSyntax() is PropertyDeclarationSyntax pd&&pd.AccessorList?.Accessors.All(ac=>ac.Body==null&&ac.ExpressionBody==null)==true))continue;
                        hits.Add(new(i,value.SpanStart,value.Span.Length,node.ToString(),insert.GetLocation().GetLineSpan().StartLinePosition.Line+1));
                    }
                }
            }
        }catch(Exception e) when(e is IOException or BadImageFormatException or ArgumentException or InvalidOperationException){}
        return hits.Take(8).ToArray();
    }
    internal static StaticRisk[] Risks(string[] sources)=>Inspect(sources).Select(h=>new StaticRisk("stale-linked-node",h.File,h.Line,"A stored LinkedListNode is removed, then its Value is added as a new node before returning. The cached node reference remains detached. Reinsert the same node or update all owners of the replacement node.")).ToArray();
    internal static string Propose(string draft,out string action){
        action="";
        var locs=ChatAnswerChecks.SourceLocations(draft);
        var hits=Inspect(locs.Select(l=>l.Text).ToArray());
        if(hits.Length==0)return draft;
        var hit=hits[0];var loc=locs[hit.File];
        action="Reinserted the existing detached LinkedListNode using the node overload instead of allocating a new node from its value.";
        return draft.Remove(loc.Start+hit.Start,hit.Length).Insert(loc.Start+hit.Start,hit.Node);
    }
    internal static void Check(){
        var source="using System.Collections.Generic; record Entry(LinkedListNode<int> Node); class Cache{readonly LinkedList<int> list=new(); int Hit(Entry entry){list.Remove(entry.Node);list.AddFirst(entry.Node.Value);return entry.Node.Value;}}";
        string f=new((char)96,3);var draft=f+"csharp\n"+source+"\n"+f;
        if(Risks([source]).Length!=1||!Propose(draft,out var action).Contains("list.AddFirst(entry.Node);")||action.Length==0||Risks([source.Replace("AddFirst(entry.Node.Value)","AddFirst(entry.Node)")]).Length!=0)throw new IOException("Linked-node repair fixture failed.");
        if(Risks([source.Replace("return entry.Node.Value;","entry = new Entry(list.First!);return entry.Node.Value;")]).Length!=0)throw new IOException("Updated owner incorrectly flagged.");
        // Host-authored framework fixture only; no generated source is loaded.
        var list=new LinkedList<int>();var cached=list.AddFirst(42);list.Remove(cached);list.AddFirst(cached.Value);
        if(cached.List!=null)throw new IOException("Expected detached original node.");
        list.Clear();list.AddFirst(cached);
        for(int i=0;i<3;i++){list.Remove(cached);list.AddFirst(cached);}
        if(cached.List!=list||list.Count!=1||cached.Value!=42)throw new IOException("Stable linked-node behavior fixture failed.");
    }
}
