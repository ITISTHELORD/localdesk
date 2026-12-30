using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
namespace LocalDesk;
internal sealed record ModelPerformanceRow(string Model,int Runs,int Success,double MedianSeconds,double MedianLoad,int Tools)
{
    public override string ToString()=>$"{LocalModel.FromTag(Model).Name} · {Success}/{Runs} completed · median {MedianSeconds:F1}s · load {MedianLoad:F1}s · {Tools} tools";
}
internal static class PerformanceSummary
{
    internal static double Median(IEnumerable<double> values)
    {
        var items=values.Where(v=>double.IsFinite(v)&&v>=0).Order().ToArray();
        return items.Length==0?0:items.Length%2==1?items[items.Length/2]:(items[items.Length/2-1]+items[items.Length/2])/2;
    }
    internal static List<ModelPerformanceRow> Build(IEnumerable<ChatMessage> messages)
        =>messages.Where(m=>m.Role=="assistant"&&m.Diagnostics!=null&&!string.IsNullOrWhiteSpace(m.RunModel))
            .GroupBy(m=>m.RunModel!).Select(g=>new ModelPerformanceRow(g.Key,g.Count(),g.Count(m=>m.Successful),
                Median(g.Select(m=>m.Diagnostics!.Total)),Median(g.Select(m=>m.Diagnostics!.Load)),g.Sum(m=>m.Diagnostics!.CompletedTools)))
            .OrderByDescending(x=>x.Runs).ToList();
    internal static void Check()
    {
        var rows=Build([new(){Role="assistant",RunModel="a",Successful=true,Diagnostics=new(){Total=6,Load=1}},new(){Role="assistant",RunModel="a",Diagnostics=new(){Total=10,Load=3}},new(){Role="user",RunModel="a",Diagnostics=new(){Total=900}}]);
        if(rows.Count!=1||rows[0].Runs!=2||rows[0].Success!=1||rows[0].MedianSeconds!=8||rows[0].MedianLoad!=2)throw new Exception("Performance aggregation failed.");
    }
}
public sealed partial class MainWindow
{
    async Task ShowPerformanceCenter()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Performance center",850,680);
        var note=EvidenceText("Live hardware readings and actual saved run metrics. Timings include different workloads; they are not a controlled quality comparison.");
        var memory=EvidenceText("Reading hardware…");
        var appMemory=EvidenceText("");
        var engine=RustText.Ready ? "Rust document search and indexing" : "Managed search · native library unavailable";
        var renderer=Program.SoftwareMode ? "Low-memory rendering" : "Standard rendering";
        var mode=EvidenceText($"{engine}  ·  {renderer}");
        var restart=EvidenceText("");
        var lowMemory=new CheckBox {
            Content="Use low-memory rendering on startup",
            IsChecked=!File.Exists(Program.RendererPreference),
            IsVisible=OperatingSystem.IsWindows()
        };
        void ModeHint(){
            restart.Text=(lowMemory.IsChecked==true)==Program.SoftwareMode
                ? "Low-memory rendering uses the CPU for drawing. Switch it off if scrolling feels slower."
                : "Restart LocalDesk to apply this change. Your model and context settings stay the same.";
        }
        ModeHint();
        lowMemory.Click+=(_,_)=>{
            try{
                if(lowMemory.IsChecked==true)File.Delete(Program.RendererPreference);
                else {
                    Directory.CreateDirectory(Path.GetDirectoryName(Program.RendererPreference)!);
                    File.WriteAllText(Program.RendererPreference,"Use the standard Windows renderer.");
                }
                ModeHint();
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
                lowMemory.IsChecked=!File.Exists(Program.RendererPreference);
                restart.Text="Could not save this setting. "+e.Message;
            }
        };
        var list=new ListBox{Height=240};
        var selected=new ComboBox{ItemsSource=new[]{"All saved runs","Last 7 days","Last 30 days"},SelectedIndex=0};
        var refresh=Button("Refresh readings",null);
        void Stats()
        {
            var cutoff=selected.SelectedIndex==1?DateTime.Now.AddDays(-7):selected.SelectedIndex==2?DateTime.Now.AddDays(-30):DateTime.MinValue;
            var runs=store.Chats.SelectMany(c=>c.Messages).Where(m=>cutoff==DateTime.MinValue||m.CompletedAt>=cutoff).ToArray();
            var rows=PerformanceSummary.Build(runs);
            list.ItemsSource=rows;note.Text=rows.Count==0?"No completed runs with diagnostic records yet.":"Measured across "+rows.Sum(r=>r.Runs)+" recorded runs. Completion rate is LocalDesk's outcome, not a reasoning-quality score.";
        }
        using var lifetime=new CancellationTokenSource();dlg.Closed+=(_,_)=>lifetime.Cancel();
        async Task ReadHardware()
        {
            refresh.IsEnabled=false;
            try{
                using(var process=System.Diagnostics.Process.GetCurrentProcess())
                    appMemory.Text=$"LocalDesk   {process.WorkingSet64/1048576d:N0} MiB in RAM   ·   {process.PrivateMemorySize64/1048576d:N0} MiB private memory   ·   Model servers excluded";
                using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);ct.CancelAfter(TimeSpan.FromSeconds(8));
                var gpus=await ResourceReader.Gpus(ct.Token);var ram=ResourceReader.Ram();
                var lines=gpus.Select(g=>$"{g.Name}: {g.UsedMiB/1024d:F1} / {g.TotalMiB/1024d:F1} GiB VRAM used").ToList();
                if(ram is {} m)lines.Add($"System RAM: {m.Used/1073741824d:F1} / {m.Total/1073741824d:F1} GiB used");
                if(!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true)
                {
                    var residents=await ResourceReader.Residents(ollama.Http,ct.Token);
                    if(residents!=null)lines.AddRange(residents.Select(r=>$"Resident: {r.Name} · {(r.VramBytes??0)/1073741824d:F1} GiB VRAM · context {r.Context?.ToString("N0")??"unknown"}"));
                }
                memory.Text=lines.Count>0?string.Join("\n",lines):"Hardware counters unavailable.";
                Stats();
            }catch(Exception e){memory.Text=e.Message;}finally{refresh.IsEnabled=true;}
        }
        refresh.Click+=async(_,_)=>await ReadHardware();selected.SelectionChanged+=(_,_)=>Stats();
        dlg.Opened+=async(_,_)=>await ReadHardware();
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={EvidenceText("LocalDesk 2.0 Preview"),mode,appMemory,lowMemory,restart,EvidenceText("Live hardware"),memory,refresh,EvidenceText("Run history by model"),selected,note,list,Button("Compare inference engines",(_,_)=>dlg.Close("compare")),Button("Tune GPU context",(_,_)=>dlg.Close("tune")),Button("Close",(_,_)=>dlg.Close())}}};
        Stats();var choice=await dlg.ShowDialog<object?>(this);if(choice is string s){if(s=="compare")await CompareEngines();else if(s=="tune")await TuneGpu();}
    }
}
