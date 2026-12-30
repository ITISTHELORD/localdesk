using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
public sealed partial class MainWindow
{
    async Task ShowSpeculativeBenchmark()
    {
        if(busy||sendingRequest||nativeServer!=null||ollama.Compatible||ollama.Http.BaseAddress!=OllamaClient.DefaultOrigin)return;
        var dlg=UtilityWindow("Speculative decoding benchmark",800,480);
        var note=EvidenceText("Compares native llama.cpp normal decoding and n-gram speculation on the same local Qwen 9B weights. Ollama must have no loaded models. A repetitive JSON workload may favor speculation; do not generalize to all tasks.");
        var result=EvidenceText("");var run=Button("Run controlled comparison",null);var stop=Button("Cancel",null);stop.IsEnabled=false;CancellationTokenSource? active=null;
        run.Click+=async(_,_)=>{
            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(5));active=ct;run.IsEnabled=false;stop.IsEnabled=true;SetBusy(true);
            try{note.Text="Measuring both native decoding modes…";var rows=await SpeculativeCheck.Measure(Path.Combine(PreviewAssets.Runtime,"llama","llama-server.exe"),ct.Token);result.Text=string.Join("\n",rows);note.Text="Comparison finished. Enable speculation only if it helps your workload.";}
            catch(Exception e){note.Text=e.Message;}finally{active=null;run.IsEnabled=true;stop.IsEnabled=false;SetBusy(false);}
        };
        stop.Click+=(_,_)=>active?.Cancel();dlg.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        dlg.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,run,stop,result,Button("Close",(_,_)=>dlg.Close())}};await dlg.ShowDialog(this);
    }
}
