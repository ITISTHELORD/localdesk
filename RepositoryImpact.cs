using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace LocalDesk;
internal sealed record ImpactEdge(string Source,string Target,string Symbol,int Line);
internal sealed record ImpactRow(int Depth,string File,string Via,string EvidenceFile,int Line,bool Test){
    public override string ToString()=>$"{(Test?"[test] ":"")}{new string(' ',Math.Min(Depth,4)*2)}{File} — {Via} at {EvidenceFile}:{Line}";
}
internal sealed record ImpactReport(string[] Roots,ImpactRow[] Consumers,ImpactRow[] Dependencies,int Files,int Edges,bool Limited);
internal static class RepositoryImpact
{
    internal static ImpactReport Analyze(string root,Dictionary<string,IndexedSource> docs,string query,CancellationToken ct){
        var trees=new Dictionary<string,CompilationUnitSyntax>(StringComparer.OrdinalIgnoreCase);
        var symbols=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        bool limited=false;long chars=0;
        foreach(var pair in docs.Where(p=>p.Key.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase)){
            ct.ThrowIfCancellationRequested();
            var text=string.Join("\n",pair.Value.Lines);
            if(trees.Count>=700||chars+text.Length>10000000){limited=true;break;}
            chars+=text.Length;
            string rel=Path.GetRelativePath(root,pair.Key);
            var syntax=CSharpSyntaxTree.ParseText(text,cancellationToken:ct).GetCompilationUnitRoot(ct);trees[rel]=syntax;
            foreach(var type in syntax.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()){
                string name=type.Identifier.ValueText;
                if(!symbols.TryGetValue(name,out var files))symbols[name]=files=new(StringComparer.OrdinalIgnoreCase);
                files.Add(rel);
            }
        }
        var unique=symbols.Where(x=>x.Value.Count==1).ToDictionary(x=>x.Key,x=>x.Value.Single(),StringComparer.Ordinal);
        var edges=new List<ImpactEdge>();var seen=new HashSet<(string,string,string)>();
        foreach(var pair in trees){
            ct.ThrowIfCancellationRequested();
            foreach(var id in pair.Value.DescendantNodes().OfType<SimpleNameSyntax>()){
                if(!unique.TryGetValue(id.Identifier.ValueText,out var target)||target==pair.Key)continue;
                if(seen.Add((pair.Key,target,id.Identifier.ValueText)))edges.Add(new(pair.Key,target,id.Identifier.ValueText,id.GetLocation().GetLineSpan().StartLinePosition.Line+1));
                if(edges.Count>=15000){limited=true;break;}
            }
            if(edges.Count>=15000)break;
        }
        var roots=trees.Keys.Where(f=>f.Equals(query,StringComparison.OrdinalIgnoreCase)||Path.GetFileName(f).Equals(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(roots.Length==0)roots=unique.Where(p=>p.Key.Equals(query,StringComparison.OrdinalIgnoreCase)).Select(p=>p.Value).Distinct().ToArray();
        if(roots.Length==0)roots=trees.Keys.Where(f=>f.Contains(query,StringComparison.OrdinalIgnoreCase)).Take(12).ToArray();
        ImpactRow[] Traverse(bool reverse){
            var rows=new List<ImpactRow>();var visited=new HashSet<string>(roots,StringComparer.OrdinalIgnoreCase);
            var queue=new Queue<(string File,int Depth)>(roots.Select(f=>(f,0)));
            var lookup=edges.ToLookup(e=>reverse?e.Target:e.Source,StringComparer.OrdinalIgnoreCase);
            while(queue.TryDequeue(out var item)&&rows.Count<150){
                ct.ThrowIfCancellationRequested();
                if(item.Depth>=4){if(lookup[item.File].Any(e=>!visited.Contains(reverse?e.Source:e.Target)))limited=true;continue;}
                foreach(var e in lookup[item.File]){
                    var next=reverse?e.Source:e.Target;
                    if(!visited.Add(next))continue;
                    bool test=next.Contains("test",StringComparison.OrdinalIgnoreCase);
                    rows.Add(new(item.Depth+1,next,e.Symbol,e.Source,e.Line,test));queue.Enqueue((next,item.Depth+1));
                    if(rows.Count>=150){limited=true;break;}
                }
            }
            return rows.ToArray();
        }
        var consumers=Traverse(true);var dependencies=Traverse(false);
        return new(roots,consumers,dependencies,trees.Count,edges.Count,limited);
    }
    internal static void Check(string root){
        var docs=new Dictionary<string,IndexedSource>();
        foreach(var (name,code) in new[]{("A.cs","class Alpha {}"),("B.cs","class Beta { Alpha a; }"),("Tests.cs","class BetaTests { Beta b; }"),("Comment.cs","class Unrelated { string x=\"Alpha\"; /* Alpha */ }")})
            docs[Path.Combine(root,name)]=new(code.Length,DateTime.UtcNow,[code]);
        var r=Analyze(root,docs,"Alpha",CancellationToken.None);
        if(r.Consumers.Length!=2||r.Consumers[1].Depth!=2||!r.Consumers[1].Test||r.Dependencies.Length!=0)throw new IOException("Repository impact fixture failed.");
        if(Analyze(root,docs,"Beta",CancellationToken.None).Dependencies.Single().File!="A.cs")throw new IOException("Dependency direction fixture failed.");
    }
}
