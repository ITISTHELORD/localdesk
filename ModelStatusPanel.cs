using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace LocalDesk;

internal sealed record ModelStatusSnapshot(string Requested,string Loaded,string Readiness,string Pin,string Last)
{
    internal static string LastReply(ChatMessage? m)
    {
        if(m?.Generation is not {} rate||m.RunModel is null||!double.IsFinite(rate.TokensPerSecond)||rate.TokensPerSecond<=0)return "No measured reply in this chat.";
        return $"{m.RunModel} — {rate.TokensPerSecond:F1} tok/s ({(rate.Estimated||rate.TokenCountEstimated||!rate.Finished?"estimate":"reported")}). Not a matched comparison.";
    }
    internal static string LocalOllamaStatus(IReadOnlyList<ResidentMemory>? resident)
        =>resident==null?"Ollama residence unverified":resident.Count==0?"Ollama: no model resident":
            "Ollama: "+string.Join(", ",resident.Take(6).Select(r=>r.Name+(r.Context is int n?$" ({n:N0} context)":"")))+(resident.Count>6?" and more":"");
    internal static void Check()
    {
        var unknown=LocalOllamaStatus(null);
        var idle=LocalOllamaStatus([]);
        var resident=LocalOllamaStatus([new("fixture:q4",10,8,8192)]);
        if(unknown==idle||!resident.Contains("fixture:q4")||!idle.Contains("no model"))throw new IOException("Model status identity fixture.");
        var msg=new ChatMessage{RunModel="fixture:q4",Generation=new(31,40,true,true)};
        if(!LastReply(msg).Contains("estimate"))throw new IOException("Estimated speed mislabeled.");
        msg.Generation=new(30,60,false,true);
        if(!LastReply(msg).Contains("reported"))throw new IOException("Reported speed mislabeled.");
        BasaltMatchedComparison.Check();
    }
}

internal sealed record BasaltMatchedSample(string Label,int Tokens,double FirstSeconds,double WallSeconds,double? DecodeTokPerSec,string Finish,string ResponseHash)
{
    internal string Summary=>$"{Label}: {(DecodeTokPerSec is double v?$"{v:F1} tok/s":"decode timing unavailable")}, {Tokens} reported tokens, first text {FirstSeconds:F2}s, wall {WallSeconds:F2}s, {Finish}";
}
internal sealed record BasaltMatchedArm(int DraftWindow,double LoadSeconds,long FreeRamBeforeMiB,long FreeGpuBeforeMiB,BasaltMatchedSample[] Samples);
internal sealed record BasaltMatchedReport(int Version,DateTime Utc,string ModelDigest,int Context,int ExpertCap,BasaltMatchedArm[] Arms)
{
    internal string Summary()
    {
        if(Arms.Length!=2||Arms[0].Samples.Length!=2||Arms[1].Samples.Length!=2)return "Incomplete comparison; no speed ranking.";
        var same=Arms[0].Samples.Zip(Arms[1].Samples).All(p=>p.First.Finish=="stop"&&p.Second.Finish=="stop"&&p.First.Tokens==p.Second.Tokens&&p.First.ResponseHash==p.Second.ResponseHash);
        var text=string.Join("\n\n",Arms.Select(a=>$"Drafting {(a.DraftWindow==0?"off":"on (window 6)")} — load {a.LoadSeconds:F2}s, starting RAM {a.FreeRamBeforeMiB:N0} MiB, VRAM {a.FreeGpuBeforeMiB:N0} MiB\n"+string.Join("\n",a.Samples.Select(s=>s.Summary))));
        return $"{Utc.ToLocalTime():g} · Same 8K model, expert cap and two synthetic prompts. Drafting was the only setting changed.\n\n{text}\n\n"+
            (same?"Both modes returned identical text and token counts on these samples. Rates are per sample, not a general speed ranking.":"The outputs or lengths differed. Do not treat the rates as a like-for-like speed gain.");
    }
}
internal static class BasaltMatchedComparison
{
    internal const int Version=1;
    internal static string[] Workload=[
        "Write one paragraph of about 110 words for a curious adult, explaining how the Moon's gravity helps produce ocean tides. No title. No lists.",
        "Write one paragraph of about 110 words for a curious adult, explaining why a bicycle is easier to balance while moving. No title. No lists."
    ];
    internal static string Folder(string root)=>Path.Combine(root,"model-performance");
    internal static BasaltMatchedReport? ReadLatest(string root)
    {
        try{
            var folder=Folder(root);if(!Directory.Exists(folder))return null;
            var latest=new DirectoryInfo(folder).EnumerateFiles("basalt-matched-*.json").OrderByDescending(f=>f.Name,StringComparer.Ordinal).FirstOrDefault();
            if(latest==null||latest.Length>32768||(latest.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            var r=JsonSerializer.Deserialize<BasaltMatchedReport>(File.ReadAllText(latest.FullName));
            return r is {Version:Version,Context:8192,ExpertCap:1600,Arms.Length:2}&&r.ModelDigest==BasaltEngine.WorkflowDigest&&
                r.Arms[0].DraftWindow==0&&r.Arms[1].DraftWindow==6&&r.Arms.All(a=>a.Samples.Length==Workload.Length)?r:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException){return null;}
    }
    static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static BasaltMatchedSample Sample(string label,BasaltResult r,GenerationSpeed? speed=null)=>new(label,r.Tokens,r.First,r.Wall,
        speed is {Finished:true,Estimated:false,TokenCountEstimated:false,TokensPerSecond:>0}&&speed.Tokens==r.Tokens&&double.IsFinite(speed.TokensPerSecond)?speed.TokensPerSecond:r.Tokens>0&&r.Decode is double seconds&&seconds>0&&double.IsFinite(seconds)?r.Tokens/seconds:null,r.Finish,Hash(r.Text));
    static string? KnownBlocker()
    {
        foreach(string name in new[]{"basalt","llama-server","obs64","Veyra","frame","mf_capture","mf_capture_color","ffmpeg","ComfyUI"}){
            var processes=Process.GetProcessesByName(name);
            foreach(var p in processes)p.Dispose();
            if(processes.Length!=0)return name;
        }
        return null;
    }
    static async Task RequireEncodingIdle(CancellationToken ct)
    {
        var encoders=Process.GetProcessesByName("HandBrake");
        try{
            if(encoders.Length==0)return;
            var before=encoders.ToDictionary(p=>p.Id,p=>p.TotalProcessorTime);
            var sw=Stopwatch.StartNew();
            await Task.Delay(750,ct);
            foreach(var p in encoders){
                p.Refresh();
                if(!p.HasExited&&(p.TotalProcessorTime-before[p.Id]).TotalMilliseconds>sw.Elapsed.TotalMilliseconds*0.15)
                    throw new IOException("HandBrake is encoding. Wait before comparing performance.");
            }
        }finally{foreach(var p in encoders)p.Dispose();}
    }
    static async Task<(long ram,long gpu)> Available(OllamaClient client,CancellationToken ct)
    {
        if(KnownBlocker() is {} other)throw new IOException($"Another workload ({other}) is running. Nothing was stopped.");
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true||await ResourceReader.Residents(client.Http,ct) is not {Count:0})
            throw new IOException("Unload existing models yourself before comparing. LocalDesk will not stop them.");
        await RequireEncodingIdle(ct);
        var ram=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
        var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
        long free=(long)((ram.Total-ram.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
        if(free<BasaltEngine.ComparisonRamMiB||!BasaltMemoryPolicy.Fits(BasaltPolicy.CpuOffload,8192,free,vram))
            throw new IOException("Comparison requires at least 18 GiB of free RAM and the opt-in profile's memory guard. "+BasaltMemoryPolicy.Describe(BasaltPolicy.CpuOffload,8192,free,vram));
        return (free,vram);
    }
    internal static async Task<BasaltMatchedReport> Run(string root,OllamaClient client,string data,Action<string> progress,CancellationToken ct)
    {
        // OS closes the handle on exit; a leftover empty file does not leave a stale GPU lock.
        var leasePath=Path.Combine(Path.GetTempPath(),"LocalDesk-model-performance.gpu");
        using var lease=new FileStream(leasePath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var arms=new List<BasaltMatchedArm>();
        for(int i=0;i<2;i++){
            int drafts=i==0?0:6;
            var headroom=await Available(client,ct);
            progress($"Loading isolated {(drafts==0?"drafting-off":"drafting-on")} session…");
            using(var engine=await BasaltEngine.Start(root,8192,ct,progress,profile:BasaltPolicy.CpuOffload,comparisonDrafts:drafts)){
                if(ResourceReader.Ram() is not {} ram||ram.Total-ram.Used<Math.Max(4096UL*1048576UL,BasaltMemoryPolicy.ReserveBytes))
                    throw new IOException("Running RAM reserve not met; test engine released.");
                var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault();
                if(gpu==null||gpu.TotalMiB-gpu.UsedMiB<1536)throw new IOException("Running GPU reserve not confirmed; test engine released.");
                var sampling=SamplingProfile.Preset("Deterministic");
                await engine.Chat([("user","Say READY.")],64,"none",sampling,_=>{},ct);
                var rows=new List<BasaltMatchedSample>();
                for(int j=0;j<Workload.Length;j++){
                    progress($"Drafting {(drafts==0?"off":"on")} — sample {j+1}/{Workload.Length}");
                    GenerationSpeed? last=null;
                    var answer=await engine.Chat([("user",Workload[j])],256,"none",sampling,_=>{},ct,report:r=>{if(r.Finished)last=r;});
                    rows.Add(Sample(j==0?"Tides":"Bicycle",answer,last));
                }
                arms.Add(new(drafts,engine.LoadSeconds,headroom.ram,headroom.gpu,rows.ToArray()));
            }
            if(i==0){
                for(int wait=0;wait<20&&KnownBlocker()=="basalt";wait++)await Task.Delay(250,ct);
            }
        }
        var result=new BasaltMatchedReport(Version,DateTime.UtcNow,BasaltEngine.WorkflowDigest,8192,1600,arms.ToArray());
        var path=Folder(data);Directory.CreateDirectory(path);
        var final=Path.Combine(path,"basalt-matched-"+result.Utc.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")+".json");
        var tmp=final+".tmp";
        try{await File.WriteAllTextAsync(tmp,JsonSerializer.Serialize(result),ct);File.Move(tmp,final);}finally{if(File.Exists(tmp))File.Delete(tmp);}
        return result;
    }
    internal static void Check()
    {
        var a=BasaltEngine.Config(@"C:\example",8192,18080,BasaltPolicy.CpuOffload);
        var b=BasaltEngine.Config(@"C:\example",8192,18080,BasaltPolicy.CpuOffload,comparisonDrafts:0);
        var c=BasaltEngine.Config(@"C:\example",8192,18080,BasaltPolicy.CpuOffload,comparisonDrafts:6);
        if(!System.Text.Json.Nodes.JsonNode.DeepEquals(a,b)||c["engine"]?["spec"]?.GetValue<int>()!=6)throw new IOException("Comparison changed the existing preset.");
        c["engine"]!["spec"]=0;
        if(!System.Text.Json.Nodes.JsonNode.DeepEquals(a,c))throw new IOException("Matched comparison changed more than drafting.");
        var sample=Sample("text",new("same","stop",24,0.2,1.3,0.2,0.6));
        var absent=Sample("text",new("same","stop",24,0.2,1.3,null,null));
        if(sample.DecodeTokPerSec!=40||absent.DecodeTokPerSec is not null||sample.ResponseHash!=absent.ResponseHash)throw new IOException("Comparison metric fixture.");
        var d=new BasaltMatchedReport(Version,DateTime.UtcNow,BasaltEngine.WorkflowDigest,8192,1600,[new(0,6,18000,13000,[sample,sample]),new(6,7,18000,13000,[absent,absent])]);
        if(!d.Summary().Contains("identical text")||!d.Summary().Contains("timing unavailable")||(d with{Arms=[d.Arms[0]]}).Summary().Contains("identical text"))
            throw new IOException("Comparison summary fixture.");
    }
}

public sealed partial class MainWindow
{
    async Task<ModelStatusSnapshot> ReadModelStatus(CancellationToken ct)
    {
        string requested=current.PreferBasalt?"Basalt / Inkling 2 Mini":current.Model;
        string loaded;
        if(basaltEngine is {} basalt&&basalt.Running){
            bool ready=await basalt.RefreshHealth(ct);
            loaded=ready?$"Basalt / {basalt.Model} · {basalt.ResourceProfile} · {basalt.Context:N0} context":"Basalt process running; model readiness not confirmed.";
        }
        else if(nativeServer!=null){
            try{
                if(ollama.Http.BaseAddress!=nativeServer.Origin)throw new IOException("Unexpected native origin.");
                using var health=await ollama.Http.GetAsync("/health",ct);
                loaded=Qwen4Fast?(health.IsSuccessStatusCode?"Qwen4 Basalt Fast API responding; the first request can still load weights.":"Qwen4 Basalt Fast readiness not confirmed."):health.IsSuccessStatusCode?"Native llama.cpp session healthy · "+NativeLlama.Alias:"Native llama.cpp readiness not confirmed.";
            }catch(HttpRequestException){loaded="Native llama.cpp readiness not confirmed.";}
        }
        else if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)loaded="Configured API; model residency is not independently verified.";
        else loaded=ModelStatusSnapshot.LocalOllamaStatus(await ResourceReader.Residents(ollama.Http,ct));
        var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault();
        long free=ram is {} m?(long)((m.Total-m.Used)/1048576):0,vram=gpu!=null?gpu.TotalMiB-gpu.UsedMiB:0;
        string readiness=ram==null||gpu==null?"RAM or GPU readings unavailable. Basalt launch remains guarded.":$"Free: {free:N0} MiB RAM · {vram:N0} MiB VRAM.";
        if(current.PreferBasalt){
            string root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
            if(!BasaltStageProvider.Installed(root))readiness+=" Basalt runtime or full model pack is missing.";
            else if(ram!=null&&gpu!=null){
                int context=BasaltPolicy.SessionContext(basaltResourceProfile,current.BasaltContext);
                string policy=BasaltPolicy.StartupProfile(basaltResourceProfile,free,vram,context);
                readiness+=" "+BasaltMemoryPolicy.Describe(policy,context,free,vram);
            }
        }
        string pinned=current.PreferBasalt?"Basalt selected explicitly.":current.AutoRoute?"Automatic model selection is enabled.":"Model explicitly selected for this chat.";
        return new(requested,loaded,readiness,pinned,ModelStatusSnapshot.LastReply(current.Messages.LastOrDefault(m=>m.Role=="assistant")));
    }
    Task ShowModelStatusPanel()=>ShowModelStatusPanel(false);
    async Task ShowModelStatusPanel(bool isolatedFixture)
    {
        if(busy||sendingRequest)return;
        var dialog=UtilityWindow("Model and performance",800,600);
        var note=EvidenceText("Requested model, active local backend and measured readiness are separate. A model setting does not prove weights are loaded.");
        var state=EvidenceText("");var result=EvidenceText("");var progress=EvidenceText("");
        var refresh=Button("Refresh model status",null);var load=Button("Load requested model",null);var release=Button("Unload model",null);var pin=Button("Pin requested model for this chat",null);
        var compare=Button("Run matched Basalt comparison",null);var cancel=Button("Cancel comparison",null);
        using var life=new CancellationTokenSource();
        CancellationTokenSource? active=null;bool reading=false;
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var b in new[]{refresh,load,release,pin,compare,cancel}){b.Margin=new Thickness(0,0,6,5);actions.Children.Add(b);}
        void Enable(){
            bool clear=active==null&&!reading&&!busy&&!sendingRequest&&!isolatedFixture;
            refresh.IsEnabled=clear;load.IsEnabled=clear;compare.IsEnabled=clear;
            pin.IsEnabled=clear&&current.AutoRoute&&!current.PreferBasalt;
            release.IsEnabled=clear&&CanUnload;
            cancel.IsEnabled=active!=null;
        }
        async Task Read(){
            if(reading||life.IsCancellationRequested)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);timeout.CancelAfter(TimeSpan.FromSeconds(6));
            reading=true;Enable();
            try{
                var s=await ReadModelStatus(timeout.Token);
                state.Text=$"Requested: {s.Requested}\nLoaded: {s.Loaded}\n{s.Pin}\n{s.Readiness}\nLast reply: {s.Last}";
                result.Text=BasaltMatchedComparison.ReadLatest(store.Root)?.Summary()??"No complete matched Basalt result saved.";
            }catch(Exception e) when(!life.IsCancellationRequested){state.Text="Model state could not be refreshed: "+AdaptiveIntelligence.ClipReason(e.Message);}
            finally{reading=false;Enable();}
        }
        refresh.Click+=async(_,_)=>await Read();
        pin.Click+=(_,_)=>{if(!pin.IsEnabled)return;current.AutoRoute=false;Save();RefreshInferenceOverview();_=Read();};
        load.Click+=async(_,_)=>{
            if(!load.IsEnabled||busy||sendingRequest)return;
            if(current.PreferBasalt){dialog.Close();await ShowBasalt();return;}
            if(basaltEngine!=null||nativeServer!=null){progress.Text="Release the current LocalDesk session before loading a different runtime.";return;}
            if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true){progress.Text="This panel only loads local runtimes.";return;}
            try{
                using var ct=CancellationTokenSource.CreateLinkedTokenSource(life.Token);ct.CancelAfter(TimeSpan.FromSeconds(5));
                var resident=await ResourceReader.Residents(ollama.Http,ct.Token);
                if(resident==null||resident.Any(r=>r.Name!=OllamaClient.RuntimeModel(current.Model))){progress.Text="Another model may be in use. This panel did not unload it.";return;}
                load.IsEnabled=false;await LoadModel();progress.Text=status.Text??"";await Read();
            }catch(Exception e){progress.Text=AdaptiveIntelligence.ClipReason(e.Message);Enable();}
        };
        release.Click+=async(_,_)=>{
            if(!release.IsEnabled)return;
            release.IsEnabled=false;
            progress.Text=await UnloadModel();
            if(!life.IsCancellationRequested)await Read();
        };
        compare.Click+=async(_,_)=>{
            if(!compare.IsEnabled||busy||sendingRequest)return;
            if(basaltEngine!=null||nativeServer!=null){progress.Text="Release the current LocalDesk session first. Nothing was stopped.";return;}
            string root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
            if(!BasaltStageProvider.Installed(root)){progress.Text="Basalt runtime and complete model pack are required first.";return;}
            var approve=UtilityWindow("Confirm matched Basalt comparison",580,310);
            approve.Content=new StackPanel{Spacing=8,Margin=new Thickness(18),Children={EvidenceText("Runs two sequential local 8K text sessions on two synthetic prompts (drafting off and window 6). No chat content, app closures, settings changes, or automatic model switches. Allow several minutes and leave the GPU idle. The result is not a general speed ranking."),Button("Start comparison",(_,_)=>approve.Close(true)),Button("Not now",(_,_)=>approve.Close(false))}};
            if(!await approve.ShowDialog<bool>(dialog)||!compare.IsEnabled)return;
            using var test=CancellationTokenSource.CreateLinkedTokenSource(life.Token);test.CancelAfter(TimeSpan.FromMinutes(8));active=test;SetBusy(true);Enable();
            try{
                var report=await BasaltMatchedComparison.Run(root,ollama,store.Root,s=>progress.Text=s,test.Token);
                result.Text=report.Summary();progress.Text="Both test engines were released. No performance settings were changed.";
            }catch(OperationCanceledException){progress.Text="Comparison stopped. Any previous complete report was kept.";}
            catch(Exception e){progress.Text="Comparison did not finish: "+AdaptiveIntelligence.ClipReason(e.Message)+" Previous results unchanged.";}
            finally{active=null;SetBusy(false);Enable();}
        };
        cancel.Click+=(_,_)=>active?.Cancel();
        dialog.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}else life.Cancel();};
        dialog.Opened+=async(_,_)=>{if(isolatedFixture){state.Text="Requested: fixture\nLoaded: none\nNo complete matched result.";Enable();}else await Read();};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(18),Spacing=8,Children={note,state,actions,progress,result,Button("Close",(_,_)=>dialog.Close())}}};
        await dialog.ShowDialog(this);
    }
    internal async Task CheckModelStatusPanel()
    {
        var open=ShowModelStatusPanel(true);
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        var panel=OwnedWindows.Single(w=>w.Title=="Model and performance");
        try{
            var children=((StackPanel)((ScrollViewer)panel.Content!).Content!).Children;
            var actions=children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
            if(actions.Length!=6||actions.Any(b=>b.IsEnabled)||!children.OfType<TextBlock>().Any(t=>t.Text?.Contains("Requested: fixture")==true))
                throw new IOException("Model panel's isolated UI did not expose its labels and safe actions.");
        }finally{panel.Close();await open;}
    }
}
