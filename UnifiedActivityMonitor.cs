using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
namespace LocalDesk;
internal static class ActivityOverview
{
    internal static string[] ResearchRows(IEnumerable<ResearchRun> runs)=>runs.Take(20).Select(r=>$"{r.UpdatedUtc.ToLocalTime():g} | {r.Stage} | {AgentDiscussion.Clip(r.Goal,160)}\nSearch {r.CompletedQueries.Length}/{r.Queries.Length}; sources {r.Sources.Length}; claims {r.Claims.Length}; analyst {r.Model??"not run"}; reviewer {r.ReviewerModel??"not run"}").ToArray();
    internal static string[] CodingRows(IEnumerable<RegressionReport> reports)=>reports.Take(15).Select(r=>$"{r.Model} | {r.Suite} v{r.Version} | {(r.Complete?"Complete":"Incomplete checkpoint")} | {r.Results.Length}/{(r.Suite=="Extended six"?6:3)} cases\n{r.Results.Count(c=>c.Production=="Compiled")} production compiled; {r.Results.Count(c=>c.Tests=="Test code compiled")} tests compiled; {r.Seconds:F1}s | {r.Mode}").ToArray();
    internal static string RecoverySummary(IEnumerable<ResearchRun> runs,IEnumerable<RegressionReport> reports,int uncertain)
        =>$"Saved research checkpoints: {runs.Count(r=>r.Stage!="Complete")} | Incomplete benchmark reports: {reports.Count(r=>!r.Complete)} | "+(uncertain<0?"MCP marker count unavailable":uncertain>1000?"1,000+ uncertain MCP markers":$"{uncertain} uncertain MCP markers");
    internal static string[] LearningRows(DeskSettings settings,Conversation chat,ResearchRun[] research,string category){
        var rows=new List<(string Category,string Text)>();
        void Add(string group,string text)=>rows.Add((group,text));
        foreach(var g in research.Where(r=>r.Stage=="Complete"&&r.Model!=null).GroupBy(r=>(r.Model,r.Digest)).Take(12)){
            var d=ResearchWorkflow.AnalystDiscipline(research,g.Key.Model!,g.Key.Digest);
            Add("Research",$"Analyst | {g.Key.Model} | {d.Runs} runs, {d.Accepted} accepted, {d.Rejected} rejected, {d.Empty} empty | "+(d.Score is double score?$"{score:P0} quote retention":"insufficient repeated evidence"));
        }
        foreach(var g in research.Where(r=>r.Stage=="Complete"&&r.ReviewerModel!=null).GroupBy(r=>(r.ReviewerModel,r.ReviewerDigest)).Take(12)){
            var d=ResearchWorkflow.ReviewerDiscipline(research,g.Key.ReviewerModel!,g.Key.ReviewerDigest);
            Add("Research",$"Reviewer | {g.Key.ReviewerModel} | {d.Runs} runs | "+(d.Score is double score?$"{score:P0} valid review coverage":"insufficient repeated evidence"));
        }
        foreach(var p in settings.WritingRuns.OrderByDescending(x=>x.Value.Runs).Take(20))
            Add("Writing",$"Cross-session writing | profile {AgentDiscussion.Clip(p.Key,12)} | {p.Value.Runs} measured runs | "+(p.Value.Runs<3?"insufficient repeated evidence":$"draft penalty {p.Value.Penalty:F2}; {p.Value.SecondsPerHundredWords:F1}s / 100 words; failure share {p.Value.FailureShare:P0}"));
        foreach(var p in chat.WritingPerformance.Take(10))
            Add("Writing",$"Current chat writing | profile {AgentDiscussion.Clip(p.Key,12)} | {p.Value.Samples} samples, {p.Value.Failures} failures; {p.Value.SecondsPerHundredWords:F1}s / 100 words");
        foreach(var p in settings.CodingWorkflows.Where(x=>x.Key.EndsWith("|compile-evidence-v2",StringComparison.Ordinal)).Take(20)){
            var v=p.Value;
            Add("Coding",$"Coding route | {p.Key.Replace("|compile-evidence-v2","")} | {v.Complete}/{v.Attempts} complete; {v.Compiled}/{v.Checked} checked compilations | "+(v.Attempts<3||v.Checked<3?"insufficient repeated compiler evidence":"static/compile only"));
        }
        foreach(var p in settings.CodingBenchmarks.Take(12))Add("Coding",$"Coding benchmark | {p.Key}: {p.Value.Passed}/{p.Value.Total} compiler/static checks (not executed)");
        foreach(var p in settings.RoleResults.Take(40)){
            var role=p.Key.Split('|')[0];bool document=role=="document-grounding-v1";
            Add(document?"Documents":"Other roles",$"{role} | {p.Value.Runs} runs, {p.Value.Accepted} accepted, {p.Value.Rejected} rejected | "+(p.Value.Runs<3?"insufficient repeated evidence":"observational metrics only"));
        }
        return rows.Where(r=>category=="All metrics"||r.Category==category).Select(r=>r.Text).ToArray();
    }
    internal static void Check(){
        var run=ResearchWorkflow.New("fixture","goal");
        if(!ResearchRows([run]).Single().Contains("Planning")||!ResearchRows([run]).Single().Contains("reviewer not run")||CodingRows([]).Length!=0)throw new IOException("Activity overview fixture.");
        var prefs=new DeskSettings();
        WritingReliability.RecordRun(prefs,"fixture-profile",.1,10,0);
        RoleLearning.Record(prefs,"document-grounding-v1","fixture-digest",2,1,1);
        if(!LearningRows(prefs,new Conversation(),[],"Writing").Single().Contains("insufficient")||
            !LearningRows(prefs,new Conversation(),[],"Documents").Single().Contains("2 accepted")||
            LearningRows(prefs,new Conversation(),[],"Coding").Length!=0||
            !RecoverySummary([run],[],2).Contains("2 uncertain MCP markers"))throw new IOException("Learning/recovery dashboard fixture.");
    }
}
public sealed partial class MainWindow
{
    Window? unifiedActivityWindow;
    TabControl? activityTabs;
    Task ShowUnifiedActivity()=>ShowUnifiedActivitySection("Live");
    Task ShowUnifiedActivitySection(string section){
        string[] names=["Live","Recovery","Learning","Resources"];
        int selected=Math.Max(0,Array.IndexOf(names,section));
        if(unifiedActivityWindow!=null){if(activityTabs!=null)activityTabs.SelectedIndex=selected;unifiedActivityWindow.Activate();return Task.CompletedTask;}
        var dlg=UtilityWindow("Unified activity monitor",1040,750);unifiedActivityWindow=dlg;dlg.MinWidth=700;dlg.MinHeight=520;
        var state=EvidenceText("");var jobs=new ListBox{Height=100};var events=new ListBox{MinHeight=240};
        var research=new ListBox{MinHeight=120};var coding=new ListBox{MinHeight=120};var note=EvidenceText("");
        var recovery=EvidenceText("");var agentRuns=new ListBox{MinHeight=120};var learning=new ListBox{MinHeight=300};var evaluationHistory=new ListBox{MinHeight=180};var taskBenchmarkHistory=new ListBox{MinHeight=120};
        var learningFilter=new ComboBox{ItemsSource=new[]{"All metrics","Research","Writing","Coding","Documents","Other roles"},SelectedIndex=0};
        var resources=EvidenceText("Select Refresh resources to measure current memory. No model is loaded.");
        string previous="",savedScope=NotebookScope();
        ResearchRun[] savedResearch=[];RegressionReport[] savedReports=[];
        void Learning(){
            var rows=ActivityOverview.LearningRows(preferences,current,savedResearch,learningFilter.SelectedItem?.ToString()??"All metrics");
            learning.ItemsSource=rows.Length==0?new[]{"No saved evidence for this category yet. Complete independent measured runs to accumulate evidence."}:rows;
        }
        void Live(){
            var active=store.Chats.FirstOrDefault(c=>c.Id==session.Running);
            string ram=ResourceReader.Ram() is {} memory?$"{(memory.Total-memory.Used)/1048576:N0} MiB free RAM":"RAM unavailable";
            string scope=NotebookScope();if(!string.Equals(scope,savedScope,StringComparison.OrdinalIgnoreCase)){savedScope=scope;savedResearch=[];research.ItemsSource=null;agentRuns.ItemsSource=null;evaluationHistory.ItemsSource=null;Saved();}
            state.Text=$"{(busy||sendingRequest?"LocalDesk busy":"LocalDesk idle")} | {ram} | queue {(queueEnabled?"enabled":"paused")} ({session.Pending.Count} pending)"+Environment.NewLine+(active==null?"No active queued task.":"Queued task running: "+active.Title)+" | Current chat: "+current.Title;
            var queue=session.Pending.Select(id=>store.Chats.FirstOrDefault(c=>c.Id==id)).Where(c=>c!=null).Select(c=>c!.Title+" | "+c.Model).ToArray();
            var recent=current.Activity.TakeLast(70).Reverse().Select(a=>$"{a.Time:HH:mm:ss} | {a.Kind} | "+AgentDiscussion.Clip(a.Text,450)).ToArray();
            string key=current.Id+"|"+string.Join("|",queue)+"|"+string.Join("|",recent);
            if(key!=previous){jobs.ItemsSource=queue;events.ItemsSource=recent;previous=key;}
        }
        void Saved(){
            try{
                savedResearch=ResearchWorkflow.Read(store.Root,NotebookScope());
                savedReports=RegressionHistory.Read(store.Root,true);
                var researchRows=ActivityOverview.ResearchRows(savedResearch);
                research.ItemsSource=researchRows.Length==0?new[]{"No research checkpoints in the current scope."}:researchRows;
                var unfinished=savedReports.Where(r=>!r.Complete).ToArray();
                var codingRows=ActivityOverview.CodingRows(unfinished);
                coding.ItemsSource=codingRows.Length==0?new[]{"No saved incomplete benchmark reports."}:codingRows;
                int uncertain=McpCallJournal.CountPending(store.Root);
                var agents=AgentTaskGraph.Read(store.Root,NotebookScope());
                var evaluations=AgentFeedback.History(agents);
                evaluationHistory.ItemsSource=evaluations.Length==0?new[]{"No completed specialist evaluations in this scope."}:evaluations;
                var benchmarkRows=TaskSpecialistBenchmark.Read(store.Root).Take(20).Select(r=>r.ToString()).ToArray();
                taskBenchmarkHistory.ItemsSource=benchmarkRows.Length==0?new[]{"No completed writing or reasoning benchmark reports."}:benchmarkRows;
                agentRuns.ItemsSource=agents.Length==0?new[]{"No saved specialist workflows in this scope."}:agents.Select(r=>r.ToString()).ToArray();
                recovery.Text=ActivityOverview.RecoverySummary(savedResearch,savedReports,uncertain)+" | "+agents.Count(r=>r.Status!="Complete")+" unfinished specialist workflows";
                Learning();
                note.Text="Saved data refreshed "+DateTime.Now.ToString("HH:mm:ss")+". Incomplete checkpoints are not running jobs.";
            }catch(Exception e){note.Text="Saved history unavailable: "+AdaptiveIntelligence.ClipReason(e.Message);}
        }
        async Task Open(Func<Task> action){
            if(busy||sendingRequest){note.Text="Finish or cancel the current run first.";return;}
            dlg.Close();await action();
        }
        var refreshResources=Button("Refresh resources",null);
        refreshResources.Click+=async(_,_)=>{
            refreshResources.IsEnabled=false;
            try{
                using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var ram=ResourceReader.Ram();var gpu=(await ResourceReader.Gpus(ct.Token)).FirstOrDefault();
                if(ram is not {} memory||gpu==null){resources.Text="RAM or GPU telemetry unavailable; fit is not verified.";return;}
                long free=(long)((memory.Total-memory.Used)/1048576),vram=gpu.TotalMiB-gpu.UsedMiB;
                resources.Text=$"Measured {DateTime.Now:HH:mm:ss} | RAM {free:N0} MiB free | VRAM {vram:N0} MiB free"+Environment.NewLine+
                    BasaltMemoryPolicy.Describe("Low memory",16384,free,vram)+Environment.NewLine+
                    BasaltMemoryPolicy.Describe("Fixed KV (experimental)",16384,free,vram)+Environment.NewLine+
                    $"Research startup minimum: {WorkflowRam.Minimum(preferences.WorkflowStartupRamMiB,4):N0} MiB. Coding benchmark startup minimum: {WorkflowRam.Minimum(preferences.WorkflowStartupRamMiB,preferences.BenchmarkRamReserveGiB):N0} MiB.";
            }catch(Exception e){resources.Text="Telemetry unavailable: "+AdaptiveIntelligence.ClipReason(e.Message);}
            finally{refreshResources.IsEnabled=true;}
        };
        learningFilter.SelectionChanged+=(_,_)=>Learning();
        var refreshLearning=Button("Refresh learning evidence",(_,_)=>Saved());
        var livePanel=new StackPanel{Spacing=5,Children={EvidenceText("Pending queue"),jobs,Button("Open queue controls",(_,_)=>ShowQueue()),EvidenceText("Current chat activity (latest 70 events)"),events}};
        var recoveryPanel=new StackPanel{Spacing=5,Children={recovery,EvidenceText("Uncertain markers are installation-wide; no arguments or results are displayed here. Open the original project and exact tool arguments to review a marker. Clearing a marker never runs a tool."),
            Button("Open project MCP tools",async(_,_)=>await Open(ShowProjectTools)),EvidenceText("Research checkpoints in current scope"),research,Button("Open research workflow",async(_,_)=>await Open(ShowResearchWorkflow)),
            EvidenceText("Incomplete coding benchmark reports (compile/static only)"),coding,Button("Open benchmarks / resume",async(_,_)=>await Open(ShowQualityBenchmark)),EvidenceText("Saved specialist workflows (not active jobs)"),agentRuns,Button("Open specialist workflows / resume",async(_,_)=>await Open(ShowSpecialists))}};
        var learnPanel=new StackPanel{Spacing=5,Children={EvidenceText("Historical observations. Digest/context-specific evidence is not a combined intelligence score or proof of factual accuracy. Current model identity is checked when routing."),learningFilter,refreshLearning,learning,Button("Open model benchmarks",async(_,_)=>await Open(ShowQualityBenchmark)),
            EvidenceText("Writing and reasoning benchmark history (objective fixtures only)"),taskBenchmarkHistory,Button("Run writing / reasoning benchmarks",async(_,_)=>await Open(ShowTaskSpecialistBenchmarks)),
            EvidenceText("Scoped workflow evaluation history (model assessments and explicit user feedback are separate)"),evaluationHistory,Button("Open specialist workflows / rate completed work",async(_,_)=>await Open(ShowSpecialists))}};
        var resourcePanel=new StackPanel{Spacing=6,Children={resources,refreshResources,Button("Open Basalt / Inkling settings",async(_,_)=>await Open(ShowBasalt)),Button("Find a model that fits",async(_,_)=>await Open(ShowModelFit)),Button("Open performance center",async(_,_)=>await Open(ShowPerformanceCenter))}};
        TabItem Tab(string name,Control panel)=>new(){Header=name,Content=new ScrollViewer{Content=panel}};
        activityTabs=new TabControl{ItemsSource=new[]{Tab("Live",livePanel),Tab("Recovery",recoveryPanel),Tab("Learning",learnPanel),Tab("Resources",resourcePanel)},SelectedIndex=selected};
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),Margin=new Thickness(10),RowSpacing=6};
        var header=new StackPanel{Spacing=5,Children={state,note,Button("Refresh saved checkpoints and evidence",(_,_)=>Saved())}};
        layout.Children.Add(header);Grid.SetRow(activityTabs,1);layout.Children.Add(activityTabs);
        var footer=Button("Close",(_,_)=>dlg.Close());Grid.SetRow(footer,2);layout.Children.Add(footer);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};timer.Tick+=(_,_)=>Live();
        dlg.Closed+=(_,_)=>{timer.Stop();unifiedActivityWindow=null;activityTabs=null;};
        dlg.Content=layout;Live();Saved();timer.Start();dlg.Show(this);return Task.CompletedTask;
    }
}
