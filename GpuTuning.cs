using Avalonia;
using Avalonia.Controls;

namespace LocalDesk;
internal static class GpuTuning
{
    internal static GpuBenchmarkSample? Pick(IEnumerable<GpuBenchmarkSample> samples,long vram,long ram,int minimum,bool capacity)
    {
        const long gib=1L<<30;
        var eligible=samples.Where(s=>s.Context>=minimum&&s.Rate>0&&double.IsFinite(s.Rate)&&s.ModelBytes is >0&&s.ModelVramBytes is >=0&&s.ModelVramBytes<=s.ModelBytes&&s.ModelVramBytes<=Math.Max(0,vram-gib)&&s.ModelBytes-s.ModelVramBytes<=Math.Max(0,ram-2*gib));
        return capacity?eligible.OrderByDescending(s=>s.Context).ThenByDescending(s=>s.Rate).FirstOrDefault():
            eligible.OrderByDescending(s=>s.Rate).ThenByDescending(s=>s.Context).FirstOrDefault();
    }
    internal static void Check()
    {
        const long g=1L<<30;
        GpuBenchmarkSample[] s=[new(8192,1,1,1,40,8*g,8*g),new(32768,1,1,1,30,12*g,12*g),new(65536,1,1,1,20,16*g,16*g)];
        if(Pick(s,15*g,10*g,8192,true)?.Context!=32768||Pick(s,15*g,10*g,8192,false)?.Context!=8192||Pick(s,8*g,10*g,8192,true)!=null)throw new Exception("GPU tuning check failed.");
    }
}
public sealed partial class MainWindow
{
    async Task TuneGpu()
    {
        if(busy||sendingRequest||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)return;
        var dlg=UtilityWindow("Automatic GPU profile tuning",690,440);
        var note=EvidenceText("Uses measured context benchmarks and current RAM/VRAM, leaving 1 GiB GPU and 2 GiB system memory headroom. It never changes driver settings or overclocks.");
        var prefer=new CheckBox{Content="Prefer larger context instead of throughput",IsChecked=current.Mode=="agent"};
        var min=new ComboBox{ItemsSource=new[]{4096,8192,16384,32768,65536},SelectedItem=current.Mode=="agent"?16384:8192};
        var apply=Button("Measure hardware and select profile",null);
        var benchmark=Button("Benchmark this model",(_,_)=>dlg.Close("benchmark"));
        using var lifetime=new CancellationTokenSource();dlg.Closed+=(_,_)=>lifetime.Cancel();
        apply.Click+=async(_,_)=>{
            apply.IsEnabled=false;
            try
            {
                using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);ct.CancelAfter(TimeSpan.FromSeconds(15));
                var gpus=await ResourceReader.Gpus(ct.Token);var memory=ResourceReader.Ram();
                if(gpus.Count!=1||memory==null){note.Text="A single NVIDIA GPU and RAM readings are required for measured tuning.";return;}
                var resident=(await ResourceReader.Residents(ollama.Http,ct.Token))?.FirstOrDefault(r=>r.Name==OllamaClient.RuntimeModel(current.Model));
                long gpu=(Math.Max(0,gpus[0].TotalMiB-gpus[0].UsedMiB)<<20)+(resident?.VramBytes??0);
                long ram=(long)(memory.Value.Total-memory.Value.Used)+Math.Max(0,(resident?.Bytes??0)-(resident?.VramBytes??0));
                if(preferences.ModelVramGiB>0)gpu=Math.Min(gpu,(long)(preferences.ModelVramGiB*1073741824)+1073741824);
                if(preferences.ModelRamGiB>0)ram=Math.Min(ram,(long)(preferences.ModelRamGiB*1073741824)+2147483648);
                var sample=GpuTuning.Pick(preferences.Benchmarks.GetValueOrDefault(current.Model)??[],gpu,ram,(int)(min.SelectedItem??8192),prefer.IsChecked==true);
                if(sample==null){note.Text="No saved benchmark fits the required context and available memory. Run benchmarks first.";return;}
                preferences.Profiles[current.Model]=new(sample.Context,Math.Min(current.OutputTokens,sample.Context/4),current.Thinking);
                preferences.Save(store.Root);ApplyProfile(current.Model);loadedModel=null;Save();
                note.Text=$"Applied measured {sample.Context:N0}-token context, {sample.Rate:F1} tok/s in saved benchmark. Actual workload performance can differ.";
            }
            catch(Exception e){note.Text=e.Message;}
            finally{apply.IsEnabled=true;}
        };
        dlg.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note, EvidenceText("Minimum context"),min,prefer,apply,benchmark,Button("Close",(_,_)=>dlg.Close())}};
        if(await dlg.ShowDialog<object?>(this) is string s&&s=="benchmark")await ShowGpuBenchmark();
    }
}
