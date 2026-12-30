using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class TestIntentEvidence
{
    // Tests must express desired behavior, not document a known implementation bug.
    // These are narrow, reviewable checks; neither coverage nor pass/fail is proven.
    internal static string Cases(string q)=>TaskFocus.Kind(q) switch{
        "csv"=>"Independent fixed examples: input a,b => one record [a,b]; input \"a,b\",c => [a,b as a single field,c]; input \"\" alone => exactly one record with exactly one empty string; input a,b, => [a,b,empty]; input \"a\\nb\",c => one record [a newline b,c]; input \"a\"\"b\" => one field a\"b. Reject a\"b, \"a\"b and unterminated quoted input. Assert explicit outcomes even if the implementation fails.",
        "lru"=>"Check true eviction after a hit by fetching the expected evicted key with a distinguishable new value or asserting its factory invocation, not merely Count. Hit the same cached key at least twice, then remove/evict it to expose detached node references. Check expiration and recreation, async factory success/failure, concurrent same-key requests with a bounded timeout. Use explicit expected values, not the current implementation's observed behavior.",
        "kv"=>"Independent cases: set k=old, reopen and read old; cancel a write of k=new before commit and assert both same instance and reopened instance still read old; make persistence fail using a real collision/directory or injected I/O failure (a writable existing temp file is not a failure), assert old memory/disk state preserved; corrupt committed JSON and assert explicit error or recovery from a validated backup, never assert missing data as success. Concurrent readers/writers must complete within a bounded wait.",
        "scheduler"=>"Check actual overlap within configured limit, cancellation of queued/running work and retry delay, bounded retry attempt count, restored persisted work, terminal state. Use bounded waits.",
        _ when q.Contains("interval merging",StringComparison.OrdinalIgnoreCase)=>"Use independent fixed intervals: [(5,7),(1,3),(3,5),(10,12)] => [(1,7),(10,12)]; empty input => empty; singleton unchanged; reversed endpoints rejected; test int.MinValue/int.MaxValue without overflow, and assert original input order/content unchanged.",
        _ when q.Contains("streaming SHA-256",StringComparison.OrdinalIgnoreCase)=>"Independent SHA-256 vectors: empty input e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855; ASCII abc ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad. A custom stream returning short reads must hash all data; pre-cancelled token throws, nonpositive buffer rejected, caller stream remains open.",
        _=>"Derive expected outcomes from the request first. Include success, failure and boundary cases; never assert known incorrect behavior as success."};
    internal static string[] Findings(string question,string answer){
        var findings=new List<string>();
        var kind=TaskFocus.Kind(question);
        var sources=ChatAnswerChecks.Blocks(answer).Where(ChatAnswerChecks.IsTest).ToArray();
        bool csvEmptyOnly=false;
        foreach(var source in sources){
            foreach(var m in CSharpSourceRoles.Parse(source).DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m=>m.AttributeLists.SelectMany(a=>a.Attributes).Any(a=>a.Name.ToString().Split('.').Last() is "Fact" or "FactAttribute" or "Theory" or "TheoryAttribute"))){
                var calls=BehaviorEvidence.Direct(m).OfType<InvocationExpressionSyntax>().Where(i=>BehaviorEvidence.Receiver(i)=="Assert").ToArray();
                var name=m.Identifier.ValueText;
                if(kind=="csv"&&Regex.IsMatch(name,"empty|quoted",RegexOptions.IgnoreCase)&&
                   m.DescendantNodes().OfType<LiteralExpressionSyntax>().Any(l=>l.IsKind(SyntaxKind.StringLiteralExpression)&&l.Token.ValueText=="\"\"")&&calls.Length>0)csvEmptyOnly=true;
                if(calls.Length==0){findings.Add(name+": no recognizable xUnit assertion.");continue;}
                if(calls.All(i=>BehaviorEvidence.Name(i) is "True" or "False"&&i.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax lit&&(BehaviorEvidence.Name(i)=="True"?lit.IsKind(SyntaxKind.TrueLiteralExpression):lit.IsKind(SyntaxKind.FalseLiteralExpression))))
                    findings.Add(name+": assertions appear constant rather than checking results.");
                bool multiline=kind=="csv"&&Regex.IsMatch(name,"multiline|embeddednewline|newline.*quote",RegexOptions.IgnoreCase);
                if(multiline&&calls.Any(i=>BehaviorEvidence.Name(i)=="True"&&i.ArgumentList.Arguments.FirstOrDefault()?.Expression is BinaryExpressionSyntax b&&b.IsKind(SyntaxKind.GreaterThanExpression)&&b.Left is MemberAccessExpressionSyntax a&&a.Name.Identifier.ValueText=="Count"&&Regex.IsMatch(a.Expression.ToString(),"row|record",RegexOptions.IgnoreCase)&&b.Right.ToString()=="1"))
                    findings.Add(name+": asserts multiple rows for a quoted multiline case; expected embedded newline within one record (review fixture input).");
                if(kind=="lru"&&Regex.IsMatch(name,"evict|leastrecent",RegexOptions.IgnoreCase)&&calls.Length>0&&calls.All(a=>a.ArgumentList.Arguments.Any(arg=>arg.Expression.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(ma=>ma.Name.Identifier.ValueText=="Count"))))
                    findings.Add(name+": eviction test only asserts collection count; assert which key was evicted and that the recently accessed key retains its cached value.");
                if(kind=="kv"&&Regex.IsMatch(name,"corrupt|invalidjson",RegexOptions.IgnoreCase)&&calls.All(i=>BehaviorEvidence.Name(i) is "Null" or "Empty"))
                    findings.Add(name+": only checks empty/null data after corruption; does not establish preservation or recovery of previously committed values.");
                if(kind=="kv"&&Regex.IsMatch(name,"fail|collision",RegexOptions.IgnoreCase)){
                    var fileDeletes=BehaviorEvidence.Direct(m).OfType<InvocationExpressionSyntax>().Where(i=>BehaviorEvidence.Receiver(i)=="File"&&BehaviorEvidence.Name(i)=="Delete"&&i.ArgumentList.Arguments.Count==1).ToArray();
                    var dirs=BehaviorEvidence.Direct(m).OfType<InvocationExpressionSyntax>().Where(i=>BehaviorEvidence.Receiver(i)=="Directory"&&BehaviorEvidence.Name(i)=="CreateDirectory"&&i.ArgumentList.Arguments.Count==1).ToArray();
                    string Resolve(ExpressionSyntax e){
                        string value=e.ToString();
                        if(e is IdentifierNameSyntax id){
                            var decl=BehaviorEvidence.Direct(m).OfType<VariableDeclaratorSyntax>().FirstOrDefault(v=>v.Identifier.ValueText==id.Identifier.ValueText&&v.SpanStart<e.SpanStart);
                            if(decl?.Initializer?.Value is {} init)value=init.ToString();
                        }
                        return value;
                    }
                    if(fileDeletes.Any(d=>!Regex.IsMatch(Resolve(d.ArgumentList.Arguments[0].Expression),"tmp|temp|backup|bak",RegexOptions.IgnoreCase)&&dirs.Any(dir=>dir.SpanStart>d.SpanStart&&dir.ArgumentList.Arguments[0].Expression.ToString()==d.ArgumentList.Arguments[0].Expression.ToString())))
                        findings.Add(name+": failure setup deletes a file before replacing its path with a directory; if this is the committed destination, the test itself destroys the state it must preserve. Block the temporary write instead, then verify both reopened and in-memory old values.");
                }
            }
        }
        if(kind=="csv"&&sources.Length>0&&!csvEmptyOnly)findings.Add("CSV edge coverage: no recognizable test of a single empty quoted field as the entire input (not merely a trailing field).");
        return findings.Distinct().Take(8).ToArray();
    }
    internal static void Check(){
        var f=new string((char)96,3);string Code(string method)=>f+"csharp\nusing Xunit; public class Tests { "+method+" }\n"+f;
        const string lru="Implement a C# LRU cache with xUnit tests.";
        if(!Findings(lru,Code("[Fact] public void EvictsLeastRecentlyUsed(){Assert.Equal(2,cache.Count);}")).Any(s=>s.Contains("only asserts collection count"))||Findings(lru,Code("[Fact] public void EvictsLeastRecentlyUsed(){Assert.Equal(2,cache.Count);Assert.Equal(\"new\",value);}")).Any(s=>s.Contains("only asserts collection count")))throw new IOException("Eviction assertion fixture failed.");
        const string q="Write a C# CSV parser with multiline values and xUnit tests.";
        if(!Findings(q,Code("[Fact] public void Parse_Multiline(){Assert.True(rows.Count > 1);}")).Any(s=>s.Contains("multiple rows"))||
           Findings(q,Code("[Fact] public void Parse_Multiline(){Assert.Single(rows);Assert.Equal(\"a\\nb\", rows[0]);}")).Any(s=>s.Contains("multiple rows"))||
           !Findings(q,Code("[Fact] public void Placeholder(){Assert.True(true);}")).Any(s=>s.Contains("constant")))
            throw new IOException("Test intent fixtures failed.");
    }
}
