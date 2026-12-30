using System.Diagnostics;
using System.Text;
namespace LocalDesk;
public sealed record CodingResult(string Digest,int Passed,int Total,double Seconds,int Version);
internal static class CodingBenchmark
{
    internal const int Version=3;
    internal const int FixtureCount=9;
    internal static double? Score(CodingResult? r,string? digest)=>r!=null&&r.Digest==digest&&(r.Version==Version&&r.Total==FixtureCount||r.Version==2&&r.Total==6)&&r.Passed>=0&&r.Passed<=r.Total?r.Passed/(double)r.Total:null;
    internal static bool Current(CodingResult? r,string? digest)=>Score(r,digest)!=null&&r?.Version==Version;
    internal static async Task<CodingResult> Run(OllamaClient client,string model,CancellationToken ct,Action<string> report,int? residentContext=null,int startupMiB=9000){
        await client.Connect(ct);
        var digest=await QualitySuite.Digest(client,model,ct)??throw new IOException("Model identity unavailable.");
        int context=residentContext??4096;
        if(residentContext==null){
            WorkflowRam.Require(startupMiB,4,"Coding benchmark");
            await client.Load(model,ct,context);
        }
        if(ResourceReader.Ram() is {} loaded&&(loaded.Total-loaded.Used)<4096UL*1048576UL)throw new IOException("Coding benchmark deferred: 4 GiB available RAM reserve not met.");
        var watch=Stopwatch.StartNew();int passed=0;
        var tasks=new[]{
            ("Write a standalone C# class Fixture with public static int Add(int a,int b) returning a+b. Return only one complete fenced C# code block.","Add"),
            ("Write a standalone C# class Fixture with public static async System.Threading.Tasks.Task Wait(System.Threading.CancellationToken token) awaiting Task.Delay(1,token). Include all imports. Return only one fenced C# code block.","Wait"),
            ("Fix this C# compiler error: public class Fixture { public System.TimeSpan Delay {get;} public Fixture(System.TimeSpan delay = System.TimeSpan.FromSeconds(1)){Delay=delay;} } . Preserve the one-second default and supplied values. Return one complete fenced C# code block.","Fixture"),
            ("Write a complete C# class Fixture with an async Save method using SemaphoreSlim to serialize writes. Wait with the supplied cancellation token, release only after successful acquisition. Return one fenced C# source block.","Save"),
            ("Write a complete C# class Fixture with a static async Retry method, retries a Func<Task> on failure at most three times with a cancellable capped exponential delay. Return one fenced C# block.","Retry"),
            ("Write a complete C# class Fixture with a static Save method that serializes a string to a temporary file then atomically replaces or moves it to the destination. Return one fenced C# block.","Save"),
            ("Write a standalone C# CSV parser with a public Parse method supporting quoted fields, escaped quotes and malformed input. Return one complete fenced C# code block.","Parse"),
            ("Implement a standalone C# LRU cache with a public Get method, capacity and genuine least-recently-used ordering. Return one complete fenced C# code block.","Get"),
            ("Implement a standalone C# JSON-backed key-value store with public Get and Set methods and atomic writes. Return one complete fenced C# code block.","Get")};
        foreach(var (prompt,marker) in tasks){
            if(ResourceReader.Ram() is {} memory&&(memory.Total-memory.Used)<4096UL*1048576UL)throw new IOException("Coding benchmark stopped: RAM reserve.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var text=new StringBuilder();await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=768,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new(){Text=prompt}]},s=>text.Append(s),timeout.Token,false);
            var code=text.ToString();var compile=await ChatAnswerChecks.Compile(prompt,code,ct);
            var sources=ChatAnswerChecks.Sources(code);
            bool ok=client.LastChatFinishReason=="stop"&&compile?.Status=="Compiled"&&sources.Any(s=>CSharpSourceRoles.PublicApi(s).Any(a=>a.Contains(":"+marker,StringComparison.Ordinal)))
                &&ArchitectureSignals.Findings(sources).Length==0;
            string joined=string.Join("\n",sources);
            if(prompt.Contains("exponential delay"))ok&=System.Text.RegularExpressions.Regex.IsMatch(joined,@"\b(?:for|while)\s*\(")&&joined.Contains("Task.Delay")&&(joined.Contains("Math.Pow")||joined.Contains("<<")||joined.Contains("* 2")||joined.Contains("*= 2"));
            if(prompt.Contains("atomically"))ok&=joined.Contains("File.Move")||joined.Contains("File.Replace");
            if(TaskFocus.Kind(prompt) is "csv" or "lru" or "kv")ok&=ChatAnswerChecks.Missing(ChatAnswerChecks.Coverage(prompt,code)).Length==0;
            if(ok)passed++;report((ok?"PASS: ":"FAIL: ")+marker+" — compiler-only fixture (behavior not executed).");
        }
        if(await QualitySuite.Digest(client,model,ct)!=digest)throw new IOException("Model changed during benchmark.");
        return new(digest,passed,FixtureCount,watch.Elapsed.TotalSeconds,Version);
    }
}
