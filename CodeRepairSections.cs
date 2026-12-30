using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class CodeRepairSections
{
    internal const int MaxAttempts=3;
    internal static string Design(string question,bool productionOnly=false){
        var requirements=ChatAnswerChecks.Requested(question).Where(id=>!productionOnly||id!="tests").ToArray();
        var lines=new List<string>{"Design a consistent public API and data model first. Keep implementation and tests in separate complete fenced code blocks; include all necessary imports in each standalone source file. Return exactly one final coherent implementation. Never include alternative, Refined, Final, or discarded versions. Prefer concise explanations after complete code. Never claim unexecuted tests passed."};
        if(productionOnly)lines[0]="Design one consistent public API and data model. Return only complete production C# source in fenced blocks, with necessary imports. Do not generate test code, examples, alternate versions or explanatory prose in this stage.";
        if(requirements.Contains("durability"))lines.Add("Specify a durable data-only record with serializable payload and stable handler identifier, atomic writes, state insertion before saving, and recovery semantics; a delegate or CancellationTokenSource cannot be restored from disk. Use modern System.Text.Json or a supported database, never BinaryFormatter. Explain at-least-once/idempotency limitations.");
        if(requirements.Contains("cancellation"))lines.Add(TaskFocus.Kind(question)=="scheduler"?"Specify per-work cancellation ownership and linked tokens; propagate them to actual handlers, queue waits and retry delays, persist terminal cancellation independently of a cancelled token.":"Propagate cancellation through async calls and waits; define safe commit/cancellation boundaries and leave shared state consistent.");
        if(requirements.Contains("concurrency"))lines.Add("Define slot acquisition/release exactly once and bounded execution including retries; no slot release before acquisition.");
        if(requirements.Contains("backoff"))lines.Add("Use one retry loop around the handler, capped exponential delay with cancellation and valid numeric types; no unreachable retry path.");
        if(requirements.Contains("tests"))lines.Add("Test behavior (including recovery and cancellation if requested), not only recorded flags. Prefer deterministic synchronization and isolated temporary paths.");
        if(TaskFocus.Kind(question) is "lru" or "kv")lines.Add("Never hold ReaderWriterLockSlim or Monitor across an await. Use an asynchronous semaphore gate or acquire/release a synchronous lock within one non-awaiting region. Revalidate state after lock handoff. Do not delete the committed destination before replacing it. Propagate cancellation before commit and preserve old data on failure.");
        if(TaskFocus.Kind(question)=="csv")lines.Add("Distinguish start-of-field, unquoted, quoted, and after-closing-quote states. A single empty quoted field is a record. Verify a,b, emits three fields; a lone comma emits two; quoted EOF emits exactly one record, not two. Reject unterminated quoted input and quotes embedded in unquoted fields. After a closing quote accept only delimiter, record boundary or EOF. Preserve newlines inside quotes.");
        if(TaskFocus.Kind(question)=="kv")lines.Add("Stage a copy of the dictionary; persist the copy before publishing it under the gate. If persistence fails or is cancelled, keep both in-memory and previously committed data unchanged.");
        if(TaskFocus.Kind(question)=="lru")lines.Add("Use the same TKey type in dictionary and linked list, never convert keys to strings, and constrain TKey : notnull. Move existing nodes with the node overload of AddFirst/AddLast; never discard the replacement node while retaining the detached node in the cache. Avoid invented SemaphoreSlim.CurrentWaitCount and never use CurrentCount to determine ownership. Prefer one acquisition followed by one finally release; when awaiting external factories outside the gate, use separate acquisition scopes and revalidate on re-entry.");
        foreach(var id in TaskRequirements.Extra(question))lines.Add(TaskRequirements.Description(id));
        if(TaskFocus.Kind(question)=="kv")lines.Add("Implement a key-value data store, not a task scheduler; do not include task records, retry runners or BinaryFormatter.");
        return string.Join("\n",lines);
    }
    // Compiler references are mapped to the very same filtered production blocks used by Compile.
    // Preserve raw exact snippets for patch anchors; line numbers are outside the snippets.
    internal static string Packet(string draft,ChatCompileResult? compile,string[] missing,int cap=12500,int pass=0){
        if(draft.Length<=cap)return "COMPLETE DRAFT:\n"+draft;
        var source=ChatAnswerChecks.Sources(draft);
        var result=new StringBuilder("SELECTED CODE SECTIONS (not the whole answer). Patches must match exact text in these sections. Do not invent omitted code.\n");
        var spans=new List<(int File,int Start,int End)>();
        foreach(Match m in Regex.Matches(compile?.Detail??"", @"Source(\d+)\.cs\((\d+),\d+\): error CS\d+")){
            if(!int.TryParse(m.Groups[1].Value,out int file)||file>=source.Length||!int.TryParse(m.Groups[2].Value,out int line)||line<1)continue;
            int n=source[file].Split('\n').Length;
            spans.Add((file,Math.Max(0,line-1-8),Math.Min(n,line+8)));
        }
        // Merge overlapping windows, prioritize compiler errors, then nearby missing-feature code.
        if(spans.Count==0){
            string pattern=missing.Contains("cancellation")?@"Cancel|CancellationToken|WaitAsync|Task\.Delay":missing.Contains("durability")?@"Save|Load|Store|Persist":missing.Contains("backoff")?@"Retry|Backoff|Delay":@"public |private ";
            for(int i=0;i<source.Length;i++){
                var lines=source[i].Split('\n');var hits=Enumerable.Range(0,lines.Length).Where(j=>Regex.IsMatch(lines[j],pattern,RegexOptions.IgnoreCase)).ToArray();
                foreach(int j in hits.Skip(Math.Min(pass*3,Math.Max(0,hits.Length-3))).Take(8))
                    spans.Add((i,Math.Max(0,j-8),Math.Min(lines.Length,j+10)));
            }
        }
        var merged=new List<(int File,int Start,int End)>();
        foreach(var s in spans.OrderBy(s=>s.File).ThenBy(s=>s.Start)){
            if(merged.Count>0&&merged[^1].File==s.File&&merged[^1].End>=s.Start){var prev=merged[^1];merged[^1]=(prev.File,prev.Start,Math.Max(prev.End,s.End));}
            else merged.Add(s);
        }
        foreach(var s in merged){
            var lines=source[s.File].Split('\n');
            // bounded sub-windows rather than clipping in the middle of a code line
            for(int start=s.Start;start<s.End;start+=24){
                int end=Math.Min(s.End,start+24);
                string body=string.Join("\n",lines[start..end]);
                string header=$"\n--- Source{s.File}.cs lines {start+1}-{end} ---\n";
                if(result.Length+header.Length+body.Length+2>cap)break;
                result.Append(header).Append(body).Append('\n');
            }
        }
        if(result.Length<200){
            // Large non-C# drafts: expose only a bounded section; never treat it as complete.
            int start=Math.Min(pass*cap/2,Math.Max(0,draft.Length-cap/2));
            result.Append(draft.AsSpan(start,Math.Min(cap-result.Length,draft.Length-start)));
        }
        return result.ToString();
    }
    internal static bool AnchorsInPacket(JsonNode? response,string packet)
        =>response?["patches"] is JsonArray edits&&edits.All(e=>e?["before"] is JsonValue v&&v.TryGetValue<string>(out var before)&&!string.IsNullOrEmpty(before)&&packet.Contains(before,StringComparison.Ordinal));
    internal static bool PreservesCode(string before,string after){
        var old=ChatAnswerChecks.Blocks(before);var next=ChatAnswerChecks.Blocks(after);
        return next.Count(ChatAnswerChecks.IsTest)>=old.Count(ChatAnswerChecks.IsTest)
            &&next.Count(ChatAnswerChecks.IsSource)>=old.Count(ChatAnswerChecks.IsSource)
            &&next.Sum(s=>s.Length)>=old.Sum(s=>s.Length)*0.7;
    }
    internal static void Check(){
        var fence=new string((char)96,3);
        string body="public class Example {\n"+string.Concat(Enumerable.Repeat("    // padding\n",1500))+"    public int Bad()=>missing;\n}\n";
        string draft=fence+"csharp\n"+body+fence+"\n"+new string('z',28000);
        var error=new ChatCompileResult("Compiler errors","Source0.cs(1502,23): error CS0103",1,0,1);
        var packet=Packet(draft,error,[],5000);
        if(packet.Length>5000||!packet.Contains("public int Bad()=>missing;")||packet.Contains(new string('z',100)))throw new IOException("Compiler section mapping failed.");
        if(!ChatAnswerChecks.Improves([],[],new("Compiler errors","before",1,0,5),new("Compiler errors","after",1,0,3))||
            ChatAnswerChecks.Improves(["tests"],[],new("Compiler errors","before",1,0,5),new("Compiler errors","after",1,0,5)))throw new IOException("Monotonic repair checks failed.");
        if(AnchorsInPacket(new JsonObject{["patches"]=new JsonArray(new JsonObject{["before"]="not supplied"})},packet)||!AnchorsInPacket(new JsonObject{["patches"]=new JsonArray(new JsonObject{["before"]="public int Bad()=>missing;"})},packet)||PreservesCode(draft,"Removed implementation"))throw new IOException("Repair scope guard failed.");
        if(!Design("Write a C# scheduler with persistent task state, cancellation and unit tests.").Contains("stable handler identifier"))throw new IOException("Implementation planning regression.");
    }
}
