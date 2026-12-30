using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record TaskFixture(string Id,string Prompt,Func<string,bool> Check);
internal sealed record TaskSpecialistReport(string Id,string Model,string Digest,string Kind,int Version,int Context,int Output,DateTime Utc,bool[] Passed,double Seconds){
    public override string ToString()=>$"{Utc.ToLocalTime():g} | {Model} | {Kind}: {Passed.Count(x=>x)}/{Passed.Length} objective checks | {Context:N0} context | {Seconds:F1}s";
}
internal static class TaskSpecialistBenchmark{
    internal const int Version=1,Context=8192,Output=512;
    static string[] Lines(string s)=>s.Trim().Replace("\r","").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    static int Words(string s)=>Regex.Matches(s,@"[\p{L}\p{N}]+(?:['’-][\p{L}\p{N}]+)*").Count;
    internal static TaskFixture[] Cases(string kind)=>kind switch{
        "Writing"=>[
            new("constraints","Write one sentence of 12 to 16 words about a library. Include the exact words 'lantern' and 'rain'. Do not use the word 'dark'. Output only the sentence.",s=>Lines(s).Length==1&&Words(s) is >=12 and <=16&&Regex.IsMatch(s,@"\blantern\b",RegexOptions.IgnoreCase)&&Regex.IsMatch(s,@"\brain\b",RegexOptions.IgnoreCase)&&!Regex.IsMatch(s,@"\bdark\b",RegexOptions.IgnoreCase)&&Regex.Matches(s,@"[.!?]").Count==1&&s.TrimEnd().EndsWith('.')),
            new("fact preservation","Rewrite as one sentence in plain language: The museum opens at 10:30 on Tuesday; admission costs €8; booking is optional. Preserve 10:30, Tuesday, €8 and the exact phrase 'booking is optional'. Output only the sentence.",s=>Lines(s).Length==1&&s.Contains("10:30")&&s.Contains("Tuesday")&&s.Contains("€8")&&s.Contains("booking is optional",StringComparison.OrdinalIgnoreCase)&&Regex.Matches(s,@"[.!?]").Count==1),
            new("format","Write a two-line sign welcoming visitors. Start line one with 'Welcome:' and line two with 'Reminder:'. Each line must contain at most eight words. The second line must mention silence. No bullets or Markdown.",s=>Lines(s) is {Length:2} l&&l[0].StartsWith("Welcome:",StringComparison.Ordinal)&&l[1].StartsWith("Reminder:",StringComparison.Ordinal)&&l.All(x=>Words(x)<=8&&Words(x)>=2)&&Regex.IsMatch(l[1],@"\bsilence\b",RegexOptions.IgnoreCase))
        ],
        "Reasoning"=>[
            new("arithmetic","A box contains 84 counters. Remove 19, add 7, then divide equally among 8 people. Output only the integer each receives.",s=>s.Trim()=="9"),
            new("deduction","Every red token is round. No round token is heavy. Token K is red. Is K heavy? Output only YES or NO.",s=>s.Trim()=="NO"),
            new("ordering","A precedes C. D follows C. B precedes A. Output the four letters in order, without spaces or punctuation.",s=>s.Trim()=="BACD"),
            new("probability","A bag has 3 blue and 5 green marbles. One is drawn uniformly. Output only the probability of green as a reduced fraction.",s=>s.Trim()=="5/8")
        ],
        _=>throw new IOException("Unknown benchmark category.")
    };
    static string Folder(string root)=>Path.Combine(root,"task-specialist-benchmarks");
    static bool Valid(TaskSpecialistReport r)=>r.Version==Version&&Guid.TryParseExact(r.Id,"N",out _)&&r.Kind is "Writing" or "Reasoning"&&(r.Context==Context||r.Model==BasaltEngine.Alias&&r.Context==16384)&&r.Output==Output&&
        !string.IsNullOrWhiteSpace(r.Model)&&!string.IsNullOrWhiteSpace(r.Digest)&&r.Passed!=null&&r.Passed.Length==Cases(r.Kind).Length&&double.IsFinite(r.Seconds)&&r.Seconds>=0;
    internal static TaskSpecialistReport[] Read(string root){
        if(!Directory.Exists(Folder(root)))return [];
        var rows=new List<TaskSpecialistReport>();
        foreach(var f in new DirectoryInfo(Folder(root)).EnumerateFiles("*.json").OrderByDescending(f=>f.LastWriteTimeUtc).Take(500)){
            try{if(f.Length>16000)continue;var r=JsonSerializer.Deserialize<TaskSpecialistReport>(File.ReadAllText(f.FullName));if(r!=null&&Valid(r)&&f.Name==r.Id+".json")rows.Add(r);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        }
        return rows.OrderByDescending(r=>r.Utc).ToArray();
    }
    internal static double? Score(IEnumerable<TaskSpecialistReport> reports,FitChoice f,string kind,int context,int output){
        if(f.Digest==null||context<Context||output<Output)return null;
        var r=reports.Where(x=>Valid(x)&&x.Model==f.Model.Id&&x.Digest==f.Digest&&x.Kind==kind&&x.Context<=context).OrderByDescending(x=>x.Utc).FirstOrDefault();
        return r==null?null:r.Passed.Count(x=>x)/(double)r.Passed.Length;
    }
    internal static async Task<TaskSpecialistReport> Run(string root,FitChoice f,string kind,Func<string,CancellationToken,Task<string>> ask,CancellationToken ct,int actualContext=Context){
        if(!f.Fits||!f.Measured||f.Context<actualContext||string.IsNullOrWhiteSpace(f.Digest)||(actualContext!=Context&&(f.Model.Id!=BasaltEngine.Alias||actualContext!=16384)))throw new IOException("Measured fit and model identity required.");
        var watch=System.Diagnostics.Stopwatch.StartNew();var passed=new List<bool>();
        foreach(var test in Cases(kind)){
            ct.ThrowIfCancellationRequested();
            try{var answer=await ask(test.Prompt,ct);ct.ThrowIfCancellationRequested();passed.Add(test.Check(answer));}
            catch(AgentOutputFailure) when(!ct.IsCancellationRequested){passed.Add(false);}
        }
        ct.ThrowIfCancellationRequested();
        var report=new TaskSpecialistReport(Guid.NewGuid().ToString("N"),f.Model.Id,f.Digest,kind,Version,actualContext,Output,DateTime.UtcNow,passed.ToArray(),watch.Elapsed.TotalSeconds);
        Directory.CreateDirectory(Folder(root));var path=Path.Combine(Folder(root),report.Id+".json");var tmp=path+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(report));File.Move(tmp,path);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
        return report;
    }
    internal static async Task Check(CancellationToken ct){
        var writing=Cases("Writing");var reasoning=Cases("Reasoning");
        if(!writing[0].Check("A lantern glows beside the library window as rain falls softly outside.")||writing[0].Check("A dark lantern glows beside the library window as rain falls softly outside.")||
           !writing[1].Check("The museum opens at 10:30 on Tuesday, costs €8, and booking is optional.")||writing[1].Check("The museum opens at 10:30 on Tuesday, costs €9, and booking is optional.")||
           !writing[2].Check("Welcome: enjoy the library.\nReminder: please respect silence.")||writing[2].Check("Welcome: enjoy the library.\nReminder: talk loudly.")||
           !reasoning.Zip(new[]{"9","NO","BACD","5/8"}).All(x=>x.First.Check(x.Second))||reasoning[0].Check("The answer is 9"))throw new IOException("Objective benchmark fixtures.");
        var dir=Path.Combine(Path.GetTempPath(),"LocalDesk-task-benchmark-"+Guid.NewGuid().ToString("N"));
        try{
            var f=new FitChoice(LocalModel.Fast,8192,"fixture",true,true,false,false,.8,"digest-a");
            int i=0;string[] answers=["9","NO","BACD","5/8"];
            var report=await Run(dir,f,"Reasoning",(_,_)=>Task.FromResult(answers[i++]),ct);
            if(Score(Read(dir),f,"Reasoning",8192,512)!=1||Score(Read(dir),f with{Digest="changed"},"Reasoning",8192,512)!=null||Score(Read(dir),f,"Writing",8192,512)!=null)throw new IOException("Task benchmark identity fixture.");
            try{await Run(dir,f,"Writing",(_,_)=>throw new IOException("transport"),ct);}catch(IOException e) when(e.Message=="transport"){}
            if(Read(dir).Length!=1)throw new IOException("Incomplete report saved.");
            var basalt=f with{Model=new LocalModel(BasaltEngine.Alias,"Basalt","fixture"),Context=16384,Digest=BasaltEngine.WorkflowDigest};
            i=0;
            var basaltReport=await Run(dir,basalt,"Reasoning",(_,_)=>Task.FromResult(answers[i++]),ct,16384);
            if(basaltReport.Context!=16384||Score(Read(dir),basalt,"Reasoning",8192,512)!=null||Score(Read(dir),basalt,"Reasoning",16384,512)!=1)throw new IOException("Basalt benchmark context fixture.");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
public sealed partial class MainWindow{
    async Task ShowTaskSpecialistBenchmarks(){
        if(busy||sendingRequest||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true){status.Text="Choose local Ollama and finish the active run first.";return;}
        var dlg=UtilityWindow("Writing, reasoning and practical comparisons",850,700);
        var models=installedModels.Where(m=>!m.Id.StartsWith("localdesk-",StringComparison.OrdinalIgnoreCase)).ToList();
        string root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
        if(BasaltEngine.RuntimeReady(root)&&BasaltEngine.Downloaded(root)==BasaltEngine.PackBytes)models.Insert(0,new LocalModel(BasaltEngine.Alias,"Basalt / Inkling 2 Mini","16K guarded benchmark"));
        if(models.Count==0){status.Text="No installed models found.";return;}
        var model=new ComboBox{ItemsSource=models,SelectedItem=models.FirstOrDefault(m=>m.Id==(current.PreferBasalt?BasaltEngine.Alias:current.Model))??models[0]};
        var kind=new ComboBox{ItemsSource=new[]{"Writing","Reasoning"},SelectedIndex=0};
        var note=EvidenceText("Fixed local text fixtures at 8,192 context (Basalt 16,384) / 512 output. Writing checks format, explicit constraints and required facts, not literary quality. Reasoning checks four exact answers, not general intelligence. Complete reports only; no prompts or model answers are saved.");
        var state=EvidenceText("");var reports=new ListBox{Height=240};
        void Refresh()=>reports.ItemsSource=TaskSpecialistBenchmark.Read(store.Root).Select(r=>r.ToString()).ToArray();
        var run=Button("Run selected benchmark",null);var stop=Button("Cancel benchmark",null);stop.IsEnabled=false;CancellationTokenSource? active=null;
        run.Click+=async(_,_)=>{
            if(active!=null||model.SelectedItem is not LocalModel m||kind.SelectedItem is not string category)return;
            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(10));active=ct;
            run.IsEnabled=model.IsEnabled=kind.IsEnabled=false;stop.IsEnabled=true;SetBusy(true);loadedModel=null;
            try{
                if(m.Id==BasaltEngine.Alias){
                    state.Text="Checking Basalt memory and identity...";
                    if(nativeServer!=null)throw new IOException("Stop the native inference server first.");
                    if(await ResourceReader.Residents(ollama.Http,ct.Token) is not {Count:0})throw new IOException("Release active Ollama models first.");
                    if(basaltEngine!=null)throw new IOException("Release the active Basalt session before this isolated benchmark.");
                    const int context=16384;
                    using var provider=new BasaltStageProvider(root,basaltResourceProfile,ollama);
                    var basaltFit=await provider.CheckCandidate(ct.Token)??throw new IOException("Basalt startup estimate not met.");
                    var measured=await TaskSpecialistBenchmark.Run(store.Root,basaltFit,category,async(prompt,token)=>{
                        state.Text="Running "+category+" fixture on Basalt";
                        var response=await provider.Generate(basaltFit.Digest!,context,TaskSpecialistBenchmark.Output,prompt,null,true,x=>state.Text=x,token);
                        if(response.FinishReason!="stop")throw new IOException("Incomplete Basalt benchmark response.");
                        return response.Text;
                    },ct.Token,context);
                    state.Text="Saved: "+measured;Refresh();return;
                }
                var fit=(await FindModelFits(ct.Token,m.Id)).FirstOrDefault(f=>f.Model.Id==m.Id&&f.Fits&&f.Measured&&f.Context>=TaskSpecialistBenchmark.Context&&!string.IsNullOrWhiteSpace(f.Digest))??throw new IOException("Selected model has no measured safe fit.");
                var result=await TaskSpecialistBenchmark.Run(store.Root,fit,category,async(prompt,token)=>{
                    state.Text="Running "+category+" fixture on "+m.Id;
                    var answer=await SpecialistCoordination.CompleteStage("Benchmark",TaskSpecialistBenchmark.Context,TaskSpecialistBenchmark.Output,prompt,async t=>{
                        await SpecialistCoordination.RequireStage(ollama,m.Id,TaskSpecialistBenchmark.Context,fit.Digest,preferences.WorkflowStartupRamMiB,t);
                        await ollama.Load(m.Id,t,TaskSpecialistBenchmark.Context);await ollama.EnforceMemoryBudget(m.Id,t);
                        return await SpecialistCoordination.GenerateChecked(ollama,m.Id,fit.Digest!,TaskSpecialistBenchmark.Context,TaskSpecialistBenchmark.Output,prompt,true,t);
                    },_=>{},token);
                    return answer.Text;
                },ct.Token);
                state.Text="Saved: "+result.ToString();Refresh();
            }catch(OperationCanceledException){state.Text="Cancelled; no incomplete report saved.";}
            catch(Exception e){state.Text=AdaptiveIntelligence.ClipReason(e.Message);}
            finally{active=null;run.IsEnabled=model.IsEnabled=kind.IsEnabled=true;stop.IsEnabled=false;SetBusy(false);}
        };
        var compare=Button("Compare Basalt, Gemma and Qwen on practical tasks",async(_,_)=>{
            if(active!=null)return;
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));active=timeout;
            run.IsEnabled=model.IsEnabled=kind.IsEnabled=false;stop.IsEnabled=true;SetBusy(true);
            try{await ComparePracticalModels(root,Path.Combine(store.Root,"practical-comparisons"),text=>state.Text=text,timeout.Token);}
            catch(OperationCanceledException){state.Text="Comparison cancelled. Completed model reports are retained.";}
            catch(Exception e){state.Text=e.Message;}
            finally{active=null;run.IsEnabled=model.IsEnabled=kind.IsEnabled=true;stop.IsEnabled=false;SetBusy(false);}
        });
        var history=Button("Latest practical comparison",(_,_)=>{
            try{
                var dir=Path.Combine(store.Root,"practical-comparisons");
                var f=Directory.Exists(dir)?new DirectoryInfo(dir).EnumerateFiles("*.json").OrderByDescending(x=>x.LastWriteTimeUtc).FirstOrDefault():null;
                if(f==null){state.Text="No saved practical comparison.";return;}
                if(f.Length>100000)throw new IOException("Report exceeds the supported size.");
                using var doc=JsonDocument.Parse(File.ReadAllText(f.FullName));
                var rows=doc.RootElement.GetProperty("Runs").Deserialize<PracticalCases.Run[]>()??[];
                state.Text=string.Join("\n",rows.Select(PracticalCases.Summary));
            }catch(Exception e){state.Text=e.Message;}
        });
        stop.Click+=(_,_)=>active?.Cancel();dlg.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        Refresh();dlg.Content=new ScrollViewer{Content=new StackPanel{Spacing=6,Margin=new Thickness(12),Children={note,model,kind,run,compare,history,stop,state,EvidenceText("Saved local benchmark history"),reports,Button("Close",(_,_)=>dlg.Close())}}};
        await dlg.ShowDialog(this);
    }
}
