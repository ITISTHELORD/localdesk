using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class RepairSimplification
{
    static string Canonical(string name)=>Regex.Replace(name,@"_?(?:Refined|Final|Improved|Corrected|Revised|V[2-9])$","");
    internal static bool Conflicting(string draft){
        var types=ChatAnswerChecks.Sources(draft).SelectMany(s=>CSharpSourceRoles.Parse(s).DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(t=>!t.Ancestors().OfType<TypeDeclarationSyntax>().Any()).ToArray();
        return types.GroupBy(t=>(Scope:string.Join(".",t.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n=>n.Name.ToString())),Name:Canonical(t.Identifier.ValueText),Arity:t.TypeParameterList?.Parameters.Count??0))
            .Any(g=>g.Select(t=>t.Identifier.ValueText).Distinct().Count()>1);
    }
    internal static string Production(string raw){
        var fence=new string((char)96,3);
        return string.Join("\n\n",ChatAnswerChecks.Sources(raw).Select(s=>fence+"csharp\n"+s.TrimEnd()+"\n"+fence));
    }
    internal static string Prompt(string question,bool legacy=false)=>"Implement exactly ONE final coherent C# library. No alternative/refined/final duplicate versions, no examples, no tests, no commentary. Keep API and data model small. Return complete fenced C# source only. Tests are generated separately.\n"+(TaskFocus.Kind(question) switch{
        "lru"=>"Use the same TKey type in dictionary and linked list; no string conversions of keys; constrain TKey : notnull. When moving a stored LinkedListNode, remove and reinsert that exact node, never AddFirst(node.Value) without updating the cached node. Repeated cache hits must keep the node attached. Prefer a single generic cache class with a private entry record. Use a single shared gate, not a new gate for each operation. Recheck state after external factory; never infer lock ownership from counts.",
        "csv"=>"Prefer a small synchronous state machine over speculative asynchronous APIs. TextReader has no zero-argument ReadAsync or PeekAsync. Track record and field presence independently of text length; accept EOF after valid unquoted/closed quoted field.",
        "kv"=>"Use string keys and simple serializable values. Stage a copy, persist to same-directory temp, atomically overwrite without deleting first, then publish. Explicitly report corrupt committed JSON or recover from a validated backup; never silently clear data.",
        _=>"Use documented framework APIs and do not invent extra types."
    })+(legacy?"":Specialized(question))+"\nREQUEST:\n"+(legacy?question:ProductionRequest(question))+"\n"+CodeRepairSections.Design(question,!legacy)+(legacy?"":"\nFINAL OUTPUT CONTRACT: production C# only, no tests or prose. Stop after the last complete source fence.");
    internal static string BenchmarkGuidance(string question)=>TaskFocus.Kind(question) switch{
        "csv"=>"\nDistinguish start-of-field, unquoted, quoted and after-closing-quote states; preserve empty quoted records and trailing empty fields; reject illegal text after a closing quote. Handle CRLF without duplicating records.",
        "lru"=>"\nOn each hit maintain dictionary/list node identity; enforce eviction under the same gate. Never hold a synchronous lock across await; document factory concurrency behavior.",
        "kv"=>"\nPreserve last committed data if a write fails or cancellation precedes commit; do not throw cancellation after an irreversible successful commit as though no write occurred. Validate any backup before recovery.",
        _=>""
    };
    internal static string ProductionRequest(string question)=>question.Replace("Include xUnit tests.","",StringComparison.OrdinalIgnoreCase).Replace("Include error handling and xUnit tests.","Include error handling.",StringComparison.OrdinalIgnoreCase).Trim();
    static string Specialized(string question){
        if(TaskFocus.Kind(question)=="scheduler")return "\nAwait an async collection result before applying LINQ: (await LoadAsync()).FirstOrDefault(...). Keep persistence records separate from runtime tasks and keep status/retry updates coherent.";
        if(TaskFocus.Kind(question)=="lru")return "\nA TryGetValue result is a bool; return the out value, not the success flag. Use distinct names for the flag and value.";
        if(question.Contains("interval merging",StringComparison.OrdinalIgnoreCase))return "\nUse a non-positional readonly record struct with explicit properties and one validated constructor, or a positional record with validation at the API boundary. Do not declare the generated positional constructor again. Compare touching endpoints using long arithmetic to avoid int overflow.";
        if(question.Contains("streaming SHA-256",StringComparison.OrdinalIgnoreCase))return "\nUse IncrementalHash.CreateHash(HashAlgorithmName.SHA256), AppendData(buffer,0,bytesRead), and GetHashAndReset. Read until zero, pass cancellation to ReadAsync, reject nonpositive buffer size and leave the caller stream open.";
        return "";
    }
    internal static JsonNode? ParseResponse(string raw,string? expected){
        if(raw.Length>64000)return null;
        string s=raw.Trim();
        try{if(JsonNode.Parse(s) is JsonObject obj)return obj;}catch(System.Text.Json.JsonException){}
        // Only unwrap exactly one complete fence or one raw body; never search for
        // a JSON substring in prose or accept a partial response.
        var f=new string((char)96,3);
        if(s.StartsWith(f,StringComparison.Ordinal)&&s.EndsWith(f,StringComparison.Ordinal)&&s.Split(f).Length==3){
            int newline=s.IndexOf('\n');if(newline<0)return null;
            s=s[(newline+1)..^3].Trim();
            try{if(JsonNode.Parse(s) is JsonObject obj)return obj;}catch(System.Text.Json.JsonException){}
        }
        if(expected=="body"&&SyntaxFactory.ParseStatement(s,consumeFullText:true) is BlockSyntax b&&!b.ContainsDiagnostics&&!b.DescendantTrivia().Any(t=>t.IsDirective))return new JsonObject{["body"]=s};
        if(expected=="code"&&CSharpSourceRoles.IsSource(s)&&!CSharpSourceRoles.Parse(s).ContainsDiagnostics)return new JsonObject{["code"]=s};
        return null;
    }
    internal static void Check(){
        var p=Prompt("Implement a C# interval merging library. Include xUnit tests.");
        if(p.Contains("Include xUnit tests.")||!p.Contains("positional constructor")||!p.Contains("FINAL OUTPUT CONTRACT")||!Prompt("Write a C# CSV parser. Include error handling and xUnit tests.").Contains("Include error handling.")||!Prompt("Write a C# CSV parser. Include xUnit tests.",true).Contains("Include xUnit tests."))throw new IOException("Production stage prompt isolation fixture failed.");
        string f=new string((char)96,3);
        string code=f+"csharp\nclass Cache<T>{} class CacheFinal<T>{}\n"+f;
        if(!Conflicting(code)||Conflicting(f+"csharp\nclass Cache<T>{} class CacheEntry<T>{}\n"+f))throw new IOException("Competing version fixture.");
        if(ParseResponse("{ return 1; }","body")?["body"]?.ToString()!="{ return 1; }"||ParseResponse(f+"csharp\n{return 1;}\n"+f,"body")==null||ParseResponse("prose {return 1;}","body")!=null||ParseResponse("{return 1;} class Inject{}","body")!=null)throw new IOException("Repair response fallback fixture.");
    }
}
