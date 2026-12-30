using System.Diagnostics;
using System.Text.Json;

namespace LocalDesk;

internal static class WriterInference
{
    internal const int Context=8192, Output=1536;
    internal static async Task<WriterTrial> Run(OllamaClient client,WriterWorkspace.Model model,string digest,
        WriterWorkspace.Exercise task,string passage,int startup,bool release,Action<string> progress,CancellationToken ct)
    {
        if(passage.Length>(Context-Output-1024)*2)throw new IOException("Select a shorter passage for this 8K writing session.");
        await SpecialistCoordination.RequireStage(client,model.Id,Context,digest,startup,ct);
        string alias=OllamaClient.RuntimeModel(model.Id);
        long? peak=null,ram=null,gpu=null;
        async Task Sample(CancellationToken token){
            var rows=await ResourceReader.Residents(client.Http,token);
            var entry=rows?.FirstOrDefault(r=>r.Name.Equals(alias,StringComparison.OrdinalIgnoreCase));
            if(entry==null)return;
            peak=Math.Max(peak??0,entry.Bytes);
            if(entry.VramBytes is {} v && v>=0 && v<=entry.Bytes){
                ram=Math.Max(ram??0,entry.Bytes-v);gpu=Math.Max(gpu??0,v);
            }
        }
        async Task Monitor(CancellationToken token){
            try{
                while(true){await Task.Delay(750,token);await Sample(token);}
            }catch(OperationCanceledException) when(token.IsCancellationRequested){}
        }
        var watch=Stopwatch.StartNew();
        bool complete=false;
        try{
            progress("Loading "+model.Name+"…");
            await client.Load(model.Id,ct,Context);
            await Sample(ct);
            if(ResourceReader.Ram() is not {} available || available.Total-available.Used<4UL*1073741824)
                throw new IOException("Writing session needs 4 GiB of free system RAM after model load.");
            progress(model.Name+" is writing…");
            string instruction=task.Brief+(task.Name=="Critique only"?" Give feedback only.":
                " Return only the finished passage or requested writing, without a preface, edit commentary, or Markdown fences.");
            using var polling=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var monitor=Monitor(polling.Token);
            try{
                using var response=await client.Post("/api/chat",new{model=alias,stream=false,think=false,keep_alive=release||client.KeepAliveMinutes==0?"2m":client.KeepAlive,
                    messages=new[]{new{role="system",content=instruction},new{role="user",content=passage}},
                    options=new{num_ctx=Context,num_predict=Output,temperature=0.55,seed=41}},ct);
                await OllamaClient.Check(response,ct);
                using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var row=doc.RootElement;
                if(!row.TryGetProperty("done",out var done)||done.ValueKind!=JsonValueKind.True||
                    !row.TryGetProperty("done_reason",out var finish)||finish.GetString()!="stop")
                    throw new IOException("The model stopped before completing the passage. Try a shorter selection.");
                string text=row.GetProperty("message").GetProperty("content").GetString()?.Trim()??"";
                if(text.Length==0)throw new IOException("The model returned an empty passage.");
                double? rate=row.TryGetProperty("eval_count",out var count)&&count.TryGetInt64(out long tokens)&&tokens>0&&
                    row.TryGetProperty("eval_duration",out var duration)&&duration.TryGetInt64(out long ns)&&ns>0?tokens*1e9/ns:null;
                polling.Cancel();await monitor;
                await Sample(ct);
                if(await QualitySuite.Digest(client,model.Id,ct)!=digest)throw new IOException("Model identity changed during this run.");
                complete=true;
                return new(model.Id,digest,text,watch.Elapsed.TotalSeconds,rate,peak,ram,gpu);
            }finally{polling.Cancel();await monitor;}
        }finally{
            if(release||!complete||client.KeepAliveMinutes==0){
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var rows=await ModelUnload.Residents(client,cleanup.Token);
                if(rows.Any(r=>r.Name.Equals(alias,StringComparison.OrdinalIgnoreCase))){
                    progress("Releasing "+model.Name+"…");
                    await ModelUnload.ReleaseExact(client,alias,cleanup.Token);
                }
            }
        }
    }
}
