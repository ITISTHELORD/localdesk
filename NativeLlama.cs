using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace LocalDesk;

internal sealed partial class NativeLlama : IDisposable
{
    internal const string Alias = "llama-local";
    internal string DisplayModel {get;private set;}="Native model";
    internal string ProcessMemoryLabel {get{process.Refresh();return $"Runner RAM {process.WorkingSet64/1073741824d:F2} GiB · model VRAM unreported";}}
    readonly Process process;
    readonly Queue<string> log = new();
    public Uri Origin { get; }
    internal string? SessionKey {get; private set;}
    NativeLlama(Process process,Uri origin) { this.process=process; Origin=origin; }
    internal static string? ResolveOllamaModel(string root,string tag)
    {
        if(!Regex.IsMatch(tag,@"^[a-zA-Z0-9._-]+:[a-zA-Z0-9._-]+$"))return null;
        var parts=tag.Split(':');
        var manifest=Path.Combine(root,"manifests","registry.ollama.ai","library",parts[0],parts[1]);
        if(!File.Exists(manifest))return null;
        var layers=JsonNode.Parse(File.ReadAllText(manifest))?["layers"]?.AsArray();
        var digest=layers?.FirstOrDefault(n=>n?["mediaType"]?.ToString()=="application/vnd.ollama.image.model")?["digest"]?.ToString();
        if(digest==null||!Regex.IsMatch(digest,@"^sha256:[0-9a-f]{64}$"))return null;
        var blob=Path.Combine(root,"blobs",digest.Replace(':','-'));
        return File.Exists(blob)?blob:null;
    }
    internal static bool IsGguf(string path)
    {
        using var s=File.OpenRead(path);
        Span<byte> header=stackalloc byte[4];
        return s.Read(header)==4&&header.SequenceEqual("GGUF"u8);
    }
    internal static ProcessStartInfo StartInfo(string exe,string model,int context,int layers,string cache,int port,string speculative="none",int promptCacheMiB=2048)
    {
        if(!Path.GetFileName(exe).Equals("llama-server.exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(exe))
            throw new IOException("Choose a trusted llama-server.exe.");
        if(!IsGguf(model))throw new IOException("Choose a valid GGUF model.");
        if(context is <4096 or >262144||layers is <0 or >999||cache is not ("f16" or "q8_0"))throw new ArgumentException("Invalid inference profile.");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var arg in new[]{"--model",model,"--alias",Alias,"--host","127.0.0.1","--port",port.ToString(),"--ctx-size",context.ToString(),"--n-gpu-layers",layers.ToString(),"--parallel","1","--cache-type-k",cache,"--cache-type-v",cache})start.ArgumentList.Add(arg);
        if(cache=="q8_0"){start.ArgumentList.Add("--flash-attn");start.ArgumentList.Add("on");}
        if(promptCacheMiB is <0 or >8192)throw new ArgumentException("Invalid prompt cache budget.");
        start.ArgumentList.Add(promptCacheMiB==0?"--no-cache-prompt":"--cache-prompt");start.ArgumentList.Add("--cache-ram");start.ArgumentList.Add(promptCacheMiB.ToString());
        if(speculative is not ("none" or "ngram-simple"))throw new ArgumentException("Unsupported speculative mode.");
        if(speculative!="none"){start.ArgumentList.Add("--spec-type");start.ArgumentList.Add(speculative);}
        return start;
    }
    internal static async Task<NativeLlama> Start(string exe,string model,int context,int layers,string cache,CancellationToken ct,string speculative="none",int promptCacheMiB=2048,bool qwen4=false)
    {
        var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        var origin=new Uri("http://127.0.0.1:"+port);
        var info=StartInfo(exe,model,context,layers,cache,port,speculative,promptCacheMiB);
        string? key=null;
        if(qwen4){
            key=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
            foreach(var arg in new[]{"--api-key",key,"--fit","off","--load-mode","mmap","--lazy-mode","on",
                "--batch-size","64","--ubatch-size","64","--jinja","--reasoning-budget","0",
                "--chat-template-kwargs","{\"reasoning_effort\":\"off\"}"})info.ArgumentList.Add(arg);
        }
        var proc=Process.Start(info)??throw new IOException("llama-server failed to start.");
        var server=new NativeLlama(proc,origin){SessionKey=key,DisplayModel=Path.GetFileNameWithoutExtension(model)};
        proc.OutputDataReceived+=(_,e)=>server.Record(e.Data);proc.ErrorDataReceived+=(_,e)=>server.Record(e.Data);
        proc.BeginOutputReadLine();proc.BeginErrorReadLine();
        try
        {
            using var http=OllamaClient.Connection(origin);
            if(key!=null)http.DefaultRequestHeaders.Authorization=new("Bearer",key);
            while(!ct.IsCancellationRequested)
            {
                if(proc.HasExited)throw new IOException("llama-server exited: "+server.LastLog());
                try
                {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    if(qwen4){var health=JsonNode.Parse(await http.GetStringAsync("/health",timeout.Token));if(health?["status"]?.ToString()!="ok"){await Task.Delay(400,ct);continue;}}
                    var body=JsonNode.Parse(await http.GetStringAsync("/v1/models",timeout.Token));
                    if(body?["data"]?.AsArray().Any(n=>n?["id"]?.ToString()==Alias)==true)return server;
                }
                catch(Exception e) when(e is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException && !ct.IsCancellationRequested) { }
                await Task.Delay(600,ct);
            }
            ct.ThrowIfCancellationRequested();throw new IOException("Server did not start.");
        }
        catch {server.Dispose();throw;}
    }
    void Record(string? text){if(text==null)return;lock(log){log.Enqueue(text);while(log.Count>12)log.Dequeue();}}
    string LastLog(){lock(log)return string.Join("\n",log);}
    internal Task StopForUnload(CancellationToken ct) => ModelUnload.StopOwned(process,ct);
    public void Dispose(){try{if(!process.HasExited){process.Kill(entireProcessTree:true);process.WaitForExit(3000);}}catch(InvalidOperationException){}finally{qwen4Job?.Dispose();Qwen4ModelLease?.Dispose();process.Dispose();if(qwen4Directory!=null)TryDeleteQwen4Directory(qwen4Directory);}}
    internal FileStream? Qwen4ModelLease {get;set;}
    internal static async Task LiveCheck(string root,string executable)
    {
        var model=ResolveOllamaModel(ModelStorage.CurrentFolder,LocalModel.Fast.Id)??throw new IOException("Local Qwen model not found.");
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var server=await Start(executable,model,4096,99,"f16",ct.Token);
        var client=new OllamaClient();client.UseOrigin(server.Origin,true);client.NativeStreaming=true;
        var output=new System.Text.StringBuilder();
        await client.Chat(new Conversation{Model=Alias,ContextTokens=4096,OutputTokens=256,Messages=[new ChatMessage{Text="Reply exactly with NATIVE_ENGINE_OK. Do not reason aloud. /no_think"}]},s=>output.Append(s),ct.Token);
        if(!output.ToString().Contains("NATIVE_ENGINE_OK"))throw new Exception("Native chat reply did not contain expected marker: "+output);
        File.WriteAllText(Path.Combine(root,"native-live-result.txt"),"Local GGUF streamed response verified: "+output);
    }
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"llama-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var gguf=Path.Combine(dir,"a file.gguf");File.WriteAllBytes(gguf,"GGUF"u8.ToArray());
        var exe=Path.Combine(dir,"llama-server.exe");File.WriteAllText(exe,"fixture");
        var info=StartInfo(exe,gguf,8192,99,"q8_0",18081);
        if(!info.ArgumentList.Contains(gguf)||!info.ArgumentList.Contains("127.0.0.1")||!info.ArgumentList.Contains("--flash-attn"))
            throw new Exception("Native engine argument check failed.");
        var spec=StartInfo(exe,gguf,8192,99,"f16",18081,"ngram-simple");
        if(!spec.ArgumentList.Contains("--cache-ram")||!spec.ArgumentList.Contains("2048")||!spec.ArgumentList.Contains("--cache-prompt")||!spec.ArgumentList.Contains("--spec-type")||!spec.ArgumentList.Contains("ngram-simple")||info.ArgumentList.Contains("--spec-type"))throw new Exception("Speculative argument validation failed.");
        if(ResolveOllamaModel(dir,"../escape:latest")!=null)throw new Exception("Invalid Ollama model path accepted.");
    }
}

public sealed partial class MainWindow
{
    NativeLlama? nativeServer;
    Uri? priorEngineOrigin;
    bool priorEngineCompatible;
    string? priorEngineModel;
    void StopNativeServer()
    {
        if(beforeQwen!=null){StopQwenSession();return;}
        if(nativeServer==null)return;
        nativeServer.Dispose();nativeServer=null;
        foreach(var chat in store.Chats.Where(c=>c.Model==NativeLlama.Alias))
        { chat.Model=priorEngineModel??LocalModel.Fast.Id;chat.AgentSession=null;chat.BridgeSummary="";chat.BridgeBoundary=""; }
    }
    async Task RestoreNativeConnection()
    {
        if(beforeQwen!=null){StopQwenSession();await RefreshModels();return;}
        StopNativeServer();
        ollama.UseOrigin(priorEngineOrigin??OllamaClient.DefaultOrigin,priorEngineCompatible);
        if(priorEngineModel!=null&&current.Model==priorEngineModel)ApplyProfile(current.Model);
        loadedModel=null;await RefreshModels();Save();
        status.Text="Restored previous model connection.";
    }
    async Task ShowNativeLlama()
    {
        if(busy||sendingRequest)return;
        if(nativeServer!=null){await RestoreNativeConnection();return;}
        if(basaltEngine!=null)StopBasalt();
        if(current.Mode!="chat"){status.Text="Switch to Chat mode before starting the native llama.cpp engine.";return;}
        var dialog=UtilityWindow("Native llama.cpp engine",740,630);
        var runtime=Path.Combine(PreviewAssets.Runtime,"llama");
        var defaultExe=Directory.Exists(runtime)?Directory.EnumerateFiles(runtime,"llama-server.exe",SearchOption.AllDirectories).FirstOrDefault():null;
        var executable=new TextBox{Text=defaultExe??"",PlaceholderText="Path to trusted llama-server.exe"};
        var modelPath=new TextBox{PlaceholderText="GGUF model or local Ollama model blob"};
        var tags=new ComboBox{ItemsSource=installedModels.Where(m=>!m.Id.StartsWith("localdesk-",StringComparison.OrdinalIgnoreCase)).ToList()};
        var ctx=new NumericUpDown{Minimum=4096,Maximum=262144,Increment=4096,Value=16384};
        var gpu=new NumericUpDown{Minimum=0,Maximum=999,Increment=1,Value=99};
        var cache=new ComboBox{ItemsSource=new[]{"f16","q8_0"},SelectedIndex=0};
        var promptCache=new NumericUpDown{Minimum=0,Maximum=8192,Increment=512,Value=2048};
        var speculation=new ComboBox{ItemsSource=new[]{"none","ngram-simple"},SelectedIndex=0};
        var note=EvidenceText("Text chat only. Launches a private loopback server and stops it when LocalDesk closes. Context and GPU layers are server settings. Ollama weights can be reused read-only; vision projectors and agent tools are not supported here.");
        async Task Browse(TextBox box,string title,FilePickerFileType filter)
        {
            var files=await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title=title,AllowMultiple=false,FileTypeFilter=[filter]});
            if(files.Count>0)box.Text=files[0].TryGetLocalPath();
        }
        var pickExe=Button("Browse executable",async(_,_)=>await Browse(executable,"Select llama-server.exe",new("Executable"){Patterns=["*.exe"]}));
        var pickModel=Button("Browse GGUF",async(_,_)=>await Browse(modelPath,"Select GGUF model",new("GGUF"){Patterns=["*.gguf"]}));
        var reuse=Button("Reuse selected Ollama model",(_,_)=>{
            try{if(tags.SelectedItem is LocalModel m&&NativeLlama.ResolveOllamaModel(ModelStorage.CurrentFolder,m.Id) is {} path){modelPath.Text=path;note.Text="Using existing model weights without copying them.";}else note.Text="No local GGUF blob found for that tag.";}
            catch(Exception e){note.Text=e.Message;}
        });
        var start=Button("Start and use llama.cpp",null);
        using var lifetime=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        start.Click+=async(_,_)=>{
            start.IsEnabled=false;note.Text="Starting local server and loading model…";
            using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);ct.CancelAfter(TimeSpan.FromMinutes(4));
            NativeLlama? launched=null;
            try
            {
                launched=await NativeLlama.Start(executable.Text?.Trim()??"",modelPath.Text?.Trim()??"",(int)(ctx.Value??16384),(int)(gpu.Value??99),cache.SelectedItem as string??"f16",ct.Token,speculation.SelectedItem as string??"none",(int)(promptCache.Value??2048));
                ct.Token.ThrowIfCancellationRequested();
                priorEngineOrigin=ollama.Http.BaseAddress;priorEngineCompatible=ollama.Compatible;priorEngineModel=current.Model;
                ollama.UseOrigin(launched.Origin,true);
                ollama.NativeStreaming=true;
                nativeServer=launched;launched=null;
                current.Model=NativeLlama.Alias;current.AutoRoute=false;ApplyProfile(current.Model);
                current.ContextTokens=(int)(ctx.Value??16384);current.OutputTokens=Math.Min(current.OutputTokens,current.ContextTokens/3);
                loadedModel=null;await RefreshModels();Save();
                dialog.Close();
            }
            catch(Exception e){note.Text=e is OperationCanceledException?"Launch cancelled or timed out.":e.Message;}
            finally{launched?.Dispose();start.IsEnabled=true;}
        };
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=9,Children={note,executable,pickExe,
            EvidenceText("Optional: reuse an installed local Ollama model"),tags,reuse,modelPath,pickModel,
            EvidenceText("Context tokens"),ctx,EvidenceText("GPU layers (0 = CPU, 99 = most/all)"),gpu,EvidenceText("KV cache precision"),cache,EvidenceText("Experimental speculative decoding (n-gram, no draft weights; may be slower or unsupported for some models)"),speculation,EvidenceText("Prompt cache RAM budget (MiB; 0 disables reuse, 2048 default)"),promptCache,start,Button("Cancel",(_,_)=>dialog.Close())}}};
        await dialog.ShowDialog(this);
    }
}
