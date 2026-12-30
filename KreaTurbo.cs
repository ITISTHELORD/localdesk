using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;

namespace LocalDesk;
internal static class KreaTurbo {
    internal static readonly string Root=LocalAssets.Location("COMFY_HOME","ComfyUI");
    const string Weights="krea2_turbo_nvfp4.safetensors", Encoder="qwen3vl_4b_fp8_scaled.safetensors", Vae="qwen_image_vae.safetensors";
    internal static string Output=>Path.Combine(Root,"output","LocalDesk");
    internal static string Python=>Path.Combine(Root,".venv","Scripts","python.exe");
    internal static bool Installed=>File.Exists(Python)&&File.Exists(Path.Combine(Root,"main.py"))&&
        File.Exists(Path.Combine(Root,"models","diffusion_models",Weights))&&File.Exists(Path.Combine(Root,"models","text_encoders",Encoder))&&
        File.Exists(Path.Combine(Root,"models","vae",Vae));

    internal static JsonObject Create(string text,int width,int height,long seed){
        if(string.IsNullOrWhiteSpace(text)||text.Length>16000)throw new IOException("Enter an image prompt of up to 16,000 characters.");
        if(width<256||height<256||width>1536||height>1536||width%16!=0||height%16!=0||seed<0)
            throw new IOException("Choose multiples of 16 between 256 and 1536.");
        JsonArray Edge(string n)=>new(JsonValue.Create(n),JsonValue.Create(0));
        JsonObject Node(string type,object inputs)=>new(){["class_type"]=type,["inputs"]=System.Text.Json.JsonSerializer.SerializeToNode(inputs)};
        return new JsonObject{
            ["3"]=Node("KSampler",new{seed,steps=8,cfg=1,sampler_name="euler",scheduler="simple",denoise=1,model=Edge("10"),positive=Edge("6"),negative=Edge("13"),latent_image=Edge("5")}),
            ["5"]=Node("EmptyLatentImage",new{width,height,batch_size=1}),
            ["6"]=Node("CLIPTextEncode",new{text,clip=Edge("11")}),
            ["8"]=Node("VAEDecode",new{samples=Edge("3"),vae=Edge("12")}),
            ["10"]=Node("UNETLoader",new{unet_name=Weights,weight_dtype="default"}),
            ["11"]=Node("CLIPLoader",new{clip_name=Encoder,type="krea2",device="default"}),
            ["12"]=Node("VAELoader",new{vae_name=Vae}),
            ["13"]=Node("ConditioningZeroOut",new{conditioning=Edge("6")}),
            ["29"]=Node("SaveImage",new{images=Edge("8"),filename_prefix="LocalDesk/Krea2Turbo"})
        };
    }

    internal static async Task<Process?> EnsureServer(ComfyWorkspaceClient api,CancellationToken ct,Action<int> status){
        foreach(var name in new[]{"basalt","llama-server","veyra_qml_ui"}){
            var procs=Process.GetProcessesByName(name);
            foreach(var p in procs)p.Dispose();
            if(procs.Length!=0)throw new IOException("Free the GPU before generating an image. "+name+" is running.");
        }
        try{await api.Get("system_stats",ct);return null;}
        catch(HttpRequestException e)when(e.HttpRequestError==HttpRequestError.ConnectionError){}
        if(!Installed)throw new IOException("Check the Krea 2 model files and ComfyUI installation on D:.");
        var psi=new ProcessStartInfo(Python){WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=true};
        foreach(var x in new[]{"main.py","--listen","127.0.0.1","--port","8288","--offline","--disable-auto-launch","--disable-all-custom-nodes","--cache-none"})psi.ArgumentList.Add(x);
        foreach(var x in new[]{"HF_HUB_OFFLINE","TRANSFORMERS_OFFLINE","HF_HUB_DISABLE_TELEMETRY","PYTHONNOUSERSITE"})psi.Environment[x]="1";
        psi.Environment.Remove("PYTHONPATH");psi.Environment.Remove("PYTHONHOME");
        var launch=Process.Start(psi)??throw new IOException("Could not start ComfyUI.");
        try{
            for(int i=0;i<240&&!launch.HasExited;i++){
                if(i%4==0)status(i*3/4);
                await Task.Delay(750,ct);
                try{await api.Get("system_stats",ct);return launch;}
                catch(HttpRequestException e)when(e.HttpRequestError==HttpRequestError.ConnectionError){}
            }
            throw new IOException("ComfyUI did not start. Check the local installation and port 8288.");
        }catch{if(!launch.HasExited)launch.Kill(true);launch.Dispose();throw;}
    }

    // Only the private server launched for this window is eligible for shutdown.
    internal static async Task CloseIfIdle(Process worker){
        using(worker)using(var api=new ComfyWorkspaceClient()){
            try{
                if(worker.HasExited)return;
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var q=await api.Get("queue",limit.Token);
                if(q["queue_running"] is JsonArray{Count:0}&&q["queue_pending"] is JsonArray{Count:0}&&!worker.HasExited)
                    worker.Kill(entireProcessTree:true);
            }catch(Exception e)when(e is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
    }
}
