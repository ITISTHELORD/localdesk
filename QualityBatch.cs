using System.Text.Json;
namespace LocalDesk;
internal static class QualityBatch
{
    internal static async Task Run(string root,string[] models,CancellationToken ct)
    {
        var results=new Dictionary<string,QualityResult>(StringComparer.OrdinalIgnoreCase);
        var client=new OllamaClient();await client.Connect(ct);
        foreach(var model in models.Distinct().Take(8)){
            ct.ThrowIfCancellationRequested();
            var notes=new List<string>();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            try{
                var result=await QualitySuite.Run(client,model,ct,notes.Add);
                results[model]=result;
                File.WriteAllText(Path.Combine(root,"quality-batch-v2.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
                notes.Add($"{model}: {result.Passed}/{result.Total}; inference {result.Seconds:F2}s; including preparation {watch.Elapsed.TotalSeconds:F2}s");
                File.AppendAllLines(Path.Combine(root,"quality-batch-v2.txt"),notes);
            }catch(Exception e) when(!ct.IsCancellationRequested){File.AppendAllText(Path.Combine(root,"quality-batch-v2.txt"),model+": failed: "+e.Message+"\n");}
            finally{try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));using var unload=await client.Post("/api/generate",new{model=OllamaClient.RuntimeModel(model),keep_alive=0},timeout.Token);}catch{}}
        }
        if(results.Count==0)throw new IOException("No model completed the quality batch.");
    }
}
