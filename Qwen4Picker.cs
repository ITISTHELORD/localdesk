using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Threading;
namespace LocalDesk;

internal static class Qwen4Preset
{
    internal const string Id="localdesk-qwen4-preview", Label="Qwen4 35B (local text preview)";
    internal const int Context=4096, Layers=28, Batch=64, Output=800;
    static string Root => LocalAssets.Location("QWEN4_HOME", "model-downloads");
    internal static string Exe => Path.Combine(Root,"qwen4-runtime-b12973-cuda13.5","runtime","llama-server.exe");
    internal static string Model => Path.Combine(Root,"Qwen4-35B-A3B-UD-IQ3_XXS","Qwen4-35B-A3B-UD-IQ3_XXS-00001-of-00002.gguf");
    internal static bool Available()
    {
        try {
            var second=Model.Replace("-00001-of-","-00002-of-",StringComparison.Ordinal);
            return File.Exists(Exe)&&new FileInfo(Model).Length==17214963808L&&new FileInfo(second).Length==11520258240L;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    internal static string? MemoryBlock(long ram,long gpu,long utilization,bool startup)
    {
        if(ram<(startup?18000:2500)||gpu<(startup?13300:850)||(startup&&utilization>25))
            return $"Qwen4 paused for memory/GPU headroom ({ram:N0} MiB RAM, {gpu:N0} MiB VRAM free; GPU {utilization}%).";
        return null;
    }
    // A browser playing video sometimes reports 1% decode. Encoding, missing
    // telemetry, and heavier decoding remain exclusive, as do the named workloads.
    internal static bool MediaIdle(string encoder,string decoder,bool project)=>
        encoder=="0" && (decoder=="0" || (project && (decoder=="1" || decoder=="2")));
    static bool Running(string name)
    {
        var rows=Process.GetProcessesByName(name);
        try{return rows.Length>0;}finally{foreach(var p in rows)p.Dispose();}
    }
    internal static async Task<long> Check(bool startup,CancellationToken cancel,bool fast=false,bool project=false,bool adaptivePerformance=false,Action<long>? freeVram=null,bool glimmer=false)
    {
        using var c=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        c.CancelAfter(TimeSpan.FromSeconds(6));
        var ct=c.Token;
        foreach(var name in new[]{"veyra_qml_ui","mf_capture_color","mf_capture","frame","ffplay","Unity","HandBrake.Worker","ffmpeg","obs64","basalt"})
            if((!fast||startup||name!="basalt")&&Running(name)){
                if(project&&name=="veyra_qml_ui"&&GlimmerSession.Available())
                    throw new IOException("Veyra is using the GPU. Wait until it finishes before starting a project model.");
                throw new IOException("Stop the active "+name+" workload before using Qwen4.");
            }
        if((startup||fast)&&Running("llama-server"))throw new IOException("Release the other llama.cpp model before using Qwen4.");
        async Task CheckOllama(){
            using var ollama=OllamaClient.Connection(OllamaClient.DefaultOrigin);
            try {
                var resident=await ResourceReader.Residents(ollama,ct);
                if(resident==null&&Running("ollama"))throw new IOException("Could not verify Ollama is idle.");
                if(resident is {Count:>0})throw new IOException("Release the loaded Ollama model before using Qwen4.");
            }catch(HttpRequestException) when(!Running("ollama")) {}
        }
        async Task CheckComfy(int port){
            using var comfy=OllamaClient.Connection(new Uri($"http://127.0.0.1:{port}"));
            try {
                var queue=JsonNode.Parse(await comfy.GetStringAsync("/queue",ct));
                if(queue?["queue_running"] is not JsonArray running||queue["queue_pending"] is not JsonArray pending)
                    throw new IOException("Could not verify that ComfyUI is idle.");
                if(running.Count>0||pending.Count>0)throw new IOException("ComfyUI has queued or active work.");
            }catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.ConnectionError&&(port==8288||!Running("Comfy Desktop"))) {}
        }
        async Task CheckTrellis(){
            if(!fast)return;
            string? gpuLock = Environment.GetEnvironmentVariable("LOCALDESK_GPU_LOCK");
            if (!string.IsNullOrWhiteSpace(gpuLock) && Path.IsPathFullyQualified(gpuLock) && File.Exists(gpuLock))
                throw new IOException("Another task has reserved the GPU.");
            using var trellis=OllamaClient.Connection(new Uri("http://127.0.0.1:8879"));
            try {
                var state=JsonNode.Parse(await trellis.GetStringAsync("/queue-state",ct));
                if(state?["enabled"]?.GetValue<bool>()!=false)throw new IOException("Pause the Trellis Studio queue before using Basalt Fast.");
            }catch(HttpRequestException e) when(e.InnerException is System.Net.Sockets.SocketException{SocketErrorCode:System.Net.Sockets.SocketError.ConnectionRefused}){}
        }
        await Task.WhenAll(CheckOllama(),CheckComfy(8188),CheckComfy(8288),CheckTrellis());
        var exe=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
        if(!File.Exists(exe))exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NVIDIA Corporation","NVSMI","nvidia-smi.exe");
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        info.ArgumentList.Add("--query-gpu=name,memory.free,utilization.gpu"+(fast?",utilization.encoder,utilization.decoder":""));
        info.ArgumentList.Add("--format=csv,noheader,nounits");
        using var p=Process.Start(info)??throw new IOException("NVIDIA telemetry unavailable.");
        var response=p.StandardOutput.ReadToEndAsync(ct);
        try {await p.WaitForExitAsync(ct);}catch(OperationCanceledException){if(!p.HasExited)p.Kill();throw;}
        var rows=(await response).Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(p.ExitCode!=0||rows.Length!=1||ResourceReader.Ram() is not {} mem)throw new IOException("Cannot verify Qwen4 memory headroom.");
        var fields=rows[0].Split(',',StringSplitOptions.TrimEntries);
        if(fields.Length!=(fast?5:3)||!fields[0].Contains("5060 Ti",StringComparison.OrdinalIgnoreCase)||!long.TryParse(fields[1],CultureInfo.InvariantCulture,out long free)||!long.TryParse(fields[2],CultureInfo.InvariantCulture,out long load))
            throw new IOException("The verified 5060 Ti resource profile is unavailable.");
        if(fast&&!MediaIdle(fields[3],fields[4],project))throw new IOException("GPU video work is active or unavailable. Pause playback or wait for the encode to finish.");
        long ram=(long)((mem.Total-mem.Used)/1048576);
        if(glimmer&&startup){
            if(free<12800 || ram<7168 || load>=25)throw new IOException($"Glimmer needs 7 GiB of RAM, 12.5 GiB of VRAM and a quiet GPU. Free {ram:N0} / {free:N0} MiB, load {load}%.");
        }else if((fast?Qwen4BasaltPreset.MemoryBlock(ram,free,load,startup,project,adaptivePerformance):MemoryBlock(ram,free,load,startup)) is {} block)throw new IOException(block);
        freeVram?.Invoke(free);
        return ram;
    }
}
public sealed partial class MainWindow
{
    sealed record BeforeQwen(Conversation Chat,string Model,int Context,int Output,bool Thinking,bool AutoRoute, bool Basalt, Uri Origin, bool Compatible,bool Fast,bool Performance,int SessionContext);
    BeforeQwen? beforeQwen;
    CancellationTokenSource? qwenWatch;
    string? qwenBlock;
    bool Qwen4Fast => beforeQwen?.Fast==true;
    int QwenSessionContext => beforeQwen?.SessionContext??Qwen4Preset.Context;
    int QwenPreviewBytes => Qwen4BasaltPreset.PreviewBytes(QwenSessionContext);
    bool QwenBalanced=>Qwen4Fast&&QwenSessionContext==Qwen4BasaltPreset.EverydayContext;
    string QwenFastModelId => QwenBalanced?Qwen4BasaltPreset.EverydayId:QwenSessionContext==Qwen4BasaltPreset.LongContext?Qwen4BasaltPreset.LongId:beforeQwen?.Performance==true?Qwen4BasaltPreset.PerformanceId:Qwen4BasaltPreset.Id;
    void StopQwenSession()
    {
        if(beforeQwen is not {} saved)return;
        beforeQwen=null;
        ClearQwenExcerpts();
        qwenWatch?.Cancel();qwenWatch=null;qwenBlock=null;
        var lease=nativeServer?.Qwen4ModelLease;
        if(nativeServer!=null)nativeServer.Qwen4ModelLease=null;
        nativeServer?.Dispose();nativeServer=null;
        if(!closingWorkspace)VerifiedProjectModel.Keep(lease);
        else lease?.Dispose();
        var chat=saved.Chat;
        chat.Model=saved.Model;chat.ContextTokens=saved.Context;chat.OutputTokens=saved.Output;
        chat.Thinking=saved.Thinking;chat.AutoRoute=saved.AutoRoute;chat.PreferBasalt=saved.Basalt;
        ollama.UseOrigin(saved.Origin,saved.Compatible);loadedModel=null;
        connection.Text=saved.Origin.Authority;
        if(!closingWorkspace && ReferenceEquals(chat,current))UpdateContext(new(chat.LastContextUsed,saved.Context,chat.ContextUsageEstimated,chat.ContextNotesOnly));
        if(!closingWorkspace)store.Save(chat);
    }
    async Task MonitorQwen(CancellationToken ct,bool fast)
    {
        try {
            while(!ct.IsCancellationRequested)
            {
                await Task.Delay(3000,ct).ConfigureAwait(false);
                if(fast&&nativeServer?.IsRunning!=true)throw new IOException("The Basalt Fast process exited.");
                await Qwen4Preset.Check(false,ct,fast).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception e){
            Dispatcher.UIThread.Post(()=>{
                if(ct.IsCancellationRequested||beforeQwen==null)return;
                qwenBlock="Qwen4 stopped: "+e.Message;
                cancellation?.Cancel();
                if(!busy&&!sendingRequest){var reason=qwenBlock;StopQwenSession();SyncMainModelPicker();status.Text=reason;}
            });
        }
    }
    async Task SelectQwen4(bool fast=false,bool performance=false,int context=Qwen4Preset.Context)
    {
        if(beforeQwen!=null){SyncMainModelPicker();return;}
        if(busy||sendingRequest)return;
        if(current.Mode!="chat"||nativeServer!=null||basaltEngine!=null||ollama.Compatible||ollama.Http.BaseAddress!=OllamaClient.DefaultOrigin
            ||current.WriterModel!=null||pendingFiles.Count>0||pendingImages.Count>0||current.Messages.Any(m=>m.Images.Count>0||m.Files.Count>0))
        {
            status.Text="Qwen4 needs a plain text chat and no other inference engine. Use a fresh Chat if needed.";SyncMainModelPicker();return;
        }
        if(!(fast?Qwen4BasaltPreset.Available():Qwen4Preset.Available())){status.Text=fast?"The verified Basalt runtime or NVFP4 model is missing.":"The verified Qwen4 runtime or one of its two model files is missing.";SyncMainModelPicker();return;}
        SetBusy(true);
        var original=current;
        using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(fast?300:110));
        cancellation=ct;
        NativeLlama? started=null;
        FileStream? pack=null;
        try {
            status.Text=$"Checking headroom, then loading Qwen4 ({context:N0} tokens)…";
            bool adapt=fast&&performance&&context==Qwen4Preset.Context;
            bool compact=false;
            bool balanced=fast&&!performance&&context==Qwen4BasaltPreset.EverydayContext;
            int? cache=null;
            long initialFree=await Qwen4Preset.Check(true,ct.Token,fast,project:balanced,adaptivePerformance:adapt);
            if(fast){
                status.Text="Verifying the Qwen4 Basalt runtime and model checksum...";
                await Qwen4BasaltPreset.VerifyRuntime(ct.Token);
                pack=VerifiedProjectModel.Take(Qwen4BasaltPreset.Model);
                if(pack==null){
                pack=new FileStream(Qwen4BasaltPreset.Model,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,
                    FileOptions.Asynchronous|FileOptions.SequentialScan);
                var hash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(pack,ct.Token)).ToLowerInvariant();
                if(hash!=Qwen4BasaltPreset.ModelHash)throw new IOException("The NVFP4 model checksum does not match.");
                }else status.Text="Reusing the verified Qwen4 file…";
                var ram=await Qwen4Preset.Check(true,ct.Token,fast,project:balanced,adaptivePerformance:adapt);
                // Leave room for document parsing and other apps after model startup.
                compact=adapt&&Math.Min(initialFree,ram)<22*1024;
                if(balanced)cache=Math.Min(2,Qwen4BasaltPreset.ProjectCacheGiB(Math.Min(initialFree,ram)));
                status.Text=balanced?$"Starting Qwen4 Adaptive · {cache} GiB RAM cache…":"Starting the verified Basalt Fast session...";
            }
            using var loadWatch=CancellationTokenSource.CreateLinkedTokenSource(ct.Token);
            string? why=null;
            async Task WatchLoad(){
                try{while(!loadWatch.IsCancellationRequested){await Task.Delay(3000,loadWatch.Token);await Qwen4Preset.Check(false,loadWatch.Token,fast);}}
                catch(OperationCanceledException) when(loadWatch.IsCancellationRequested){}
                catch(Exception e){why=e.Message;ct.Cancel();}
            }
            var watching=WatchLoad();
            try{started=fast?await NativeLlama.StartQwen4Basalt(ct.Token,performance,context,projectCache:cache,compact:compact):await NativeLlama.Start(Qwen4Preset.Exe,Qwen4Preset.Model,Qwen4Preset.Context,Qwen4Preset.Layers,
                "f16",ct.Token,promptCacheMiB:0,qwen4:true);}
            catch(OperationCanceledException) when(why!=null){throw new IOException(why);}
            finally{loadWatch.Cancel();await watching;}
            ct.Token.ThrowIfCancellationRequested();
            if(closingWorkspace||!ReferenceEquals(current,original))return;
            beforeQwen=new(original,original.Model,original.ContextTokens,original.OutputTokens,original.Thinking,original.AutoRoute,original.PreferBasalt,ollama.Http.BaseAddress!,ollama.Compatible,fast,performance,context);
            ollama.UseOrigin(started.Origin,true);
            ollama.NativeStreaming=true;
            ollama.Http.DefaultRequestHeaders.Authorization=new("Bearer",started.SessionKey!);
            if(fast){started.Qwen4ModelLease=pack;pack=null;}
            nativeServer=started;started=null;
            if(!fast){
                original.Model=NativeLlama.Alias;original.ContextTokens=Qwen4Preset.Context;
                original.OutputTokens=Qwen4Preset.Output;original.Thinking=false;original.AutoRoute=false;original.PreferBasalt=false;
            }
            loadedModel=null;
            connection.Text=balanced?Qwen4BasaltPreset.EverydayLabel:context==Qwen4BasaltPreset.LongContext?"Qwen4 Long Context":performance?"Qwen4 Performance":fast?"Qwen4 Basalt":"Qwen4 local";
            qwenWatch=new CancellationTokenSource();_=MonitorQwen(qwenWatch.Token,fast);
            status.Text=balanced?$"Qwen4 Adaptive ready · {cache} GiB expert cache · 16K context. Drop files or ask a question.":fast?$"Qwen4 ready · {(performance?(compact?"7":"9"):"6")} GiB expert cache · {context:N0} tokens. Drop files and ask a question.":"Qwen4 ready. Drop files and ask a question.";
            if(fast)ShowQwenBudget(0,Math.Clamp(current.OutputTokens,32,balanced?4096:Qwen4Preset.Output));
            else UpdateContext(new(0,context,true));
        }catch(Exception e){if(!closingWorkspace)status.Text=e is OperationCanceledException?"Qwen4 startup cancelled, or a resource check did not respond.":e.Message;}
        finally{started?.Dispose();pack?.Dispose();if(ReferenceEquals(cancellation,ct))cancellation=null;if(!closingWorkspace){SetBusy(false);SyncMainModelPicker();}}
    }
    void FinishQwenRequest()
    {
        if(qwenBlock is not {} reason)return;
        StopQwenSession();status.Text=reason;
    }
}
