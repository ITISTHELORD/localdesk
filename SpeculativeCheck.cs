using System.Diagnostics;
using System.Text;
namespace LocalDesk;
internal static class SpeculativeCheck
{
    internal static async Task Run(string root,string executable)
    {
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        File.WriteAllLines(Path.Combine(root,"speculative-live.txt"),await Measure(executable,ct.Token));
    }
    internal static async Task<List<string>> Measure(string executable,CancellationToken token)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ollama=new OllamaClient();await ollama.Connect(ct.Token);
        var resident=await ResourceReader.Residents(ollama.Http,ct.Token);
        if(resident==null||resident.Count!=0)throw new IOException("An Ollama model is already loaded; avoid disrupting active models.");
        var model=NativeLlama.ResolveOllamaModel(ModelStorage.CurrentFolder,LocalModel.Fast.Id)??throw new IOException("Local Qwen model not found.");
        var rows=new List<string>();
        const string prompt="Return a JSON array with 12 objects. Each object has keys name, status, description, and value. Use the same description 'A repeatable test entry' and status 'ready' each time. Names should be item1 through item12, values 1 through 12. Return only JSON.";
        foreach(var mode in new[]{"none","ngram-simple"})
        {
            using var server=await NativeLlama.Start(executable,model,4096,99,"f16",ct.Token,mode);
            var client=new OllamaClient();client.UseOrigin(server.Origin,true);client.NativeStreaming=true;
            var text=new StringBuilder();GenerationSpeed? last=null;client.Speed+=x=>{if(x.Finished)last=x;};
            var timer=Stopwatch.StartNew();
            await client.Chat(new Conversation{Model=NativeLlama.Alias,ContextTokens=4096,OutputTokens=512,Thinking=false,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new ChatMessage{Text=prompt}]},s=>text.Append(s),ct.Token,false);
            if(last==null||last.TokenCountEstimated||last.Tokens<=0||text.Length==0)throw new IOException(mode+" did not generate measured text.");
            rows.Add($"{mode}: {last.Tokens} output tokens, {timer.Elapsed.TotalSeconds:F2}s, {last.Tokens/timer.Elapsed.TotalSeconds:F2} end-to-end tok/s");
        }
        return rows;
    }
}
