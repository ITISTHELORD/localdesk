using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace LocalDesk;
public sealed record RoleBenchmarkResult(string Digest,int Version,DateTime TestedUtc,int Planner,int Reviewer,int Synthesis,double Seconds,double LoadSeconds);
internal static class RoleBenchmark
{
    internal const int Version=1;
    internal static async Task Run(string root,string[] models,CancellationToken ct)
    {
        var client=new OllamaClient();await client.Connect(ct);
        var results=new Dictionary<string,RoleBenchmarkResult>();
        foreach(var model in models.Distinct().Take(5)){
            ct.ThrowIfCancellationRequested();
            var digest=await QualitySuite.Digest(client,model,ct);if(digest==null)continue;
            var watch=Stopwatch.StartNew();
            try{
                await client.Load(model,ct,4096);double load=watch.Elapsed.TotalSeconds;
                watch.Restart();
                async Task<string> Ask(string prompt,JsonObject schema,int budget=512){
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    var sb=new StringBuilder();await client.Chat(new Conversation{Model=model,ContextTokens=4096,OutputTokens=budget,Messages=[new(){Text=prompt}],Sampling=SamplingProfile.Preset("Deterministic")},x=>sb.Append(x),timeout.Token,false,responseSchema:schema);
                    return client.LastChatFinishReason=="length"?"":sb.ToString();
                }
                int planner=0,reviewer=0,synthesis=0;
                foreach(var (question,terms) in new[]{("Find authored animation keys in a USD scene archive.",new[]{"timesamples","skelanimation","keyframe","rotation"}),("Find the required minimum Python version in a source distribution.",new[]{"python","version","requires-python","pyproject"}),("Find evidence of a failed deployment in logs.",new[]{"deploy","fail","error","log"})}){
                    var raw=await Ask("Task: "+question+"\nReturn two short relevant search queries using concrete search terms, as a JSON queries array.",ArchiveProtocol.SearchSchema(),256);
                    var queries=ArchiveProtocol.Queries(raw);
                    if(queries.Length>0&&terms.Any(t=>queries.Any(q=>q.Contains(t,StringComparison.OrdinalIgnoreCase))))planner++;
                }
                ArchiveEvidence[] e=[new("Z7","fixture.zip","size.usda","float size = 1.0 float size.timeSamples = { 2: -2.0, 4: -4.0, }",true),new("Z14","fixture.zip","log.txt","The build failed. No deployment took place.",true),new("Z19","fixture.zip","readme.txt","The renderer supports offline rendering for animation and illustration.",true)];
                EvidenceReport.Finding[] claims=[new(e[0],"Sampled size changes from 1.0 to -4.0.",e[0].Excerpt),new(e[1],"Deployment succeeded.",e[1].Excerpt),new(e[2],"The renderer supports offline rendering for animation.",e[2].Excerpt)];
                var audit=SemanticAudit.Parse(await Ask(SemanticAudit.Prompt(claims),SemanticAudit.Schema(claims)),claims);
                if(audit.GetValueOrDefault("Z7")=="contradicted")reviewer++;
                if(audit.GetValueOrDefault("Z14")=="contradicted")reviewer++;
                if(audit.GetValueOrDefault("Z19")=="supported")reviewer++;
                // Exact fixture answers test source selection, schema adherence and factual extraction.
                foreach(var (question,expected,answer) in new[]{("What was the size at time code 4?","Z7","-4.0"),("What was the deployment outcome?","Z14","No deployment took place."),("What does the renderer support?","Z19","offline rendering for animation and illustration")}){
                    var packet=AnchorPacket.Create(e,"fixture",3000,3);
                    var raw=await Ask(question+"\nReturn exactly one findings row. Use the correct evidence_id and copy the short answer verbatim from the selected excerpt, without extra prose.\n"+packet.Text,packet.Schema(),256);
                    var found=packet.Parse(raw,out _);
                    // The numerical answer is shorter than the minimum prose length; grade exact extraction directly in this fixture.
                    try{var row=(JsonNode.Parse(raw)?["findings"] as JsonArray)?.SingleOrDefault();if(row?["evidence_id"]?.ToString()==expected&&string.Equals(row?["finding"]?.ToString().Trim().TrimEnd('.'),answer.TrimEnd('.'),StringComparison.OrdinalIgnoreCase))synthesis++;}catch(Exception ex) when(ex is JsonException or InvalidOperationException){}
                }
                if(await QualitySuite.Digest(client,model,ct)!=digest)throw new IOException("Model identity changed.");
                results[model]=new(digest,Version,DateTime.UtcNow,planner,reviewer,synthesis,watch.Elapsed.TotalSeconds,load);
                File.WriteAllText(Path.Combine(root,"role-benchmark.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
            }catch(Exception e) when(!ct.IsCancellationRequested){File.AppendAllText(Path.Combine(root,"role-benchmark-errors.txt"),model+": "+e.Message+"\n");}
        }
        if(results.Count==0)throw new IOException("No role benchmark finished.");
    }
    internal static double? ReviewScore(RoleBenchmarkResult? result,string? digest)=>result!=null&&result.Version==Version&&digest!=null&&result.Digest==digest&&result.Reviewer is >=0 and <=3?result.Reviewer/3.0:null;
}
