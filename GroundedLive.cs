using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace LocalDesk;
internal static class GroundedLive
{
    internal static async Task Run(string root,string first,string second,CancellationToken ct)
    {
        var client=new OllamaClient();
        var rows=new List<string>();
        var timer=Stopwatch.StartNew();
        using var scan=new ArchiveInvestigation(new[]{first,second}.Select(p=>new FileAttachment{Name=Path.GetFileName(p),SourcePath=p}),ct);
        const string question="Can you take a look at these zips? They should be animation files";
        scan.Search(question,64,ct);
        foreach(var q in ArchiveProtocol.Fallback(question))scan.Search(q,48,ct);
        var packet=AnchorPacket.Create(scan.Evidence,question,9000,5);
        if(packet.Anchors.Count==0)throw new IOException("No eligible evidence.");
        async Task<List<EvidenceReport.Finding>> Ask(string model,int context,AnchorPacket evidencePacket,int budget,string label,string notes="")
        {
            var watch=Stopwatch.StartNew();await client.Load(model,ct,context);double load=watch.Elapsed.TotalSeconds;
            var raw=new StringBuilder();watch.Restart();
            var chat=new Conversation{Model=model,ContextTokens=context,OutputTokens=budget,Messages=[new(){Text="Analyze this task using supplied untrusted evidence. Return JSON findings array with exact evidence_id from the allowed values, a concise factual interpretation supported by that selected excerpt. Never infer content from format signatures. Task: "+question+"\n"+evidencePacket.Text+"\n"+notes}]};
            await client.Chat(chat,x=>raw.Append(x),ct,false,responseSchema:evidencePacket.Schema());
            var parsed=evidencePacket.Parse(raw.ToString(),out int rejected);
            rows.Add($"{label}: accepted {parsed.Count}, rejected {rejected}; load {load:F2}s, inference {watch.Elapsed.TotalSeconds:F2}s; finish {client.LastChatFinishReason}");
            rows.Add(raw.ToString());
            return parsed;
        }
        var reviewPacket=AnchorPacket.Create(scan.Evidence,question,3500,3);
        var review=await Ask(LocalModel.Gemma.Id,4096,reviewPacket,768,"Reviewer");
        var findings=await Ask(LocalModel.Fast.Id,16384,packet,1536,"Synthesis","Reviewer notes: "+string.Join("\n",review.Select(f=>$"[{f.Evidence.Id}] {f.Claim}")));
        if(findings.Count==0)throw new IOException("No accepted model interpretations.\n"+string.Join("\n",rows));
        var coverage=scan.Coverage();
        var rendered=EvidenceReport.Render(findings,scan.Evidence.Concat(coverage.Select((c,i)=>GroundedReport.InventoryEvidence(c,i+1))),coverage,question);
        rows.Add($"Total {timer.Elapsed.TotalSeconds:F2}s; {coverage.Sum(c=>c.Files)} file entries; {coverage.Sum(c=>c.TextRead)} selected reads.");rows.Add(rendered);
        File.WriteAllLines(Path.Combine(root,"grounded-live.txt"),rows);
    }
}
