using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record StaticRisk(string Id,int File,int Line,string Detail);
internal static class BehaviorEvidence
{
    internal static IEnumerable<SyntaxNode> Direct(SyntaxNode n)=>n.DescendantNodes(x=>x is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax));
    internal static string Name(InvocationExpressionSyntax i)=>i.Expression switch{
        MemberAccessExpressionSyntax m=>m.Name.Identifier.ValueText,
        SimpleNameSyntax s=>s.Identifier.ValueText,_=>""};
    internal static string Receiver(InvocationExpressionSyntax i)=>i.Expression is MemberAccessExpressionSyntax m?m.Expression.WithoutTrivia().ToString():"";
    static bool IsReceiver(InvocationExpressionSyntax i,string type)=>Receiver(i)==type||Receiver(i).EndsWith("."+type,StringComparison.Ordinal);
    static string Key(ExpressionSyntax e)=>e.WithoutTrivia().ToString().Replace("this.","",StringComparison.Ordinal);
    internal static bool Json(string[] sources){
        var calls=sources.Select(CSharpSourceRoles.Parse).SelectMany(r=>r.DescendantNodes().OfType<InvocationExpressionSyntax>()).Where(i=>IsReceiver(i,"JsonSerializer")).ToArray();
        return calls.Any(i=>Name(i) is "Serialize" or "SerializeAsync" or "SerializeToUtf8Bytes")&&calls.Any(i=>Name(i) is "Deserialize" or "DeserializeAsync");
    }
    internal static bool Cancellation(string[] sources){
        foreach(var root in sources.Select(CSharpSourceRoles.Parse))
            foreach(var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                var tokens=m.ParameterList.Parameters.Where(p=>p.Type?.ToString().Split('.').Last()=="CancellationToken").Select(p=>p.Identifier.ValueText).ToHashSet();
                if(tokens.Count==0)continue;
                foreach(var call in Direct(m).OfType<InvocationExpressionSyntax>()){
                    if(Name(call)=="ThrowIfCancellationRequested"&&tokens.Contains(Receiver(call)))return true;
                    if(Name(call) is "Register" or "CreateLinkedTokenSource"&&call.ArgumentList.Arguments.Any(a=>a.Expression is IdentifierNameSyntax id&&tokens.Contains(id.Identifier.ValueText)))return true;
                    // A call to an arbitrary helper FooAsync(ct) alone is not proof
                    // that the token reaches an operation. Inspect helper bodies
                    // separately and recognize actual cancellation-aware API calls.
                    if(Name(call) is "WaitAsync" or "Wait" or "Delay" or "WithCancellation" or "ReadAsync" or "ReadLineAsync" or "ReadToEndAsync" or "WriteAsync" or "WriteLineAsync" or "FlushAsync" or "SerializeAsync" or "DeserializeAsync" or "ReadAllTextAsync" or "WriteAllTextAsync" or "ReadAllBytesAsync" or "WriteAllBytesAsync" or "SendAsync" or "CopyToAsync"
                        &&Receiver(call).Length>0&&call.ArgumentList.Arguments.Any(a=>a.Expression is IdentifierNameSyntax id&&tokens.Contains(id.Identifier.ValueText)))return true;
                }
            }
        return false;
    }
    internal static bool ErrorHandling(string[] sources)=>sources.Select(CSharpSourceRoles.Parse).Any(r=>
        r.DescendantNodes().Any(n=>n is ThrowStatementSyntax or ThrowExpressionSyntax)||
        r.DescendantNodes().OfType<CatchClauseSyntax>().Any(c=>c.Block.Statements.Count>0)||
        r.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i=>Name(i)=="Add"&&i.ArgumentList.Arguments.Any(a=>a.Expression is ObjectCreationExpressionSyntax o&&Regex.IsMatch(o.Type.ToString(),"Error|Diagnostic|Failure",RegexOptions.IgnoreCase))));
    internal static bool Factory(string[] sources){
        foreach(var root in sources.Select(CSharpSourceRoles.Parse))
            foreach(var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                var factories=m.ParameterList.Parameters.Where(p=>p.Type?.DescendantNodesAndSelf().OfType<GenericNameSyntax>().Any(g=>g.Identifier.ValueText=="Func"&&g.TypeArgumentList.Arguments.LastOrDefault()?.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(t=>t.Identifier.ValueText is "Task" or "ValueTask")==true)==true).Select(p=>p.Identifier.ValueText).ToHashSet();
                if(factories.Count==0)continue;
                var calls=Direct(m).OfType<InvocationExpressionSyntax>().Where(i=>factories.Contains(Name(i))).ToArray();
                if(calls.Length>0&&Direct(m).OfType<AwaitExpressionSyntax>().Any())return true; // invocation + await signal, not data-flow proof
            }
        return false;
    }
    internal static StaticRisk[] Risks(string[] sources){
        var findings=new List<StaticRisk>();
        for(int file=0;file<sources.Length;file++){
            var root=CSharpSourceRoles.Parse(sources[file]);int f=file;
            void Add(string id,SyntaxNode n,string message){
                int line=n.GetLocation().GetLineSpan().StartLinePosition.Line+1;
                findings.Add(new(id,f,line,message));
            }
            var semaphores=root.DescendantNodes().OfType<VariableDeclarationSyntax>().Where(v=>v.Type.ToString().Split('.').Last()=="SemaphoreSlim").SelectMany(v=>v.Variables).Select(v=>v.Identifier.ValueText).ToHashSet();
            // Recognize fields/locals declared as ReaderWriterLockSlim and explicit Monitor calls.
            var rw=root.DescendantNodes().OfType<VariableDeclarationSyntax>().SelectMany(v=>v.Variables.Where(d=>v.Type.ToString().Split('.').Last()=="ReaderWriterLockSlim"||v.Type.IsVar&&d.Initializer?.Value is ObjectCreationExpressionSyntax o&&o.Type.ToString().Split('.').Last()=="ReaderWriterLockSlim")).Select(v=>v.Identifier.ValueText).ToHashSet();
            foreach(var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                var calls=Direct(method).OfType<InvocationExpressionSyntax>().OrderBy(c=>c.SpanStart).ToArray();
                var awaits=Direct(method).OfType<AwaitExpressionSyntax>().ToArray();
                foreach(var (node,detail) in OwnershipEvidence.Findings(method,semaphores))Add("semaphore-ownership",node,detail);
                // Recognize mutation of a field dictionary before a potentially failing save.
                // This is a conservative warning, not a transactional proof.
                var fields=root.DescendantNodes().OfType<FieldDeclarationSyntax>().Where(d=>d.Declaration.Type.ToString().Contains("Dictionary<",StringComparison.Ordinal)).SelectMany(d=>d.Declaration.Variables).Select(v=>v.Identifier.ValueText).ToHashSet();
                foreach(var mutation in Direct(method).OfType<AssignmentExpressionSyntax>().Where(a=>a.Left is ElementAccessExpressionSyntax e&&fields.Contains(e.Expression.ToString().Replace("this.","")))){
                    var save=awaits.FirstOrDefault(a=>a.SpanStart>mutation.SpanStart&&a.Expression is InvocationExpressionSyntax inv&&Regex.IsMatch(Name(inv),"Save|Persist|Commit|Write",RegexOptions.IgnoreCase));
                    if(save!=null&&!method.DescendantNodes().OfType<CatchClauseSyntax>().Any(c=>Direct(c.Block).OfType<AssignmentExpressionSyntax>().Any(a=>a.Left.ToString().Contains(((ElementAccessExpressionSyntax)mutation.Left).Expression.ToString(),StringComparison.Ordinal))))
                        Add("mutation-before-commit",mutation,"Shared dictionary is mutated before awaited persistence, without visible rollback. A failed or cancelled save can leave in-memory state ahead of committed disk state. Stage a copy, commit it, then publish the new state.");
                }
                foreach(var enter in calls.Where(c=>Name(c) is "EnterReadLock" or "EnterWriteLock" or "EnterUpgradeableReadLock"&&rw.Contains(Receiver(c).Replace("this.",""))||IsReceiver(c,"Monitor")&&Name(c)=="Enter")){
                    string exit=Name(enter).Replace("Enter","Exit",StringComparison.Ordinal);
                    bool Same(InvocationExpressionSyntax c)=>Name(c)==exit&&Receiver(c)==Receiver(enter)&&(!IsReceiver(enter,"Monitor")||c.ArgumentList.Arguments.FirstOrDefault()?.Expression.ToString()==enter.ArgumentList.Arguments.FirstOrDefault()?.Expression.ToString());
                    var release=calls.FirstOrDefault(c=>c.SpanStart>enter.SpanStart&&Same(c));
                    var awaited=awaits.FirstOrDefault(a=>a.SpanStart>enter.SpanStart&&(release==null||a.SpanStart<release.SpanStart));
                    if(awaited!=null)Add("thread-affine-await",awaited,"Thread-affine lock acquired before await and not visibly released until afterwards; continuation can run on a different thread or deadlock. Use an async-safe gate or release before awaiting.");
                }
                // Read-to-write handoff with a cached node can race with eviction by another thread.
                foreach(var read in calls.Where(c=>Name(c)=="ExitReadLock"&&rw.Contains(Receiver(c).Replace("this.","")))){
                    var write=calls.FirstOrDefault(c=>c.SpanStart>read.SpanStart&&Receiver(c)==Receiver(read)&&Name(c)=="EnterWriteLock");
                    if(write==null)continue;
                    var prior=calls.LastOrDefault(c=>c.SpanStart<read.SpanStart&&Name(c)=="TryGetValue");
                    if(prior==null)continue;
                    var node=prior.ArgumentList.Arguments.SelectMany(a=>a.Expression.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>()).FirstOrDefault()?.Identifier.ValueText;
                    if(node==null)continue;
                    var use=calls.FirstOrDefault(c=>c.SpanStart>write.SpanStart&&Name(c) is "Remove" or "AddFirst" or "AddLast"&&c.ArgumentList.Arguments.Any(a=>a.Expression.ToString()==node));
                    if(use!=null&&!calls.Any(c=>c.SpanStart>write.SpanStart&&c.SpanStart<use.SpanStart&&Name(c)=="TryGetValue"))
                        Add("stale-lock-handoff",use,"A cached node is used after releasing the read lock and acquiring the write lock without a visible lookup recheck. Another writer may invalidate it.");
                }
                foreach(var move in calls.Where(i=>IsReceiver(i,"File")&&Name(i)=="Move"&&i.ArgumentList.Arguments.Count>=2)){
                    string dest=Key(move.ArgumentList.Arguments[1].Expression);
                    var deletion=calls.LastOrDefault(i=>i.SpanStart<move.SpanStart&&IsReceiver(i,"File")&&Name(i)=="Delete"&&i.ArgumentList.Arguments.Count==1&&Key(i.ArgumentList.Arguments[0].Expression)==dest);
                    if(deletion!=null)Add("delete-before-move",deletion,"Destination is deleted before moving the temporary file. The delete/move gap can lose committed data on failure. Use a same-volume atomic replacement without deleting first.");
                }
            }
            foreach(var c in root.DescendantNodes().OfType<CatchClauseSyntax>()){
                if(Direct(c.Block).Any(n=>n is ThrowStatementSyntax or ThrowExpressionSyntax))continue;
                var destructive=Direct(c.Block).OfType<AssignmentExpressionSyntax>().FirstOrDefault(a=>a.Right is ObjectCreationExpressionSyntax o&&o.Type.ToString().Contains("Dictionary",StringComparison.Ordinal)&&o.ArgumentList?.Arguments.Count==0);
                if(destructive!=null&&c.Ancestors().OfType<MethodDeclarationSyntax>().Any(m=>Regex.IsMatch(m.Identifier.ValueText,"Load|Recover|Restore|Read",RegexOptions.IgnoreCase)))
                    Add("destructive-recovery",destructive,"Recovery catch replaces state with a new empty dictionary; corruption or I/O errors can be silently treated as an empty store. Preserve committed data and report or recover from a validated backup.");
            }
        }
        findings.AddRange(CsvEdgeEvidence.Risks(sources));
        findings.AddRange(SemanticRiskEvidence.Risks(sources));
        findings.AddRange(TypedRiskEvidence.Risks(sources));
        findings.AddRange(LinkedNodeEvidence.Risks(sources));
        return findings.GroupBy(x=>(x.Id,x.File,x.Line)).Select(g=>g.First()).Take(16).ToArray();
    }
    internal static List<AnswerRequirement> Refine(List<AnswerRequirement> rows,string[] sources){
        foreach(var warning in ArchitectureSignals.Findings(sources).Where(s=>s.StartsWith("Semaphore:")||s.StartsWith("Async lock:"))){
            string id=warning.StartsWith("Semaphore:")?"risk-semaphore-acquisition":"risk-await-in-lock";
            if(rows.Any(r=>r.Detail.Contains(warning,StringComparison.Ordinal)))continue;
            if(rows.Any(r=>r.Id==id))continue;
            rows.Add(new(id,"Use balanced, asynchronous-safe synchronization.","Missing or incomplete",warning+" Static structural warning."));
        }
        foreach(var g in Risks(sources).GroupBy(x=>x.Id)){
            string desc=g.Key switch{
                "csv-empty-record"=>"Retain a record containing a single empty quoted field.",
                "csv-quote-state"=>"Enforce valid opening and closing quote transitions.",
                "semaphore-ownership"=>"Balance semaphore ownership on each control-flow path.",
                "mutation-before-commit"=>"Publish in-memory state only after successful persistence, or restore it on failure.",
                "thread-affine-await"=>"Avoid holding thread-affine locks across await.",
                "stale-lock-handoff"=>"Revalidate shared state across lock handoffs.",
                "delete-before-move"=>"Do not delete committed state before atomic replacement.",
                "non-atomic-copy"=>"Use atomic replacement rather than copying over committed state.",
                "ignored-gate-result"=>"Check timed wait success before assuming semaphore ownership.",
                "stale-linked-node"=>"Keep cached linked-list node references attached after reordering.",
                "destructive-recovery"=>"Do not silently replace corrupted committed state with empty data.",
                _=>g.Key};
            rows.Add(new("risk-"+g.Key,desc,"Missing or incomplete",string.Join(" ",g.Take(3).Select(x=>$"Source{x.File}.cs line {x.Line}: {x.Detail}"))+" Static structural warning; behavior not executed."));
        }
        return rows;
    }
    internal static void Check(){
        OwnershipEvidence.Check();MethodRepair.Check();TargetedTestRepair.Check();CsvEdgeEvidence.Check();CodingRegression.Check();SemanticRiskEvidence.Check();TypedRiskEvidence.Check();LinkedNodeEvidence.Check();
        string json="public class Fixture { void F(){ JsonSerializer.Serialize(data); JsonSerializer.Deserialize<Dictionary<string,List<string>>>(text); } }";
        if(!Json([json])||Json(["public class Fixture { string s=\"JsonSerializer.Serialize(data); JsonSerializer.Deserialize<T>(s)\"; }"]))throw new IOException("JSON syntax evidence fixture failed.");
        if(!Cancellation(["public class Fixture { async Task Save(CancellationToken ct){ await writer.FlushAsync(ct); } }"])||Cancellation(["public class Fixture { async Task Save(CancellationToken ct){ await writer.FlushAsync(); } }"]))throw new IOException("Cancellation propagation fixture failed.");
        if(Cancellation(["public class Fixture { async Task Save(CancellationToken ct){ await SaveInnerAsync(ct); } async Task SaveInnerAsync(CancellationToken ct){ await writer.FlushAsync(); } }"]))throw new IOException("Cancellation forwarded to unused helper incorrectly counted.");
        string unsafeCode="public class Fixture { ReaderWriterLockSlim gate = new(); async Task Save(){ gate.EnterWriteLock(); try { await Work(); File.Delete(path); File.Move(temp,path); } finally { gate.ExitWriteLock(); } } void Load(){try{Read();}catch{data=new Dictionary<string,string>();}} }";
        var risks=Risks([unsafeCode]).Select(r=>r.Id).ToHashSet();
        if(!risks.SetEquals(["thread-affine-await","delete-before-move","destructive-recovery"]))throw new IOException("Behavior risk fixture failed: "+string.Join(",",risks));
        string safeCode="public class Fixture { ReaderWriterLockSlim gate = new(); async Task Save(){ gate.EnterWriteLock(); try { SaveSnapshot(); } finally { gate.ExitWriteLock(); } await Work(); File.Move(temp,path,true); } }";
        if(Risks([safeCode]).Length!=0)throw new IOException("Safe async/atomic fixture flagged.");
        string race="public class Fixture { ReaderWriterLockSlim gate=new(); void F(){gate.EnterReadLock(); if(cache.TryGetValue(key,out var node)){gate.ExitReadLock();gate.EnterWriteLock();list.Remove(node);gate.ExitWriteLock();}} }";
        if(!Risks([race]).Any(x=>x.Id=="stale-lock-handoff"))throw new IOException("Lock handoff fixture failed.");
        string factory="public class Fixture { async Task<int> Get(Func<string,Task<int>> make){ var pending=make(key); return await pending; } }";
        if(!Factory([factory]))throw new IOException("Async factory alias fixture failed.");
    }
}
