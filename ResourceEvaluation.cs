using System.Text;
using System.Text.Json;
namespace LocalDesk;
internal static class ResourceEvaluation
{
    internal static async Task Run(string root,CancellationToken ct)
    {
        var client=new OllamaClient();await client.Connect(ct);
        var results=new Dictionary<string,object>();
        foreach(var model in new[]{LocalModel.Gemma.Id,LocalModel.Fast.Id}){
            ct.ThrowIfCancellationRequested();
            try{
                var digest=await QualitySuite.Digest(client,model,ct);
                if(digest==null)continue;
                var sample=await GpuBenchmark.Measure(client,model,16384,ct);
                if(await QualitySuite.Digest(client,model,ct)!=digest)throw new IOException("Model changed.");
                results[model]=new{Digest=digest,Sample=sample};
                File.WriteAllText(Path.Combine(root,"resource-evaluation.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
                if(model==LocalModel.Fast.Id){
                    var e1=new ArchiveEvidence("Z1","fixture","size.usda","float size = 1.0 float size.timeSamples = { 2: -2.0, 4: -4.0, }",true);
                    var e2=new ArchiveEvidence("Z2","fixture","notes.txt","The service is approved for deployment, but no tests have been run.",true);
                    EvidenceReport.Finding[] rows=[new(e1,"The sampled size changes from 1.0 to -4.0.",e1.Excerpt),new(e2,"The service is approved for deployment.",e2.Excerpt),new(new("Z3","fixture","log.txt","The build failed. No deployment took place.",true),"The deployment succeeded.","The build failed. No deployment took place.")];
                    var answer=new StringBuilder();await client.Chat(new Conversation{Model=model,ContextTokens=16384,OutputTokens=512,Messages=[new(){Text=SemanticAudit.Prompt(rows)}],Sampling=SamplingProfile.Preset("Deterministic")},x=>answer.Append(x),ct,false,responseSchema:SemanticAudit.Schema(rows));
                    var verdict=SemanticAudit.Parse(answer.ToString(),rows);File.WriteAllText(Path.Combine(root,"semantic-audit-live.txt"),answer.ToString()+"\n"+(verdict.GetValueOrDefault("Z1")!="supported"&&verdict.GetValueOrDefault("Z2")=="supported"&&verdict.GetValueOrDefault("Z3")!="supported"?"Fixture passed":"Fixture did not fully pass"));
                }
            }catch(Exception e) when(!ct.IsCancellationRequested){File.AppendAllText(Path.Combine(root,"resource-evaluation-errors.txt"),model+": "+e.Message+"\n");}
            finally{try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));using var unload=await client.Post("/api/generate",new{model=OllamaClient.RuntimeModel(model),keep_alive=0},timeout.Token);}catch{}}
        }
        if(results.Count==0)throw new IOException("No GPU measurements returned.");
    }
}
