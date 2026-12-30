using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class TaskRequirements
{
    static bool H(string s,string p)=>Regex.IsMatch(s,p,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string[] Extra(string q){
        var r=new List<string>();
        switch(TaskFocus.Kind(q)){
            case "csv":
                r.Add("csv-parser");
                if(H(q,@"quoted fields"))r.Add("csv-quoted");
                if(H(q,@"escaped quotes"))r.Add("csv-escaped");
                if(H(q,@"multiline"))r.Add("csv-multiline");
                if(H(q,@"malformed"))r.Add("csv-malformed");
                break;
            case "lru":
                r.Add("lru-order");
                if(H(q,@"capacity"))r.Add("lru-capacity");
                if(H(q,@"expir"))r.Add("lru-expiration");
                if(H(q,@"thread.safe|concurren"))r.Add("shared-state");
                if(H(q,@"async\w*\s+value factor"))r.Add("lru-factory");
                break;
            case "kv":
                r.Add("kv-api");
                if(H(q,@"JSON"))r.Add("kv-json");
                if(H(q,@"atomic"))r.Add("kv-atomic");
                if(H(q,@"recovery"))r.Add("kv-recovery");
                if(H(q,@"concurren"))r.Add("shared-state");
                break;
        }
        return r.ToArray();
    }
    internal static string Description(string id)=>id switch{
        "csv-parser"=>"Parse delimited records and fields, including empty fields.",
        "csv-quoted"=>"Track quoted field state and distinguish delimiters inside quotes.",
        "csv-escaped"=>"Handle doubled quotes within quoted fields.",
        "csv-multiline"=>"Preserve embedded newlines inside quotes; distinguish record boundaries.",
        "csv-malformed"=>"Detect malformed quoting and incomplete quoted records.",
        "lru-order"=>"Maintain genuine least-recently-used ordering and evict the oldest access, not an arbitrary dictionary key.",
        "lru-capacity"=>"Enforce configurable cache capacity, including concurrent additions.",
        "lru-expiration"=>"Track and check expiration, including default expiry.",
        "lru-factory"=>"Await asynchronous value factories and cache their results.",
        "shared-state"=>"Synchronize compound shared-state operations, not just individual dictionary operations.",
        "kv-api"=>"Provide key/value get and set operations on actual persisted values, not task scheduling.",
        "kv-json"=>"Serialize and deserialize stored key/value data as JSON.",
        "kv-atomic"=>"Write temporary data and atomically replace the destination.",
        "kv-recovery"=>"Load committed state on startup and handle incomplete temporary/backup data.",
        _=>id};
    internal static bool Observed(string id,string code)=>id switch{
        "csv-parser"=>H(code,@"\b(?:Parse|Read)\w*\s*\(")&&H(code,@"','|delimiter")&&H(code,@"(?:List|IEnumerable|yield return|\.Add\s*\()"),
        "csv-quoted"=>H(code,@"['""](?:inQuotes|quoted)|(?:inQuotes|quoted|QuoteState|ParseQuoted)")&&H(code,@"'""'|quote"),
        "csv-escaped"=>H(code,@"(?:\+\s*1|Peek\s*\(|doubleQuote|escaped)")&&H(code,@"'""'|quote")&&H(code,@"Append|Value\s*\+="),
        "csv-multiline"=>H(code,@"\\n|\\r|ReadLine")&&H(code,@"(?:inQuotes|quoted|QuoteState|ParseQuoted)")&&!H(code,@"\.Split\s*\(\s*['""]\\n"),
        "csv-malformed"=>H(code,@"throw\s+new\s+\w*(?:Exception|Error)|(?:Malformed|Unterminated|UnexpectedEnd|InvalidQuote)"),
        "lru-order"=>H(code,@"(?:LinkedList\s*<|LastAccess|LastUsed|AccessSequence|SortedDictionary|PriorityQueue)")&&H(code,@"(?:RemoveLast|RemoveFirst|AddFirst|AddLast|OrderBy|MinBy|Dequeue)"),
        "lru-capacity"=>H(code,@"capacity")&&H(code,@"(?:Count|Size)\s*[>=]")&&H(code,@"(?:Evict|Trim|Remove)"),
        "lru-expiration"=>H(code,@"(?:Expiration|Expiry|Expires|ExpireAt)")&&H(code,@"(?:UtcNow|GetUtcNow|TimeProvider|GetTimestamp)")&&H(code,@"(?:Expiration|Expiry|Expires|ExpireAt)[^;\n]*(?:<=|>=|<|>)|(?:UtcNow|GetUtcNow)[^;\n]*(?:<=|>=|<|>)"),
        "lru-factory"=>H(code,@"(?:Func\s*<[^;\n]*Task|ValueTask)")&&H(code,@"await\s+[^;\n]*factory\s*\("),
        "shared-state"=>(H(code,@"\block\s*\(")||H(code,@"\bSemaphoreSlim\b")&&H(code,@"\.Wait(?:Async)?\s*\(")&&H(code,@"\.Release\s*\(")||H(code,@"\bReaderWriterLockSlim\b")&&H(code,@"\.Enter(?:Read|Write)Lock\s*\(")&&H(code,@"\.Exit(?:Read|Write)Lock\s*\("))&&H(code,@"(?:Dictionary|LinkedList|File\.|JsonSerializer)"),
        "kv-api"=>H(code,@"(?:Dictionary\s*<|IDictionary\s*<)")&&H(code,@"\b(?:Get|TryGet|GetValue|Read)(?:Async)?\s*\(")&&H(code,@"\b(?:Set|Put|SetValue|Write)(?:Async)?\s*\("),
        "kv-json"=>H(code,@"JsonSerializer\.(?:Serialize|SerializeAsync)\s*(?:<[^>]+>)?\s*\(")&&H(code,@"JsonSerializer\.(?:Deserialize|DeserializeAsync)\s*(?:<[^>]+>)?\s*\("),
        "kv-atomic"=>H(code,@"(?:temp|temporary|\.tmp)")&&H(code,@"File\.(?:Replace|Move)\s*\(")&&H(code,@"(?:WriteAll|SerializeAsync|WriteAsync|FileStream)"),
        "kv-recovery"=>H(code,@"(?:Load|Recover|Restore|Initialize|Open)\w*\s*\(")&&H(code,@"(?:File\.Exists|ReadAll|Deserialize)")&&H(code,@"(?:temp|backup|\.tmp|\.bak)")&&H(code,@"(?:File\.Delete|File\.Replace|File\.Move|backup)"),
        _=>false};
    internal static bool Cancellation(string code)=>H(code,@"\bCancellationToken\b")&&H(code,@"ThrowIfCancellationRequested\s*\(|WaitAsync\s*\([^;\n]*token|(?:Read|Write|Serialize|Deserialize)\w*Async\s*\([^;\n]*(?:token|cancellation)");
    internal static void Check(){
        var q="Implement a C# JSON-backed key-value store with atomic writes, cancellation, crash recovery and concurrent access protection. Include xUnit tests.";
        var f=new string((char)96,3);var draft=f+"csharp\npublic class Scheduler { public void SubmitAsync(){} } \n"+f;
        var missing=ChatAnswerChecks.Missing(ChatAnswerChecks.Coverage(q,draft));
        if(!missing.Contains("kv-api")||!missing.Contains("kv-json")||!missing.Contains("kv-atomic")||!missing.Contains("kv-recovery"))throw new IOException("Task relevance check regression.");
        if(ChatAnswerChecks.Requested(q).Contains("durability")||ChatAnswerChecks.Plan(q).Contains("queued, running"))throw new IOException("Scheduler requirements leaked into key/value request.");
        if(Observed("lru-order","var first = dictionary.Keys.First(); dictionary.Remove(first);"))throw new IOException("Arbitrary eviction accepted as LRU.");
    }
}
