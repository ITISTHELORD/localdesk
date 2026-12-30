using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record EngineResult(string Engine,double Load,double First,double Wall,int Tokens,double Rate)
{
    public override string ToString()=>$"{Engine} · load {Load:F1}s · first text {First:F2}s · {Tokens} tokens · {Rate:F1} tok/s";
}
internal static class EngineBenchmark
{
    const string Prompt="Write one short factual paragraph about why weather changes throughout the day. Do not use headings or reasoning. /no_think";
    internal static async Task<List<EngineResult>> Run(string tag,string exe,int context,CancellationToken ct,Action<string>? progress=null)
    {
        var path=NativeLlama.ResolveOllamaModel(ModelStorage.CurrentFolder,tag)??throw new IOException("Model must be an existing Ollama GGUF tag.");
        var client=new OllamaClient();await client.Connect(ct);
        var residents=await ResourceReader.Residents(client.Http,ct);
        if(residents==null||residents.Count!=0)throw new IOException("Unload existing Ollama models first. Benchmark does not disturb active models.");
        var result=new List<EngineResult>();var watch=Stopwatch.StartNew();
        var runtime=OllamaClient.RuntimeModel(tag);
        try
        {
            progress?.Invoke("Loading Ollama model…");await client.Load(tag,ct,context);double load=watch.Elapsed.TotalSeconds;
            progress?.Invoke("Measuring Ollama generation…");result.Add(await Probe(client,tag,context,load,"Ollama",ct));
        }
        finally
        {
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var unload=await client.Post("/api/generate",new{model=runtime,keep_alive=0},cleanup.Token);
            await OllamaClient.Check(unload,cleanup.Token);
        }
        progress?.Invoke("Loading llama.cpp model…");watch.Restart();
        using var native=await NativeLlama.Start(exe,path,context,99,"f16",ct);
        var nativeClient=new OllamaClient();nativeClient.UseOrigin(native.Origin,true);nativeClient.NativeStreaming=true;
        double nativeLoad=watch.Elapsed.TotalSeconds;progress?.Invoke("Measuring native generation…");
        result.Add(await Probe(nativeClient,NativeLlama.Alias,context,nativeLoad,"llama.cpp",ct));return result;
    }
    static async Task<EngineResult> Probe(OllamaClient client,string model,int context,double load,string engine,CancellationToken ct)
    {
        GenerationSpeed? last=null;client.Speed+=s=>{if(s.Finished)last=s;};
        var watch=Stopwatch.StartNew();double? first=null;
        await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=384,Thinking=false,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new ChatMessage{Text=Prompt}]},
            s=>{if(!string.IsNullOrWhiteSpace(s))first??=watch.Elapsed.TotalSeconds;},ct);
        if(first==null||last==null||last.Tokens<=0||last.TokenCountEstimated)throw new IOException(engine+" did not return reliable completion metrics.");
        var wall=watch.Elapsed.TotalSeconds;return new(engine,load,first.Value,wall,last.Tokens,last.Tokens/Math.Max(0.001,wall));
    }
}
public sealed partial class MainWindow
{
    async Task CompareEngines()
    {
        if(busy||sendingRequest||nativeServer!=null||ollama.Compatible||ollama.Http.BaseAddress!=OllamaClient.DefaultOrigin)return;
        var exe=Path.Combine(PreviewAssets.Runtime,"llama","llama-server.exe");
        if(!File.Exists(exe)){status.Text="Bundled llama.cpp runtime missing.";return;}
        var dlg=UtilityWindow("Compare local inference engines",740,480);
        var note=EvidenceText("Same model weights, prompt, context and maximum output. Reports end-to-end tokens per second, including prompt processing. Ollama must have no loaded models; no other GPU jobs recommended. Different templates and sampling implementations may produce different output.");
        var size=new ComboBox{ItemsSource=new[]{4096,8192,16384},SelectedIndex=0};
        var list=new ListBox{Height=130};var start=Button("Run comparison",null);var stop=Button("Stop",null);stop.IsEnabled=false;CancellationTokenSource? active=null;
        start.Click+=async(_,_)=>{
            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(8));active=ct;start.IsEnabled=false;stop.IsEnabled=true;SetBusy(true);loadedModel=null;
            try{var rows=await EngineBenchmark.Run(current.Model,exe,(int)(size.SelectedItem??4096),ct.Token,s=>note.Text=s);list.ItemsSource=rows;note.Text="Comparison finished. This is a short test, not a general quality or performance ranking.";}
            catch(Exception e){note.Text=e is OperationCanceledException?"Comparison cancelled.":e.Message;}
            finally{active=null;start.IsEnabled=true;stop.IsEnabled=false;SetBusy(false);}
        };
        stop.Click+=(_,_)=>active?.Cancel();dlg.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        dlg.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,EvidenceText("Context"),size,start,stop,list,Button("Close",(_,_)=>dlg.Close())}};
        await dlg.ShowDialog(this);
    }
}
