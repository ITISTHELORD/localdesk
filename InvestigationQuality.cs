using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class ArchiveBinary
{
    internal static bool Supported(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".blend" or ".usdc" or ".usd" or ".usdz" or ".glb" or ".fbx" or ".abc";
    internal static string? Inspect(ZipArchiveEntry entry,CancellationToken ct)
    {
        using var s=entry.Open();
        var head=new byte[32];int n=Read(s,head,ct);if(n<8)return null;
        var ext=Path.GetExtension(entry.Name).ToLowerInvariant();
        if(head.AsSpan(0,8).SequenceEqual("PXR-USDC"u8))return "OpenUSD binary Crate signature confirmed; time samples require a USD decoder.";
        if(head.AsSpan(0,4).SequenceEqual("glTF"u8)&&n>=20)
        {
            uint version=BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4,4)),len=BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12,4));
            if(version!=2||len>4*1024*1024||len<2||!head.AsSpan(16,4).SequenceEqual("JSON"u8))return "GLB signature confirmed; JSON chunk not inspected.";
            var json=new byte[(int)len];int copy=Math.Min((int)len,n-20);Array.Copy(head,20,json,0,copy);
            if(Read(s,json.AsSpan(copy),ct)!=len-copy)return "GLB signature confirmed; incomplete JSON chunk.";
            try{var doc=JsonNode.Parse(json);var a=doc?["animations"] as JsonArray;return $"GLB v2 JSON parsed: {a?.Count??0} animation definitions; channel counts: {string.Join(", ",(a??[]).Take(12).Select(x=>(x?["channels"] as JsonArray)?.Count??0))}. Binary keyframe buffers not decoded.";}catch(Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException){return "GLB signature confirmed; JSON parse failed.";}
        }
        if(ext==".blend")
        {
            if(head.AsSpan(0,7).SequenceEqual("BLENDER"u8))return "Blender project signature confirmed; scene/action contents require Blender decoding.";
            if(head[0]==0x1f&&head[1]==0x8b)return "Gzip-compressed Blender candidate; animation contents not decoded.";
            if(head.AsSpan(0,4).SequenceEqual(new byte[]{0x28,0xb5,0x2f,0xfd}))return "Zstandard-compressed Blender candidate; animation contents not decoded.";
        }
        if(ext==".fbx"&&Encoding.ASCII.GetString(head).StartsWith("Kaydara FBX Binary",StringComparison.Ordinal))return "Binary FBX signature confirmed; animation tracks not decoded.";
        if(ext==".usdz"&&head[0]==80&&head[1]==75)return "USDZ ZIP container signature confirmed; nested USD layers not decoded.";
        if(ext==".abc"&&Encoding.ASCII.GetString(head).StartsWith("Ogawa",StringComparison.Ordinal))return "Alembic Ogawa signature confirmed; animation samples not decoded.";
        return null;
    }
    static int Read(Stream s,Span<byte> dest,CancellationToken ct){int n=0;while(n<dest.Length){ct.ThrowIfCancellationRequested();int r=s.Read(dest[n..]);if(r==0)break;n+=r;}return n;}
    internal static void Check(string root,CancellationToken ct)
    {
        var path=Path.Combine(root,"binary-check-"+Guid.NewGuid().ToString("N")+".zip");
        try{
            using(var z=ZipFile.Open(path,ZipArchiveMode.Create)){
                using(var b=z.CreateEntry("clip.usdc").Open())b.Write("PXR-USDC123456789"u8);
                using(var b=z.CreateEntry("scene.blend").Open())b.Write("BLENDER-v4000000"u8);
                using(var b=z.CreateEntry("clip.glb").Open()){
                    var data=Encoding.UTF8.GetBytes("""{"animations":[{"channels":[{},{}]}]}""");
                    var header=new byte[20];"glTF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4),2);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8),(uint)(20+data.Length));BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12),(uint)data.Length);"JSON"u8.CopyTo(header.AsSpan(16));b.Write(header);b.Write(data);
                }
            }
            using var zip=ZipFile.OpenRead(path);
            if(!Inspect(zip.GetEntry("clip.glb")!,ct)!.Contains("1 animation definitions")||!Inspect(zip.GetEntry("scene.blend")!,ct)!.Contains("Blender project")||!Inspect(zip.GetEntry("clip.usdc")!,ct)!.Contains("Crate"))throw new Exception("Binary asset checks failed.");
        }finally{File.Delete(path);}
    }
}
internal static class InvestigationQuality
{
    internal const string Guidance="You are LocalDesk's analysis component. LocalDesk has actually opened the attached ZIPs read-only, inventoried directory entries and read the selected content below. Report those tool observations as completed local inspection. Do not say you cannot inspect ZIPs or tell the user to extract files merely to read already observed excerpts. Distinguish tool-observed data from inference, and binary formats from decoded animation data. Never claim absence from partial inspection. Cite exact [Z#] IDs. Give a direct useful answer, not a generic disclaimer.";
    internal static int ReviewBudget(int context,int evidenceChars)=>Math.Clamp(512+evidenceChars/12,512,Math.Min(1536,Math.Max(512,context/4)));
    internal static string? Concern(string answer,bool observed,string citations,string filenames,string? finish)
    {
        if(string.IsNullOrWhiteSpace(answer))return "Empty answer.";
        if(finish=="length")return "Output limit reached.";
        if(System.Text.RegularExpressions.Regex.IsMatch(answer,@"\b(?:cannot|can't|unable to|do not have (?:direct )?access to)\s+(?:directly\s+)?(?:read|inspect|analy[sz]e|access|open|verify)\b.{0,100}\b(?:ZIP|archive|file contents|actual animation content)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return "Answer understates completed local inspection.";
        if(observed&&System.Text.RegularExpressions.Regex.IsMatch(answer,@"\b(?:neither archive contains|no actual animation (?:data|content)|no animation data (?:was )?(?:found|present))\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return "Potential contradiction with observed animation evidence.";
        if(citations.StartsWith("Unknown")||filenames.StartsWith("Quoted filenames not found"))return citations+" "+filenames;
        if(observed&&citations.StartsWith("No entry"))return "No cited observed entries.";
        return null;
    }
    internal static void Check()
    {
        var fixture=new Conversation{ContextTokens=65536,OutputTokens=19456};using(var scope=new AdaptiveRunLimits(fixture,16384,4096,()=>{})){var recovered=System.Text.Json.JsonSerializer.Deserialize<Conversation>(System.Text.Json.JsonSerializer.Serialize(fixture))!;AdaptiveRunLimits.Recover(recovered);if(recovered.ContextTokens!=65536||recovered.OutputTokens!=19456)throw new Exception("Interrupted context profile recovery failed.");}if(fixture.ContextTokens!=65536||fixture.OutputTokens!=19456)throw new Exception("Temporary context profile restore failed.");
        if(AdaptiveRunLimits.Choose(65536,19456,"Review ZIP files",true)!=(16384,4096)||AdaptiveRunLimits.Choose(65536,19456,"Hello",false)!=(8192,1024))throw new Exception("Adaptive run limits failed.");
        if(Concern("I cannot directly read or analyze the contents of ZIP archives.",true,"ok","ok","stop")==null||Concern("LocalDesk inspected the files; binary data remains unknown.",true,"ok","ok","stop")!=null||ReviewBudget(8192,12000)<=512)throw new Exception("Investigation quality gate failed.");
    }
}
internal sealed class AdaptiveRunLimits : IDisposable
{
    readonly Conversation chat;readonly int ctx,output;readonly Action restore;
    internal AdaptiveRunLimits(Conversation c,int target,int budget,Action onRestore){chat=c;ctx=c.ContextTokens;output=c.OutputTokens;restore=onRestore;c.ConfiguredContextBeforeRun=ctx;c.ConfiguredOutputBeforeRun=output;c.ContextTokens=target;c.OutputTokens=budget;}
    internal static void Recover(Conversation c){if(c.ConfiguredContextBeforeRun is int original&&c.ConfiguredOutputBeforeRun is int budget&&original>=4096&&budget>=256&&budget<original/2){c.ContextTokens=original;c.OutputTokens=budget;}c.ConfiguredContextBeforeRun=null;c.ConfiguredOutputBeforeRun=null;}
    public void Dispose(){chat.ContextTokens=ctx;chat.OutputTokens=output;chat.ConfiguredContextBeforeRun=null;chat.ConfiguredOutputBeforeRun=null;restore();}
    internal static (int Context,int Output) Choose(int context,int output,string prompt,bool zip)
    {
        bool hard=zip||SmartInference.Complex(prompt,false,false)||LocalEffort.MoreThought(prompt);
        int budget=Math.Min(output,hard?4096:1024);
        int target=hard?16384:8192;
        if(context<=target||output<=0)return(context,output);
        return(Math.Min(context,target),Math.Min(budget,(target-1)/2));
    }
}

public sealed partial class MainWindow
{
    AdaptiveRunLimits? BeginAdaptiveRun(string prompt)
    {
        var chat=current;var (context,budget)=AdaptiveRunLimits.Choose(chat.ContextTokens,chat.OutputTokens,prompt,pendingFiles.Count>0);
        if(context==chat.ContextTokens&&budget==chat.OutputTokens)return null;
        var scope=new AdaptiveRunLimits(chat,context,budget,()=>{loadedModel=null;store.Save(chat);if(ReferenceEquals(chat,current)&&!closingWorkspace){Show(chat);Save();}});
        loadedModel=null;AddActivity("inference",$"Intelligent temporary run limits: {context:N0} context, {budget:N0} output. Custom profile restored after run; long follow-ups retain full context.");return scope;
    }
}
