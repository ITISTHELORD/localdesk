using System.Text.RegularExpressions;
namespace LocalDesk;
public sealed record CodingWorkflowResult(string Digest,int Attempts,int Complete,int Compiled,int Checked=0);
internal static class CodingWorkflow
{
    internal const string Markdown="markdown-v1",Structured="structured-v1",Components="components-v1";
    internal static bool Large(string q)=>Regex.IsMatch(q,@"\b(?:multi.file|multiple source files|separate source files|multiple projects|multi.project|large codebase|full solution|complete application|component.by.component)\b",RegexOptions.IgnoreCase);
    internal static string Choose(string question,int budget,bool focused,CodingWorkflowResult? structured,CodingWorkflowResult? components,string? digest){
        if(!Large(question)||!focused||budget<8192)return Markdown;
        if(Trusted(structured,digest)&&structured!.Complete/(double)structured.Attempts>=0.8&&CompilationRate(structured,digest) is >=0.6)return Structured;
        if(Trusted(components,digest)&&(components!.Complete/(double)components.Attempts<0.6||CompilationRate(components,digest) is <0.5))return Markdown;
        return budget>=12288?Components:Markdown;
    }
    internal static bool Trusted(CodingWorkflowResult? r,string? digest)=>r!=null&&digest!=null&&r.Digest==digest&&r.Attempts>=3;
    internal static double? CompilationRate(CodingWorkflowResult? r,string? digest)=>Trusted(r,digest)&&r!.Checked>=3?(double)r.Compiled/r.Checked:null;
    internal static double? Score(CodingWorkflowResult? r,string? digest)=>CompilationRate(r,digest) is double rate?(r!.Complete/(double)r.Attempts+rate)/2:null;
    internal static CodingWorkflowResult Observe(CodingWorkflowResult? old,string digest,bool complete,bool? compiled){
        if(old?.Digest!=digest)old=new(digest,0,0,0);
        // Keep the most recent approximate 20 observations, allowing recovery from older failures.
        int a=old.Attempts,c=old.Complete,v=old.Compiled,k=old.Checked;
        if(a>=20){a/=2;c=Math.Min(a,c/2);k=Math.Min(c,k/2);v=Math.Min(k,v/2);}
        return new(digest,a+1,c+(complete?1:0),v+(complete&&compiled==true?1:0),k+(complete&&compiled.HasValue?1:0));
    }
    internal static string Key(string model,string route)=>model+"|"+route+"|compile-evidence-v2";
    internal static int RecoveryBudget(int total,int initial,IReadOnlyList<GenerationSpeed> speeds){
        int spent=speeds.Count>0&&speeds.All(s=>s.Finished&&!s.TokenCountEstimated&&s.Tokens>0)?speeds.Sum(s=>s.Tokens):initial;
        return Math.Clamp(total-spent,0,total);
    }
    internal static bool SchemaFailure(Exception e)=>Regex.IsMatch(e.Message,@"(?:json schema|response format|structured output|schema validation|unsupported format|invalid format|failed to parse schema)",RegexOptions.IgnoreCase)
        &&!Regex.IsMatch(e.Message,@"(?:memory|out of memory|cuda|allocation|timeout|timed out|connection|network)",RegexOptions.IgnoreCase);
    internal static bool HasImplementation(string rendered)=>ChatAnswerChecks.Sources(rendered).Any(s=>CSharpSourceRoles.Parse(s).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Any(m=>m.Body!=null||m.ExpressionBody!=null));
    internal static void Check(){
        if(Choose("Implement a C# LRU cache with tests.",16000,true,null,null,null)!=Markdown)throw new IOException("Small task incorrectly split.");
        if(Choose("Build a full solution.",16000,true,null,null,null)!=Components)throw new IOException("Large task routing regression.");
        var bad=new CodingWorkflowResult("x",3,0,0);
        if(Choose("Build a full solution.",16000,true,null,bad,"x")!=Markdown||Score(bad,"other")!=null)throw new IOException("Workflow learning regression.");
        var unavailable=Observe(Observe(Observe(null,"x",true,null),"x",true,null),"x",true,null);
        if(CompilationRate(unavailable,"x")!=null||Choose("Build a full solution.",16000,true,unavailable,null,"x")!=Components)
            throw new IOException("Unavailable compiler evidence fixture.");
        var verified=Observe(Observe(Observe(null,"x",true,true),"x",true,true),"x",true,true);
        if(CompilationRate(verified,"x")!=1||Choose("Build a full solution.",16000,true,verified,null,"x")!=Structured)
            throw new IOException("Compiler-aware route fixture.");
        if(RecoveryBudget(6000,3000,[])!=3000||RecoveryBudget(6000,3000,[new GenerationSpeed(50,1500,false,true,false)])!=4500||RecoveryBudget(1000,800,[new GenerationSpeed(50,1100,false,true,false)])!=0)throw new IOException("Recovery token budgeting regression.");
        if(!SchemaFailure(new IOException("Unsupported format: JSON schema"))||SchemaFailure(new IOException("JSON schema allocation failed: out of memory")))throw new IOException("Schema error classification regression.");
        if(CSharpSourceRoles.ValidComponent("namespace X; public class A {}",["namespace X; public class A {}"],out _)||!CSharpSourceRoles.ValidComponent("namespace Y; public class A {}",["namespace X; public class A {}"],out _))throw new IOException("Duplicate component validation regression.");
    }
}
public sealed partial class MainWindow
{
    void SaveFailedCodingOutput(string label,string raw,string reason){
        try{
            var dir=Path.Combine(store.Root,"diagnostics","coding");Directory.CreateDirectory(dir);
            var file=Path.Combine(dir,DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")+".txt");
            File.WriteAllText(file,label+"\nReason: "+reason+"\n\n"+raw[..Math.Min(raw.Length,120000)]);
            AddActivity("review","Unverified "+label+" saved locally: "+file);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){AddActivity("review","Unable to save coding diagnostics: "+e.Message);}
    }
    async Task RecordCodingWorkflow(string model,string? digest,string route,bool complete,bool? compiled,CancellationToken ct){
        if(string.IsNullOrEmpty(digest))return;
        try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));
            if(await QualitySuite.Digest(ollama,model,timeout.Token)!=digest)return;
        }catch(Exception) when(!ct.IsCancellationRequested){return;}
        string key=CodingWorkflow.Key(model,route);
        preferences.CodingWorkflows[key]=CodingWorkflow.Observe(preferences.CodingWorkflows.GetValueOrDefault(key),digest,complete,compiled);
        try{preferences.Save(store.Root);}catch(IOException e){AddActivity("review","Could not save workflow evidence: "+e.Message);}
    }
}
