using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;

namespace LocalDesk;

internal static class ModelUnload
{
    internal static async Task StopOwned(Process process,CancellationToken ct)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree:true); }
        catch (InvalidOperationException) when (process.HasExited) { return; }
        await process.WaitForExitAsync(ct);
    }

    internal static async Task<List<ResidentMemory>> Residents(OllamaClient client,CancellationToken ct)
    {
        using var response = await client.Http.GetAsync("/api/ps", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var residents = new List<ResidentMemory>();
        foreach(var row in json.RootElement.GetProperty("models").EnumerateArray()){
            var name = (row.TryGetProperty("name",out var field) ? field : row.GetProperty("model")).GetString();
            if(string.IsNullOrEmpty(name)) throw new IOException("Ollama returned an unidentified resident model.");
            long size=row.TryGetProperty("size",out var bytes)&&bytes.TryGetInt64(out long n)?n:0;
            long? vram=row.TryGetProperty("size_vram",out var gpu)&&gpu.TryGetInt64(out long v)&&v>=0&&v<=size?v:null;
            int? context=row.TryGetProperty("context_length",out var ctx)&&ctx.TryGetInt32(out int c)?c:null;
            residents.Add(new(name,size,vram,context));
        }
        return residents;
    }

    internal static async Task<string> Ollama(OllamaClient client,string model,IEnumerable<LocalModel> catalog,CancellationToken ct)
    {
        if (client.Compatible || client.Http.BaseAddress?.IsLoopback!=true)
            throw new InvalidOperationException("Unload is available on local model connections.");
        var rows=await Residents(client,ct);
        var aliases=catalog.Append(LocalModel.FromTag(model)).DistinctBy(x=>x.Id)
            .ToDictionary(x=>OllamaClient.RuntimeModel(x.Id),x=>x.Name,StringComparer.OrdinalIgnoreCase);
        var owned=rows.Where(r=>aliases.ContainsKey(r.Name)).ToList();
        var target=owned.FirstOrDefault(r=>r.Name.Equals(OllamaClient.RuntimeModel(model),StringComparison.OrdinalIgnoreCase));
        if(target==null){
            if(owned.Count==0)return "No matching LocalDesk model is loaded on this connection.";
            if(owned.Count>1)return "Several LocalDesk models are loaded. Select the one to unload.";
            target=owned[0];
        }
        await ReleaseExact(client,target.Name,ct);
        string allocation=target.Bytes>0?$" Previous allocation: {target.Bytes/1073741824d:F1} GiB.":"";
        return $"{aliases[target.Name]} unloaded.{allocation}";
    }

    internal static async Task ReleaseExact(OllamaClient client,string alias,CancellationToken ct)
    {
        using var reply=await client.Post("/api/generate",new { model=alias,keep_alive=0 },ct);
        await OllamaClient.Check(reply,ct);
        for(int attempt=0;attempt<20;attempt++){
            if(!(await Residents(client,ct)).Any(r=>r.Name.Equals(alias,StringComparison.OrdinalIgnoreCase)))return;
            await Task.Delay(250,ct);
        }
        throw new IOException("Ollama still lists the model in memory. Try unloading again.");
    }
}

public sealed partial class MainWindow
{
    Button? unloadButton;
    bool manualUnload;
    bool CanUnload => !busy && !sendingRequest && !closingWorkspace &&
        (basaltEngine!=null || nativeServer!=null || WriterLocal);

    async Task<string> UnloadModel()
    {
        VerifiedProjectModel.Clear();
        if(!CanUnload)return "Unload is available when the local model is idle.";
        manualUnload=true;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        cancellation=timeout;
        SetBusy(true);
        status.Text="Unloading model…";
        string result;
        try{
            if(nativeServer is {} native){
                string name=Qwen4Fast?"Qwen4 Basalt Fast":beforeQwen!=null?"Qwen4 GGUF":"Native llama.cpp";
                await native.StopForUnload(timeout.Token);
                await RestoreNativeConnection();
                result=name+" unloaded. Previous model connection restored.";
            }else if(basaltEngine is {} basalt){
                await basalt.StopForUnload(timeout.Token);
                StopBasalt(keepSelection:true);
                result="Basalt unloaded. The selected chat can reload it on demand.";
            }else{
                result=await ModelUnload.Ollama(ollama,current.Model,installedModels,timeout.Token);
            }
        }catch(OperationCanceledException){result="Unload interrupted. Model release was not confirmed.";}
        catch(Exception e){result="Could not confirm unload. "+AdaptiveIntelligence.ClipReason(e.Message);}
        finally{
            loadedModel=null;
            cancellation=null;
            if(!closingWorkspace){SetBusy(false);SyncMainModelPicker();}
        }
        status.Text=result;
        residencyEpoch++;releaseNote=result;lastReleaseIdle=result.Contains("unloaded",StringComparison.OrdinalIgnoreCase);
        SetResidency(result);
        QueueResidencyRefresh();
        if(writerHost.IsVisible && writerPage!=null){
            await writerPage.Enter();
            writerPage.Report(result);
        }
        return result;
    }
}
