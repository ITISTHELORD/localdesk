using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LocalDesk;

public sealed partial class MainWindow
{
    sealed partial class WriterPage
    {
        readonly WriterStudioStore studio;
        readonly Dictionary<string,string> digests=new(StringComparer.OrdinalIgnoreCase);
        readonly CheckBox Recovery=new(){Content="Recover this manuscript after restart"};
        readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromMilliseconds(650)};
        readonly StackPanel reviewArea=new(){Spacing=8,IsVisible=false};
        readonly Button run=Button("Run on manuscript",null,"#284345");
        readonly Button compare=Button("Compare models",null);
        readonly Button cancel=Button("Cancel",null);
        readonly Button undo=Button("Undo revision",null);
        readonly Button discard=Button("Discard suggestion",null);
        readonly ComboBox opponent=new(){MinWidth=155,MaxWidth=220};
        readonly StackPanel comparisonOptions=new(){Spacing=7,IsVisible=false};
        readonly Button startComparison=Button("Start comparison",null,"#284345");
        Button modelSummary=null!;
        ScrollViewer manuscriptScroll=null!;
        Expander projectTools=null!;
        bool guideOpen,focused,restoring,readyForRecovery,dirty;
        string? padRevision,restoreModel,lastWriterAlias;
        int manuscriptVersion,appliedVersion=-1;
        string? beforeApply;
        CancellationTokenSource? active;
        internal bool GuideControlOpen=>guideOpen;
        internal bool Running=>active!=null;
        internal void Cancel()=>active?.Cancel();
        readonly List<Button> acceptButtons=[];
        readonly List<WriterTrial> trials=[];
        string comparisonId="",testedTask="",originalText="",beforeRun="";
        int selectionStart,selectionLength,testVersion,undoStart,undoLength;
        string? undoScope;
        Dictionary<(string,string),WriterTrial> recentTrials=[];
        string? testedScope;

        Control BuildWritingActions(){
            var actions=new WrapPanel{ItemSpacing=8,LineSpacing=5,Children={run,compare,undo,cancel}};
            cancel.IsVisible=undo.IsVisible=false;
            run.Click+=async(_,_)=>await RunPass(false);
            compare.Click+=(_,_)=>{comparisonOptions.IsVisible=!comparisonOptions.IsVisible;PopulateChallengers();SyncWritingActions();};
            cancel.Click+=(_,_)=>Cancel();
            undo.Click+=(_,_)=>UndoRevision();
            discard.Click+=(_,_)=>{
                if(Running)return;
                trials.Clear();acceptButtons.Clear();reviewArea.Children.Clear();reviewArea.IsVisible=false;
                SyncWritingActions();Brief.Focus();Report("Suggestion dismissed.");
            };
            startComparison.Click+=async(_,_)=>await RunPass(true);
            opponent.SelectionChanged+=(_,_)=>SyncWritingActions();
            var choose=new WrapPanel{ItemSpacing=8,LineSpacing=5,Children={opponent,startComparison}};
            comparisonOptions.Children.Add(Heading("Second model",14));comparisonOptions.Children.Add(choose);
            ToolTip.SetTip(compare,"Compare two sequential replies to the same passage and task.");
            Brief.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.SelectionStartProperty||e.Property==TextBox.SelectionEndProperty)SyncWritingActions();};
            return new StackPanel{Spacing=8,Children={actions,comparisonOptions}};
        }
        void PopulateChallengers(){
            var old=opponent.SelectedItem as WriterWorkspace.Model;
            var options=WriterWorkspace.Models.Where(m=>installed.Contains(m.Id)&&m.Id!=Choice?.Id).ToArray();
            opponent.ItemsSource=options;opponent.SelectedItem=options.FirstOrDefault(m=>m.Id==old?.Id)??options.FirstOrDefault();
        }
        void SyncModelSummary(){
            if(modelSummary==null)return;
            modelSummary.Content=Choice is {} m?$"{m.Name}  ·  {m.Role}  ▾":"Choose writing model  ▾";
            ToolTip.SetTip(modelSummary, modelStatus.Text+" · Open the model guide");
            PopulateChallengers();
        }
        void SyncWritingActions(){
            bool allowed=Stage.IsEnabled&&!Running&&Choice is {} m&&digests.ContainsKey(m.Id)&&desk.basaltEngine==null;
            bool selected=Brief.SelectionStart!=Brief.SelectionEnd;
            run.Content=(TaskType.Name=="Critique only"?"Critique":TaskType.Name is "Draft a scene" or "Outline" or "Brainstorm"?"Generate from":"Revise")+(selected?" selection":" manuscript");
            run.IsEnabled=allowed;compare.IsEnabled=allowed;
            startComparison.IsEnabled=allowed&&opponent.SelectedItem is WriterWorkspace.Model other&&digests.ContainsKey(other.Id);
            cancel.IsVisible=Running;Exercise.IsEnabled=Folder.IsEnabled=Guide.IsEnabled=opponent.IsEnabled=!Running;
            if(modelSummary!=null)modelSummary.IsEnabled=!Running;
            undo.IsVisible=beforeApply!=null&&appliedVersion==manuscriptVersion&&undoScope==scope;
            undo.IsEnabled=discard.IsEnabled=!Running;
            foreach(var b in acceptButtons)b.IsEnabled=!Running&&CanApply();
        }
        internal async Task RunPass(bool pair){
            UpdateScope();SyncWritingActions();
            if(!(pair?startComparison.IsEnabled:run.IsEnabled)||Choice is not {} first||Running)return;
            var models=pair?new[]{first,(WriterWorkspace.Model)opponent.SelectedItem!}:new[]{first};
            var exercise=TaskType;testedTask=exercise.Name;
            beforeRun=Brief.Text??"";
            selectionStart=Math.Min(Brief.SelectionStart,Brief.SelectionEnd);
            selectionLength=Math.Abs(Brief.SelectionEnd-Brief.SelectionStart);
            if(selectionLength==0){selectionStart=0;selectionLength=beforeRun.Length;}
            originalText=beforeRun.Substring(selectionStart,selectionLength);
            if(string.IsNullOrWhiteSpace(originalText)){Report("Select a passage containing text.");return;}
            testVersion=manuscriptVersion;testedScope=scope;
            comparisonId=Guid.NewGuid().ToString("N");trials.Clear();acceptButtons.Clear();reviewArea.Children.Clear();reviewArea.IsVisible=false;
            using var ct=new CancellationTokenSource();
            active=ct;desk.cancellation=ct;desk.SetBusy(true);desk.loadedModel=null;
            try{
                if(lastWriterAlias!=null&&lastWriterAlias!=OllamaClient.RuntimeModel(first.Id)){
                    var live=await ModelUnload.Residents(desk.ollama,ct.Token);
                    if(live.Count==1&&live[0].Name==lastWriterAlias)await ModelUnload.ReleaseExact(desk.ollama,lastWriterAlias,ct.Token);
                }
                lastWriterAlias=null;
                foreach(var m in models){
                    var result=await WriterInference.Run(desk.ollama,m,digests[m.Id],exercise,originalText,desk.preferences.WorkflowStartupRamMiB,pair,Report,ct.Token);
                    ct.Token.ThrowIfCancellationRequested();trials.Add(result);
                    if(!pair)lastWriterAlias=OllamaClient.RuntimeModel(m.Id);
                    RenderResults();
                }
                if(pair){
                    try{studio.SaveTrials(comparisonId,testedTask,trials);RenderGuide(true);}
                    catch(Exception e){Report("Both revisions are ready. Comparison history could not be saved. "+e.Message);return;}
                }
                Report(pair?"Comparison ready. Choose the revision you prefer.":testedTask=="Critique only"?"Feedback ready.":"Review the suggestion before applying it.");
                Dispatcher.UIThread.Post(()=>reviewArea.BringIntoView(new Rect(0,0,Math.Max(1,reviewArea.Bounds.Width),Math.Min(340,Math.Max(1,reviewArea.Bounds.Height)))),DispatcherPriority.Background);
            }catch(OperationCanceledException){Report("Writing run cancelled. Your manuscript is intact.");}
            catch(Exception e){Report("Writing run stopped. "+AdaptiveIntelligence.ClipReason(e.Message));}
            finally{
                active=null;desk.cancellation=null;desk.loadedModel=null;
                if(!desk.closingWorkspace){desk.SetBusy(false);UpdateStage();desk.QueueResidencyRefresh();}desk.FinishClosing();
            }
        }
        bool CanApply()=>manuscriptVersion==testVersion&&testedScope==scope&&Brief.Text==beforeRun&&testedTask!="Critique only";
        void Apply(WriterTrial trial){
            if(Running||!CanApply()){Report("The manuscript or project changed. Run a fresh revision to apply it.");return;}
            string previous=beforeRun;
            Brief.Text=previous.Remove(selectionStart,selectionLength).Insert(selectionStart,trial.Text);
            Brief.SelectionStart=selectionStart;Brief.SelectionEnd=selectionStart+trial.Text.Length;
            beforeApply=previous;appliedVersion=manuscriptVersion;undoStart=selectionStart;undoLength=selectionLength;undoScope=scope;SyncWritingActions();
            Report("Revision applied to the manuscript.");Brief.Focus();
        }
        void UndoRevision(){
            if(Running||appliedVersion!=manuscriptVersion||beforeApply==null||scope!=undoScope)return;
            string original=beforeApply;beforeApply=null;Brief.Text=original;
            Brief.SelectionStart=undoStart;Brief.SelectionEnd=undoStart+undoLength;
            SyncWritingActions();Report("Original passage restored.");
        }
        static Control Passage(string heading,string text){
            return new StackPanel{Spacing=5,Children={Heading(heading,15),new ScrollViewer{MaxHeight=240,
                Content=new SelectableTextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=15}}}};
        }
        void RenderResults(){
            acceptButtons.Clear();reviewArea.Children.Clear();reviewArea.IsVisible=true;
            reviewArea.Children.Add(Heading(trials.Count==2?"Compare revisions":testedTask=="Critique only"?"Reader feedback":"Review suggestion",18));
            var columns=new Grid {ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};
            int col=0;
            if(trials.Count==1){columns.Children.Add(Card(Passage("Original selection",originalText)));col++;}
            else reviewArea.Children.Add(new Expander{Header="Original selection",Content=Passage("Selected passage",originalText)});
            foreach(var trial in trials){
                string name=WriterWorkspace.Models.First(m=>m.Id==trial.Model).Name;
                var metrics=EvidenceText(trial.Metrics);
                ToolTip.SetTip(metrics,"Elapsed time includes loading. Speed uses generated tokens and decode time. Memory is the highest model allocation sampled from Ollama.");
                var panel=new StackPanel{Spacing=7,Children={Passage(name,trial.Text),metrics}};
                if(testedTask!="Critique only"){
                    var accept=Button("Use this revision",(_,_)=>Apply(trial));
                    acceptButtons.Add(accept);panel.Children.Add(accept);
                }
                if(trials.Count==2)panel.Children.Add(Button("Prefer "+name,(_,_)=>{
                    try{studio.Vote(comparisonId,testedTask,trial);RenderGuide(true);Report("Preference saved for "+testedTask+" · "+name);}
                    catch(Exception e){Report("Could not save your preference. "+e.Message);}
                }));
                var card=Card(panel);SetColumn(card,col++);columns.Children.Add(card);
            }
            discard.Content=trials.Count==2?"Discard both suggestions":testedTask=="Critique only"?"Dismiss feedback":"Discard suggestion";
            reviewArea.Children.Add(columns);reviewArea.Children.Add(discard);SyncWritingActions();
        }
        Dictionary<(string,string),int> ReadVotes(string task){
            try{recentTrials=studio.Latest(task);return studio.Counts(task);}catch(Exception e){Report("Writing preferences could not be read. "+e.Message);return new();}
        }
        void InitializeRecovery(){
            restoring=true;
            try{
                if(studio.ReadPad() is {} pad){
                    padRevision=pad.Revision;Recovery.IsChecked=true;Folder.Text=pad.Folder;Brief.Text=pad.Text;
                    int index=Array.FindIndex(WriterWorkspace.Exercises,e=>e.Name==pad.Exercise);
                    Exercise.SelectedIndex=Math.Max(index,0);restoreModel=pad.Model;
                    Report("Recovered your last manuscript.");
                }
            }catch(Exception e){Report("Could not restore the manuscript. "+e.Message);}
            finally{restoring=false;readyForRecovery=true;}
            saveTimer.Tick+=(_,_)=>FlushRecovery();
            Recovery.IsCheckedChanged+=(_,_)=>{
                if(restoring)return;
                try{
                    if(Recovery.IsChecked==true){dirty=true;SaveRecovery();}
                    else{saveTimer.Stop();studio.UpdatePad(padRevision,null);padRevision=null;dirty=false;}
                }catch(Exception e){restoring=true;Recovery.IsChecked=padRevision!=null;restoring=false;Report("Recovery setting could not be saved. "+e.Message);}
            };
        }
        void ScheduleRecovery(){
            if(!readyForRecovery||restoring||Recovery.IsChecked!=true)return;
            dirty=true;saveTimer.Stop();saveTimer.Start();
        }
        void SaveRecovery(){
            if(Recovery.IsChecked!=true||!dirty)return;
            var next=new WriterPad(Brief.Text??"",Folder.Text??"",TaskType.Name,Choice?.Id??restoreModel,Guid.NewGuid().ToString("N"));
            studio.UpdatePad(padRevision,next);padRevision=next.Revision;dirty=false;
        }
        internal void FlushRecovery(){
            saveTimer.Stop();
            try{SaveRecovery();}catch(Exception e){Report("Could not save recovery copy. "+e.Message);}
        }
    }
}
