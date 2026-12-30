using System.Diagnostics;
using System.Text;
namespace LocalDesk;

public sealed partial class MainWindow
{
    static string InspectionLog(int rows,string[] seals)
    {
        string[] places=["Orchard","Field","Clock","Harbor","Square","Garden","Depot"];
        var log=new StringBuilder();
        for(int i=0;i<rows;i++){
            int pos=i==2?0:i==rows/2?1:i==rows-3?2:-1;
            if(pos>=0)log.AppendLine($"Exception {pos+1}. The signed inspection seal is {seals[pos]}.");
            else log.AppendLine($"Entry {i:D5}: {places[i%places.Length]} stored {11+i%79} brass valves in locker {i%719:D3} for inventory.");
        }
        return log.ToString();
    }

    async Task CheckLongInputs(string root,string report)
    {
        const string question="Report all three signed inspection seals in order, exactly as recorded. Return only the three codes.";
        string[] fileSeals=["BIRCH-8432","EMBER-2751","CEDAR-4608"];
        string[] pasteSeals=["ASTRA-6704","MINT-1932","CORAL-5826"];
        int rows=2400;
        var body=InspectionLog(rows,fileSeals);
        var estimate=await MeasureBasaltDraft(body+"\n"+question,[],CancellationToken.None);
        rows=(int)Math.Round(rows*60700d/estimate.Input);
        body=InspectionLog(rows,fileSeals);
        var path=Path.Combine(root,"Inspection-ledger.txt");
        await File.WriteAllTextAsync(path,body);
        input.Text=question;
        var snapshot=await ReviewQwenFastFile(path,QwenPreviewBytes,checkPreview:true);
        if(snapshot?.Whole!=true||snapshot.Bytes<=QwenExcerptReader.FastMaxPayload)
            throw new IOException("Long document did not fit in the whole-file preview.");
        var fileBudget=await MeasureBasaltDraft(question,[snapshot],CancellationToken.None);
        AddQwenExcerpt(snapshot);
        async Task Verify(string mode,BasaltDraft budget,string[] expected){
            if(!budget.Fits||budget.Input<58000)throw new IOException($"Unexpected {mode} token count: {budget.Summary}");
            var clock=Stopwatch.StartNew();
            int previous=current.Messages.Count;
            await Send();
            var reply=current.Messages.LastOrDefault();
            if(current.Messages.Count<=previous||reply?.RunModel!=Qwen4BasaltPreset.LongId||reply.Role!="assistant")
                throw new IOException($"Long {mode} send failed: {status.Text}");
            int index=0;
            foreach(string seal in expected){
                int found=reply.Text.IndexOf(seal,index,StringComparison.Ordinal);
                if(found<0)throw new IOException($"Missing {mode} evidence {seal}: {reply.Text}");
                index=found+seal.Length;
            }
            if(qwenExcerpts.Count!=0||!contextUsed.Text!.Contains(budget.Input.ToString("N0")))throw new IOException("Attachment release or prompt meter failed.");
            File.AppendAllText(report,$"PASS {mode}: {budget.Input:N0} prompt tokens. Beginning, middle and end recovered in order. Send completed in {clock.Elapsed.TotalSeconds:F2}s.\n");
        }
        await Verify("whole file",fileBudget,fileSeals);
        string pasted=InspectionLog(rows,pasteSeals)+"\n"+question;
        input.Text=pasted;
        var pasteBudget=await MeasureBasaltDraft(pasted.Trim(),[],CancellationToken.None);
        await Verify("paste",pasteBudget,pasteSeals);
    }
}
