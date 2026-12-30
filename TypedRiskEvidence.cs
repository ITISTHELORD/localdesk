using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class TypedRiskEvidence
{
    // Resolve only actual framework method symbols against trusted runtime
    // metadata. No source emit, reflection over generated code or execution.
    static readonly Lazy<MetadataReference[]> References=new(()=>{
        var trusted=(AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries);
        string[] names=["System.Private.CoreLib","System.Runtime","System.Threading","System.Threading.Tasks","System.IO.FileSystem","System.IO","System.Collections","System.Collections.Concurrent","System.Linq","System.Text.Json"];
        return trusted.Where(p=>names.Contains(Path.GetFileNameWithoutExtension(p),StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Select(p=>(MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
    });
    internal static MetadataReference[] RuntimeReferences=>References.Value;
    internal static StaticRisk[] Risks(string[] sources){
        if(sources.Length==0||sources.Length>12||sources.Sum(s=>s.Length)>100000||!sources.Any(s=>s.Contains(".Copy(",StringComparison.Ordinal)||s.Contains(".Wait(",StringComparison.Ordinal)||s.Contains(".WaitAsync(",StringComparison.Ordinal)))return [];
        var result=new List<StaticRisk>();
        try{
            var trees=sources.Select(s=>CSharpSyntaxTree.ParseText(s)).ToArray();
            var compilation=CSharpCompilation.Create("LocalDeskStaticInspection",trees,References.Value,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            for(int i=0;i<trees.Length;i++){
                var model=compilation.GetSemanticModel(trees[i]);
                var root=trees[i].GetRoot();
                foreach(var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(x=>BehaviorEvidence.Name(x) is "Copy" or "Wait" or "WaitAsync").Take(120)){
                    if(model.GetSymbolInfo(inv).Symbol is not IMethodSymbol symbol)continue;
                    string type=symbol.ContainingType.ToDisplayString();
                    var owner=inv.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                    if(owner==null)continue;
                    void Add(string id,string detail)=>result.Add(new(id,i,inv.GetLocation().GetLineSpan().StartLinePosition.Line+1,detail));
                    if(type=="System.IO.File"&&symbol.Name=="Copy"&&inv.ArgumentList.Arguments.Count>=2&&Regex.IsMatch(owner.Identifier.ValueText,"Save|Persist|Commit|Set|Write",RegexOptions.IgnoreCase)){
                        string source=inv.ArgumentList.Arguments[0].Expression.ToString();
                        string dest=inv.ArgumentList.Arguments[1].Expression.ToString();
                        if(Regex.IsMatch(source,"tmp|temp",RegexOptions.IgnoreCase)&&!Regex.IsMatch(dest,"tmp|temp|backup|bak",RegexOptions.IgnoreCase))
                            Add("non-atomic-copy","Framework File.Copy from a temporary path to a committed destination can expose a partial overwrite; use a same-filesystem atomic replacement and preserve committed state on failure.");
                    }
                    if(type=="System.Threading.SemaphoreSlim"&&(symbol.ReturnType.SpecialType==SpecialType.System_Boolean||symbol.ReturnType is INamedTypeSymbol t&&t.Name=="Task"&&t.TypeArguments.Length==1&&t.TypeArguments[0].SpecialType==SpecialType.System_Boolean)){
                        SyntaxNode n=inv;
                        if(n.Parent is AwaitExpressionSyntax a)n=a;
                        if(n.Parent is ExpressionStatementSyntax)
                            Add("ignored-gate-result","A timed SemaphoreSlim wait returns whether ownership was acquired, but the result is discarded. Do not enter the protected region or release unless the wait succeeded.");
                    }
                }
            }
        }catch(Exception e) when(e is IOException or BadImageFormatException or ArgumentException or InvalidOperationException){
            // Missing runtime metadata means no typed finding, never a proof of safety.
        }
        return result.DistinctBy(x=>(x.Id,x.File,x.Line)).Take(8).ToArray();
    }
    internal static void Check(){
        string code="using System.IO; using System.Threading; using System.Threading.Tasks; class Store{void Commit(string temp,string path){File.Copy(temp,path,true);} void Work(SemaphoreSlim gate){gate.Wait(0); }\n async Task Run(SemaphoreSlim gate){await gate.WaitAsync(5);} void Safe(SemaphoreSlim gate){if(gate.Wait(0)){gate.Release();}}}";
        var risks=Risks([code]);
        if(risks.Count(r=>r.Id=="non-atomic-copy")!=1||risks.Count(r=>r.Id=="ignored-gate-result")!=2)throw new IOException("Typed framework risk fixture failed: "+string.Join(",",risks.Select(r=>r.Id)));
        if(Risks(["class File{public static void Copy(string a,string b,bool c){}} class Store{void Commit(string temp,string path){File.Copy(temp,path,true);}}"]).Length!=0)throw new IOException("User-defined File.Copy incorrectly classified.");
    }
}
