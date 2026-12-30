using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
namespace LocalDesk;
public sealed record AnswerRequirement(string Id,string Description,string Status,string Detail);
public sealed record ChatCompileResult(string Status,string Detail,int Files,int TestBlocks,int? ErrorCount=null);
internal static class ChatAnswerChecks
{
    static bool Has(string s,string pattern)=>Regex.IsMatch(s,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex Fence=new(@"(?ms)^[ \t]*\x60{3,}(?:csharp|cs|c#|CSharp)[ \t]*\r?\n(.*?)^[ \t]*\x60{3,}[ \t]*(?:\r?\n|$)",RegexOptions.Compiled);
    internal static string[] Blocks(string answer)=>Fence.Matches(answer).Select(m=>m.Groups[1].Value).ToArray();
    internal static bool IsTest(string x)=>CSharpSourceRoles.IsTest(x);
    internal static bool IsSource(string x)=>CSharpSourceRoles.IsSource(x);
    internal static (int Start,int Length,string Text)[] SourceLocations(string answer)=>Fence.Matches(answer)
        .Select(m=>m.Groups[1]).Where(g=>IsSource(g.Value)).Select(g=>(g.Index,g.Length,g.Value)).ToArray();
    internal static string[] Sources(string answer)=>SourceLocations(answer).Select(s=>s.Text).ToArray();
    internal static string[] Requested(string q){
        var ids=new List<string>();
        if(Has(q,@"\b(unit tests?|test suite|xunit|nunit)\b"))ids.Add("tests");
        if(TaskFocus.Kind(q)!="kv"&&Has(q,@"persistent task state|durable (?:storage|queue|state)|persistent storage|persist(?:ed|ent) (?:tasks|state)|(?:restart|crash) recovery"))ids.Add("durability");
        if(Has(q,@"\bcancellation\b|cancel(?:l?ing|l?able)"))ids.Add("cancellation");
        if(Has(q,@"\bexponential backoff\b"))ids.Add("backoff");
        if(Has(q,@"\bconcurrency limit\b|configurable concurrency|bounded concurrency"))ids.Add("concurrency");
        if(Has(q,@"\berror handling\b"))ids.Add("errors");
        return ids.Concat(TaskRequirements.Extra(q)).Distinct().ToArray();
    }
    static string Description(string id)=>id switch{
        "tests"=>"Actual executable unit-test bodies covering requested behavior (not placeholders).",
        "durability"=>"Concrete storage that survives process restart, and recovery of pending state. An interface or in-memory store is insufficient.",
        "cancellation"=>"Cancellation of queued, running and retrying work; persist cancellation safely even when the request token is cancelled.",
        "backoff"=>"Exponential retry delay with sensible bounds and cancellation.",
        "concurrency"=>"Configurable, enforced concurrency limit and correct slot release.",
        "errors"=>"Real error handling and accurate terminal state.",_=>TaskRequirements.Description(id)};
    static string Description(string q,string id)=>id=="cancellation"&&TaskFocus.Kind(q)!="scheduler"?"Propagate cancellation to asynchronous operations and preserve consistent state.":Description(id);
    internal static string Plan(string q)=>string.Join("\n",Requested(q).Select(id=>"- "+Description(q,id)));
    internal static List<AnswerRequirement> Coverage(string q,string answer){
        string testsCode=string.Join("\n",Blocks(answer).Where(IsTest));
        var productionSources=Sources(answer);
        string code=string.Join("\n",productionSources);
        // Ignore comments and prose: mentioning SQLite as a future improvement is not persistence.
        // Preserve inner spacing for legacy regex signals; remove only comment trivia.
        code=string.Join("\n",productionSources.Select(s=>{var tree=CSharpSourceRoles.Parse(s);return tree.ReplaceTrivia(tree.DescendantTrivia().Where(t=>t.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SingleLineCommentTrivia)||t.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.MultiLineCommentTrivia)),(t,_)=>Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space).ToFullString();}));
        bool csharp=code.Length>0||Has(q,@"\bC#\b|C#|csharp|\.NET");
        var rows=new List<AnswerRequirement>();
        foreach(var id in Requested(q)){
            bool observed=id switch{
                "tests"=>Has(testsCode,@"\[(?:Fact|Theory|Test|TestMethod)\]")&&Has(testsCode,@"\b(?:Assert\.(?:Equal|True|False|Throws\w*|That|NotNull|Contains)|AssertEqual|AssertTrue)\s*\(")&&!Has(testsCode,@"throw\s+new\s+NotImplementedException"),
                 "durability"=>Has(code,@"\b(?:File\.WriteAll(?:Text|Bytes)(?:Async)?|JsonSerializer\.SerializeAsync|ExecuteNonQuery(?:Async)?|SaveChanges(?:Async)?|WriteAsync)\s*\(")&&Has(code,@"\b(?:File\.ReadAll(?:Text|Bytes)(?:Async)?|JsonSerializer\.Deserialize(?:Async)?|ExecuteReader(?:Async)?|ReadAsync|ToListAsync)\s*\("),
                "cancellation" when TaskFocus.Kind(q)!="scheduler"=>BehaviorEvidence.Cancellation(productionSources),
                "cancellation"=>Has(code,@"\bCancellationToken\b")&&Has(code,@"\bCreateLinkedTokenSource\b")&&(!Has(code,@"\bCancel(?:Task)?(?:Async)?\s*\(")||Has(code,@"(?:ConcurrentDictionary|Dictionary)\s*<[^>]*CancellationTokenSource")&&Has(code,@"\.\s*Cancel(?:Async)?\s*\(")),
                "backoff"=>Has(code,@"(?:Math\.Pow\s*\(\s*2|1\s*<<|\*\s*2\b)")&&Has(code,@"(?:Math\.Min|MaxDelay|MaxBackoff)")&&Has(code,@"Task\.Delay\s*\([^;\n]*,\s*[\w.]+\s*\)")&&Has(code,@"\b(?:while|for)\s*\(")&&Has(code,@"\bcatch\b"),
                "concurrency"=>Has(code,@"(?:SemaphoreSlim|MaxDegreeOfParallelism|Channel\.CreateBounded)")&&Has(code,@"(?:\.Release\s*\(|ParallelOptions|MaxConcurrency|concurrencyLimit)"),
                "errors" when TaskFocus.Kind(q)!="scheduler"=>BehaviorEvidence.ErrorHandling(productionSources),
                "errors"=>Has(code,@"\bcatch\s*(?:\(|\{)")&&Has(code,@"(?:Failed|Error|Exception)"),
                "kv-json"=>BehaviorEvidence.Json(productionSources),
                "lru-factory"=>BehaviorEvidence.Factory(productionSources),_=>TaskRequirements.Observed(id,code)};
            string status=!csharp?"Needs semantic review":observed?"Implementation signals present":"Missing or incomplete";
            rows.Add(new(id,Description(q,id),status,!csharp?"Language-independent semantic review required.":observed?"Static signals only; behavior unverified.":"Required implementation signals not detected in C# blocks."));
        }
        rows=BehaviorEvidence.Refine(ArchitectureSignals.Refine(rows,productionSources),productionSources);
        var testFindings=TestIntentEvidence.Findings(q,answer);
        if(testFindings.Length>0)rows.Add(new("test-intent","Tests should assert requested behavior, not known bugs or constant outcomes.","Missing or incomplete",string.Join(" ",testFindings)+" Static test review only."));
        if(Has(answer,@"(?m)^\s*(?:I (?:can.t|cannot) reproduce the earlier|I can help with a safe version)")&&!Has(q,@"\b(verbatim|reproduce)\b"))rows.Add(new("refusal","Avoid irrelevant reproduction caveats.","Missing or incomplete","Unnecessary refusal or reproduction caveat detected."));
        return rows;
    }
    internal static string[] Missing(IEnumerable<AnswerRequirement> rows)=>rows.Where(r=>r.Status=="Missing or incomplete").Select(r=>r.Id).Distinct().ToArray();
    internal static JsonObject PatchSchema()=>JsonNode.Parse("""{"type":"object","properties":{"findings":{"type":"array","items":{"type":"string"},"maxItems":6},"patches":{"type":"array","maxItems":6,"items":{"type":"object","properties":{"before":{"type":"string"},"after":{"type":"string"}},"required":["before","after"],"additionalProperties":false}}},"required":["findings","patches"],"additionalProperties":false}""")!.AsObject();
    internal static bool Apply(string draft,JsonNode? parsed,out string candidate,out string reason){
        candidate=draft;reason="";
        if(parsed?["patches"] is not JsonArray edits||edits.Count is <1 or >6){reason="No bounded repair patches returned.";return false;}
        var ranges=new List<(int Start,int Length,string Replacement)>();
        foreach(var edit in edits){
            string before=edit?["before"]?.GetValue<string>()??"",after=edit?["after"]?.GetValue<string>()??"";
            if(before.Length is <12 or >6500||after.Length>12000||after==before){reason="Patch exceeds bounds or makes no change.";return false;}
            int start=draft.IndexOf(before,StringComparison.Ordinal);
            if(start<0||draft.IndexOf(before,start+before.Length,StringComparison.Ordinal)>=0){reason="Patch anchor missing or ambiguous.";return false;}
            if(ranges.Any(r=>start<r.Start+r.Length&&r.Start<start+before.Length)){reason="Patch spans overlap.";return false;}
            ranges.Add((start,before.Length,after));
        }
        if(ranges.Sum(x=>x.Length)>Math.Max(160,draft.Length*3/4)||ranges.Sum(x=>x.Replacement.Length)>20000){reason="Proposed repair rewrites too much of the draft.";return false;}
        foreach(var r in ranges.OrderByDescending(r=>r.Start))candidate=candidate.Remove(r.Start,r.Length).Insert(r.Start,r.Replacement);
        if(candidate.Length<Math.Min(120,draft.Length)||candidate.Length>120000){candidate=draft;reason="Candidate outside size bounds.";return false;}
        return true;
    }
    internal static bool Improves(string[] before,string[] after,ChatCompileResult? oldCheck,ChatCompileResult? newCheck){
        if(after.Except(before).Any())return false;
        if(oldCheck?.Status=="Compiled"&&newCheck?.Status!="Compiled")return false;
        if(newCheck?.Status=="Compiler errors"&&oldCheck?.Status!="Compiler errors")return false;
        if(oldCheck?.Status=="Compiler errors"){
            if(newCheck?.Status=="Compiled")return true;
            if(newCheck?.Status!="Compiler errors")return false;
            int Count(ChatCompileResult c)=>c.ErrorCount??Regex.Matches(c.Detail,@"\berror CS\d+\b").Count;
            return Count(newCheck)<Count(oldCheck);
        }
        return after.Length<before.Length;
    }
    internal static async Task<ChatCompileResult?> Compile(string question,string answer,CancellationToken ct,bool includeTests=false){
        var blocks=Blocks(answer);
        if(blocks.Length==0)return null;
        var tests=blocks.Count(IsTest);
        var source=Sources(answer);
        if(source.Length==0)return new("Not compiled","No standalone C# implementation block detected. Test code not executed.",0,tests);
        if(source.Length>12||source.Sum(b=>b.Length)>100000)return new("Not compiled","Source exceeds bounded compile size.",source.Length,tests);
        // Only trusted installed SDK and reference assemblies; no project file, package restore,
        // analyzers, source generators, custom build steps or execution of the generated assembly.
        string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet");
        string sdk=Path.Combine(home,"sdk"),packs=Path.Combine(home,"packs","Microsoft.NETCore.App.Ref");
        string? Latest(string p)=>Directory.Exists(p)?Directory.GetDirectories(p).Where(x=>Version.TryParse(Path.GetFileName(x),out var v)&&v.Major==9).OrderByDescending(x=>Version.Parse(Path.GetFileName(x))).FirstOrDefault():null;
        var sdkDir=Latest(sdk);var refDir=Latest(packs);
        if(sdkDir==null||refDir==null)return new("Not compiled",".NET 9 SDK or reference assemblies unavailable.",source.Length,tests);
        string dotnet=Path.Combine(home,"dotnet.exe"),compiler=Path.Combine(sdkDir,"Roslyn","bincore","csc.dll"),refs=Path.Combine(refDir,"ref","net9.0");
        if(!File.Exists(dotnet)||!File.Exists(compiler)||!Directory.Exists(refs))return new("Not compiled","Trusted compiler unavailable.",source.Length,tests);
        string dir=Path.Combine(Path.GetTempPath(),"LocalDesk-Compile-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try{
            var psi=new ProcessStartInfo(dotnet){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var a in new[]{"exec",compiler,"/noconfig","/nostdlib+","/target:library","/langversion:latest","/nullable:enable","/nologo","/deterministic+","/out:"+Path.Combine(dir,"candidate.dll")})psi.ArgumentList.Add(a);
            foreach(var file in Directory.EnumerateFiles(refs,"*.dll").OrderBy(x=>x))psi.ArgumentList.Add("/reference:"+file);
            // Model text is only source bytes, never command-line options or filenames.
            for(int i=0;i<source.Length;i++){string name=Path.Combine(dir,$"Source{i}.cs");await File.WriteAllTextAsync(name,source[i],ct);psi.ArgumentList.Add(name);}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var proc=Process.Start(psi)??throw new IOException("Unable to start trusted compiler.");
            var stdout=proc.StandardOutput.ReadToEndAsync(timeout.Token);var stderr=proc.StandardError.ReadToEndAsync(timeout.Token);
            try{await proc.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){try{proc.Kill(true);await proc.WaitForExitAsync();}catch{}if(ct.IsCancellationRequested)throw;return new("Not compiled","Compiler timed out.",source.Length,tests);}
            string output=((await stdout)+"\n"+(await stderr)).Replace(dir+Path.DirectorySeparatorChar,"",StringComparison.OrdinalIgnoreCase).Trim();
            string detail=proc.ExitCode==0?"Production blocks compiled against .NET 9 references.":"Compiler exit "+proc.ExitCode+": "+AgentDiscussion.Clip(output,2600);
            if(blocks.Length!=source.Length+tests)detail+=" Usage/snippet blocks excluded.";
            if(tests>0)detail+=" Test blocks excluded from production compile; tests not executed.";
            if(includeTests&&proc.ExitCode==0&&tests>0)
                return await TestApiCompilation.Compile(dotnet,compiler,refs,dir,blocks.Where(IsTest).ToArray(),source.Length,ct);
            return new(proc.ExitCode==0?"Compiled":"Compiler errors",detail,source.Length,tests,Regex.Matches(output,@"\berror CS\d+\b").Count);
        }catch(Exception e) when(!ct.IsCancellationRequested){return new("Not compiled",AdaptiveIntelligence.ClipReason(e.Message),source.Length,tests);}
        finally{try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static void Check(){
        CSharpSourceRoles.Check();ArchitectureSignals.Check();TaskRequirements.Check();BehaviorEvidence.Check();TestIntentEvidence.Check();
        const string q="Write a C# scheduler with persistent task state, cancellation and unit tests.";
        string draft="\u0060\u0060\u0060csharp\npublic class Store { public void Save() {} }\n\x60\x60\x60\nUse SQLite in production.";
        var rows=Coverage(q,draft);
        if(Missing(rows).Length!=3||!Missing(rows).Contains("durability"))throw new Exception("Prose mention falsely satisfies persistence.");
        var edited="\u0060\u0060\u0060csharp\npublic class Store { public void Save() { File.WriteAllText(path, data); } public void Load() { File.ReadAllText(path); } }\n\x60\x60\x60";
        if(!Missing(Coverage(q,edited)).Contains("durability"))throw new Exception("Non-atomic persistence incorrectly accepted.");
        var payload=new JsonObject{["patches"]=new JsonArray(new JsonObject{["before"]="public void Save() {}",["after"]="public void Save() { File.WriteAllText(path, data); }"})};
        if(!Apply(draft,payload,out var result,out _)||!result.Contains("WriteAllText")||!result.EndsWith("Use SQLite in production."))throw new Exception("Targeted patch failed.");
        if(Apply(draft+draft,payload,out _,out _))throw new Exception("Ambiguous patch accepted.");
        string f=new((char)96,3);
        string fake=f+"csharp\npublic class Scheduler { }\n"+f+"\n"+f+"csharp\nusing Xunit; public class Tests { [Fact] public void Test() { File.WriteAllText(path,data); File.ReadAllText(path); Assert.True(true); } }\n"+f;
        if(!Missing(Coverage(q,fake)).Contains("durability"))throw new IOException("Test code incorrectly satisfies production storage.");
        if(Improves(["tests"],["durability"],null,null)||!Improves(["tests","durability"],["tests"],null,null)||Improves(["tests"],[],new("Compiled","",1,0),new("Compiler errors","",1,0)))throw new Exception("Coverage acceptance failed.");
    }
}
