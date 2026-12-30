using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ArchitectureSignals
{
    internal static List<AnswerRequirement> Refine(List<AnswerRequirement> rows,string[] sources){
        if(sources.Length==0)return rows;
        var roots=sources.Select(CSharpSourceRoles.Parse).ToArray();
        var calls=roots.SelectMany(r=>r.DescendantNodes().OfType<InvocationExpressionSyntax>()).Select(x=>x.Expression.ToString()).ToArray();
        bool Call(string pattern)=>calls.Any(x=>Regex.IsMatch(x,pattern));
        var methods=roots.SelectMany(r=>r.DescendantNodes().OfType<MethodDeclarationSyntax>()).ToArray();
        bool sequential=methods.Any(m=>m.DescendantNodes().OfType<ForEachStatementSyntax>().Any(loop=>loop.Statement.DescendantNodesAndSelf().OfType<AwaitExpressionSyntax>().Any(a=>Regex.IsMatch(a.Expression.ToString(),@"\b(?:Process|Execute|Run|Handle)\w*Async\s*\("))));
        bool concurrent=Call(@"(?:Task\.(?:WhenAll|Run|WhenAny)|Parallel\.ForEachAsync|ThreadPool\.QueueUserWorkItem)$")||Call(@"(?:Channel\.CreateBounded|Task\.Factory\.StartNew)$");
        var statements=roots.SelectMany(r=>r.DescendantNodes().OfType<AssignmentExpressionSyntax>()).ToArray();
        bool persistedRecovery=statements.Any(a=>Regex.IsMatch(a.Left.ToString(),@"(?:Status|State)$")&&Regex.IsMatch(a.Right.ToString(),@"\.(?:Pending|Queued|Ready)$"));
        bool recoveryMethod=methods.Any(m=>Regex.IsMatch(m.Identifier.ValueText,@"(?:Load|Recover|Restore|Resume|Requeue)",RegexOptions.IgnoreCase)&&m.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a=>Regex.IsMatch(a.Left.ToString(),@"(?:Status|State)$")&&Regex.IsMatch(a.Right.ToString(),@"\.(?:Pending|Queued|Ready)$")));
        bool directFileWrite=Call(@"(?:^|\.)File\.WriteAll(?:Text|Bytes)(?:Async)?$");
        bool atomic=Call(@"(?:^|\.)File\.(?:Move|Replace)$")||Call(@"(?:BeginTransaction|Commit|CommitAsync)$");
        var findings=Findings(sources);
        var obsolete=findings.Where(s=>s.StartsWith("Obsolete serializer:")).ToArray();
        if(obsolete.Length>0)rows.Add(new("serialization-safety","Use supported safe serialization for persistent state.","Missing or incomplete",string.Join(" ",obsolete)));
        for(int i=0;i<rows.Count;i++){
            var row=rows[i];string? concern=null;
            if(row.Id=="concurrency"&&sequential&&!concurrent)concern="Observed an awaited processing call inside a sequential foreach, with no recognised concurrent dispatch.";
            if(row.Id=="durability"&&directFileWrite&&!atomic)concern="Direct file write without observed atomic replacement or transaction.";
            else if(row.Id=="durability"&&methods.Any(m=>Regex.IsMatch(m.Identifier.ValueText,@"(?:LoadState|Recover|Restore)",RegexOptions.IgnoreCase))&&!recoveryMethod&&persistedRecovery)concern="Pending-state assignment exists, but not inside a recognised recovery method.";
            else if(row.Id=="durability"&&methods.Any(m=>Regex.IsMatch(m.Identifier.ValueText,@"(?:LoadState|Recover|Restore)",RegexOptions.IgnoreCase))&&!persistedRecovery)concern="Recovery method present, but no observed requeue/reset of interrupted tasks.";
            if(row.Id=="concurrency"&&findings.Any(s=>s.StartsWith("Semaphore:")))concern=string.Join(" ",findings.Where(s=>s.StartsWith("Semaphore:")));
            if(row.Id=="errors"&&findings.Any(s=>s.StartsWith("Async lock:")))concern=string.Join(" ",findings.Where(s=>s.StartsWith("Async lock:")));
            if(concern!=null)rows[i]=row with {Status="Missing or incomplete",Detail=concern+" Static heuristic; not a behavioral test."};
        }
        return rows;
    }
    internal static string[] Findings(string[] sources){
        var result=new List<string>();
        foreach(var source in sources){
            var root=CSharpSourceRoles.Parse(source);
            if(root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n=>n.Identifier.ValueText=="BinaryFormatter"))
                result.Add("Obsolete serializer: BinaryFormatter is unsafe for deserialization and unsupported in modern .NET; use a supported data-only format such as System.Text.Json.");
            foreach(var l in root.DescendantNodes().OfType<LockStatementSyntax>()){
                // Ignore awaits inside nested lambdas/local functions: they do not
                // directly await while the lock is held.
                if(l.Statement.DescendantNodes(n=>n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<AwaitExpressionSyntax>().Any())
                    result.Add("Async lock: direct await inside lock; use a suitable asynchronous gate.");
            }
            foreach(var t in root.DescendantNodes().OfType<TryStatementSyntax>().Where(x=>x.Finally!=null)){
                var waits=t.Block.DescendantNodes(n=>n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<InvocationExpressionSyntax>()
                    .Where(x=>x.Expression is MemberAccessExpressionSyntax m&&m.Name.Identifier.ValueText=="WaitAsync").Select(x=>((MemberAccessExpressionSyntax)x.Expression).Expression.ToString()).Distinct();
                foreach(var gate in waits){
                    var releases=t.Finally!.Block.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(x=>x.Expression is MemberAccessExpressionSyntax m&&m.Name.Identifier.ValueText=="Release"&&m.Expression.ToString()==gate);
                    if(releases.Any(x=>!x.Ancestors().TakeWhile(a=>a!=t.Finally).Any(a=>a is IfStatementSyntax||a is ConditionalExpressionSyntax)))
                        result.Add("Semaphore: "+gate+" is awaited inside try and released unconditionally in finally; cancellation before acquisition may over-release.");
                }
            }
        }
        return result.Distinct().Take(8).ToArray();
    }
    internal static void Check(){
        var rows=new List<AnswerRequirement>{new("concurrency","concurrency","Implementation signals present",""),new("durability","durability","Implementation signals present","")};
        var src="public class Scheduler { async Task Start(){ foreach(var t in tasks) { await ProcessAsync(t); } } void SaveState(){ File.WriteAllText(path,json); } }";
        if(Refine(rows,[src]).Any(r=>r.Status!="Missing or incomplete"))throw new IOException("Architecture warning regression.");
        var unsafeCode="public class Fixture { async Task Run(){ lock(gate){ await Save(); } try { await slots.WaitAsync(ct); } finally { slots.Release(); } } }";
        var safeCode="public class Fixture { async Task Run(){ await slots.WaitAsync(ct); try { await Save(); } finally { slots.Release(); } } }";
        if(Findings(["public class Fixture { BinaryFormatter formatter; }"]).All(s=>!s.StartsWith("Obsolete serializer:")))throw new IOException("Obsolete serialization check failed.");
        if(Findings([unsafeCode]).Length!=2||Findings([safeCode]).Length!=0)throw new IOException("Async lock/semaphore fixture failed.");
    }
}
