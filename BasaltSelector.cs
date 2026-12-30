using Avalonia.Controls;
namespace LocalDesk;
public sealed partial class MainWindow{
    const string BasaltPickerId="localdesk-backend-selector:basalt";
    string? basaltReadiness;
    LocalModel BasaltChoice(){
        string readiness;
        try{
            var root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
            readiness=basaltEngine?.Running==true&&basaltEngine.Ready?"loaded":
                !BasaltEngine.RuntimeReady(root)||BasaltEngine.Downloaded(root)!=BasaltEngine.PackBytes?"setup required":
                (basaltReadiness??"installed; load on demand")+(DateTime.UtcNow<basaltRetryAfter?" · automatic retry pending":"");
        }catch{readiness="setup required";}
        return new(BasaltPickerId,"Basalt / Inkling 2 Mini ("+(current.Mode=="agent"?"project tools; ":"")+readiness+")","Local text, folder analysis and bounded approval-controlled project edits. Native tool runs never silently switch models.");
    }
    async Task RefreshBasaltPickerReadiness(){
        if(busy||sendingRequest||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)return;
        var chat=current;
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var gpu=(await ResourceReader.Gpus(timeout.Token)).FirstOrDefault();var ram=ResourceReader.Ram();
            if(current!=chat)return;
            if(gpu==null||ram is not {} m)basaltReadiness="telemetry unavailable";
            else{
                long available=(long)((m.Total-m.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
                int context=BasaltPolicy.SessionContext(basaltResourceProfile,chat.BasaltContext);
                string policy=BasaltPolicy.StartupProfile(basaltResourceProfile,available,vram,context);
                var need=BasaltMemoryPolicy.Required(policy,context,vram);
                basaltReadiness=BasaltMemoryPolicy.Shortfall(need.Ram-available,need.Gpu-vram);
            }
        }catch(OperationCanceledException){if(current!=chat)return;basaltReadiness="telemetry unavailable";}
        catch(Exception){if(current!=chat)return;basaltReadiness="telemetry unavailable";}
        if(!busy&&!sendingRequest)SyncMainModelPicker();
    }
    void SyncMainModelPicker(){
        bool wasChanging=changing;changing=true;
        try{
            var choices=availableModels.Where(m=>m.Id!=BasaltPickerId).ToList();
            if(!choices.Any(m=>m.Id==current.Model))choices.Add(LocalModel.FromTag(current.Model));
            if(!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true )choices.Insert(0,BasaltChoice());
            if(beforeQwen is {Fast:false}){
                choices.RemoveAll(m=>m.Id==NativeLlama.Alias);
                choices.Insert(0,new(NativeLlama.Alias,Qwen4Preset.Label,"Loaded for this chat. Select another model to release it."));
            }else if(current.Mode!="agent"&&Qwen4Preset.Available()&&(!ollama.Compatible||Qwen4Fast)){
                choices.Insert(0,new(Qwen4Preset.Id,Qwen4Preset.Label,"GGUF fallback. Loads on selection in a text chat."));
            }
            if(current.Mode=="agent"&&!current.FromPhone&&(current.QwenProject&&current.NanoProject||NanoSession.Available()&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true))
                choices.Insert(0,new(NanoSession.Id,"Mistral 5 Nano · Basalt project","16K context. GPU required. Loads on send. Large requests can take several minutes."));
            if(current.Mode=="agent"&&!current.FromPhone&&(current.GlimmerProject&&current.OraProject||GlimmerSession.Available()&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true))
                choices.Insert(0,new(GlimmerSession.Id,"Glimmer Ora · llama.cpp · 64K","Ora 3.1 bpw. Optional DFlash, local tools and working copies."));
            if(current.Mode=="agent"&&!current.FromPhone&&(current.GlimmerProject&&!current.OraProject||GlimmerBasalt24.Available()&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true))
                choices.Insert(0,new(GlimmerBasalt24.Id,"Glimmer STQ · Basalt · 64K","Basalt 0.12 · optional DFlash 2. Local tools and working copies."));
            if(current.Mode=="agent" && (current.QwenProject||Qwen4BasaltPreset.Available()&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true))
                choices.Insert(0,new(QwenProjectSession.Id,"Qwen4 35B · Basalt · 16K","16K context. High reasoning with a per-step budget. Starts on send. No shell or network tools."));
            if(current.Mode!="agent"&&Qwen4BasaltPreset.Available()&&(!ollama.Compatible||beforeQwen!=null)){
                choices.Insert(0,new(Qwen4BasaltPreset.Id,Qwen4BasaltPreset.Label,"6 GiB expert cache · 4K context · local files."));
                if(File.Exists(Qwen4BasaltPreset.ExpertProfile)){
                    choices.Insert(0,new(Qwen4BasaltPreset.LongId,Qwen4BasaltPreset.LongLabel,$"{Qwen4BasaltPreset.LongContext:N0}-token window for long pastes and files · 9 GiB expert cache."));
                    choices.Insert(0,new(Qwen4BasaltPreset.PerformanceId,Qwen4BasaltPreset.PerformanceLabel,"7 or 9 GiB host expert cache · 4K context · tested on the RTX 5060 Ti 16 GB."));
                }
                if(current.Mode=="chat"&&!current.FromPhone)
                    choices.Insert(0,new(Qwen4BasaltPreset.EverydayId,Qwen4BasaltPreset.EverydayLabel,
                        "Local general chat and files. Scales reasoning to the task. Needs 13 GiB free RAM and 12 GiB free VRAM."));
            }
            if(qwen4BudgetButton!=null)qwen4BudgetButton.IsVisible=Qwen4Fast;
            model.ItemsSource=choices;
            model.SelectedItem=choices.FirstOrDefault(m=>m.Id==(current.QwenProject&&current.Mode=="agent"?ProjectEngine.ModelId(current):Qwen4Fast?QwenFastModelId:current.PreferBasalt?BasaltPickerId:current.Model))??choices.First(m=>m.Id==current.Model);
            ToolTip.SetTip(model,(model.SelectedItem as LocalModel)?.Note);
        }finally{changing=wasChanging;}
    }
    async Task SelectBasaltFromPicker(){
        if(busy||sendingRequest)return;
        if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true||nativeServer!=null||((pendingImages.Count>0||pendingFiles.Count>0)&&!BasaltAttachment.Accepts("",pendingFiles,pendingImages)&&!(pendingImages.Count==0&&pendingFiles.Count==1&&AttachmentAudit.Supported(pendingFiles[0])))){
            status.Text="Basalt supports local text, one PNG/JPEG, one supported document, and folder/manifest reviews. Other attachments or native servers are unsupported.";SyncMainModelPicker();return;
        }
        try{
            var root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
            if(!BasaltEngine.RuntimeReady(root)||BasaltEngine.Downloaded(root)!=BasaltEngine.PackBytes){status.Text="Basalt setup incomplete. Open Basalt settings from Ctrl+K.";SyncMainModelPicker();return;}
            current.QwenProject=false;current.PreferBasalt=true;current.BasaltRoot=root;current.BasaltContext=Math.Clamp(current.BasaltContext,8192,65536);current.AutoRoute=false;
            RestoreBackendChoice(current);Save();SyncMainModelPicker();RefreshInferenceOverview();
            try{
                using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct.Token)).FirstOrDefault();
                if(ram is {} m&&gpu!=null){
                    long free=(long)((m.Total-m.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
                    var ctx=BasaltPolicy.SessionContext(basaltResourceProfile,basaltContext);
                    string policy=BasaltPolicy.StartupProfile(basaltResourceProfile,free,vram,ctx);
                    var need=BasaltMemoryPolicy.Required(policy,ctx,vram);basaltReadiness=BasaltMemoryPolicy.Shortfall(need.Ram-free,need.Gpu-vram);
                    SyncMainModelPicker();
                    status.Text=basaltEngine?.Running==true?"Basalt selected; model loaded.":BasaltMemoryPolicy.Describe(policy,ctx,free,vram)+(basaltResourceProfile=="Automatic"?" Automatic text fallback available; project tool runs stop safely without fallback.":" Manual policy; no automatic fallback.");
                }else {basaltReadiness="telemetry unavailable";SyncMainModelPicker();status.Text="Basalt selected; telemetry unavailable. Startup remains guarded.";}
            }catch{status.Text="Basalt selected; memory readiness will be checked before generation.";}
        }catch(Exception e){status.Text=e.Message;SyncMainModelPicker();}
    }
}