using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Media.Imaging;

namespace LocalDesk;
public sealed partial class MainWindow
{
    sealed partial class WriterPage
    {
        internal async Task CheckStudio(WriterFixtureApi api,string directory)
        {
            void Check(bool ok,string message){if(!ok)throw new IOException(message+" / "+notice.Text);}
            // Cold-start memory guards are exercised separately. The mock transport represents warmed 8K sessions.
            void WarmNext(WriterWorkspace.Model model)=>api.WarmFixtures.Enqueue(OllamaClient.RuntimeModel(model.Id));
            const string sentence="The lamp was burning.", draft="Before. "+sentence+" After.";
            Exercise.SelectedIndex=Array.FindIndex(WriterWorkspace.Exercises,t=>t.Name=="Tighten prose");
            Brief.Text=draft;
            void Select(){Brief.SelectionStart=8;Brief.SelectionEnd=8+sentence.Length;}
            modelSummary.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Check(GuideControlOpen,"One-click model guide did not open");
            modelSummary.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Select();api.Sequence.Clear();WarmNext(Choice!);
            if(new WriterStudioStore(desk.store.Root).ReadPad()!=null)throw new IOException("Recovery enabled without consent.");
            await RunPass(false);
            Check(trials.Count==1&&trials[0].Rate==24&&trials[0].PeakRam==1073741824L&&trials[0].PeakVram==1073741824L,"Trial metrics missing");
            Check(api.Passages.Last()==sentence&&Brief.Text==draft,"Selected passage isolation");
            Apply(trials[0]);Check(Brief.Text=="Before. The lamp burned. After.","Incorrect span accepted");
            UndoRevision();Check(Brief.Text==draft,"Undo lost original");
            Select();WarmNext((WriterWorkspace.Model)opponent.SelectedItem!);await RunPass(true);
            Check(trials.Count==2&&trials[0].Model!=trials[1].Model,"Two distinct trial models required");
            Check(api.Passages.TakeLast(2).All(p=>p==sentence)&&api.Sequence.TakeLast(6).SequenceEqual(new[]{"load","write","release","load","write","release"}),"Models did not run sequentially");
            Check(studio.Latest("Tighten prose").Count==2&&studio.Latest("Improve dialogue").Count==0,"Comparison measurements were not retained per task");
            var winner=trials[1];
            var button=reviewArea.GetVisualDescendants().OfType<Button>().Last(b=>b.Content?.ToString()?.StartsWith("Prefer ")==true);
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Check(studio.Counts("Tighten prose").GetValueOrDefault((winner.Model,winner.Digest))==1&&studio.Counts("Improve dialogue").Count==0,"Preference scope or duplicate vote");
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            desk.UpdateLayout();
            reviewArea.BringIntoView(new Avalonia.Rect(0,0,Math.Max(1,reviewArea.Bounds.Width),Math.Min(340,Math.Max(1,reviewArea.Bounds.Height))));
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            desk.UpdateLayout();using(var shot=new RenderTargetBitmap(new Avalonia.PixelSize((int)desk.ClientSize.Width,(int)desk.ClientSize.Height))){
                shot.Render((Avalonia.Visual)desk.Content!);shot.Save(Path.Combine(directory,"comparison.png"),new PngBitmapEncoderOptions());}
            Brief.Text="New manuscript";Apply(trials[0]);Check(Brief.Text=="New manuscript","Stale suggestions changed manuscript");
            Check(Equals(discard.Content,"Discard both suggestions"),"Comparison discard unavailable");
            discard.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Check(Brief.Text=="New manuscript"&&!reviewArea.IsVisible&&trials.Count==0,"Discarding suggestions changed manuscript or left review visible");
            Exercise.SelectedIndex=Array.FindIndex(WriterWorkspace.Exercises,t=>t.Name=="Critique only");
            Brief.SelectAll();WarmNext(Choice!);await RunPass(false);Check(trials.Count==1&&!CanApply()&&acceptButtons.Count==0,"Critique was insertable");
            discard.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Check(Brief.Text=="New manuscript"&&!reviewArea.IsVisible,"Dismissing feedback changed manuscript");
            api.FailNext=true;await RunPass(false);Check(trials.Count==0&&Brief.Text=="New manuscript"&&api.Resident==null,"Incomplete generation accepted or leaked");
            Recovery.IsChecked=true;Brief.Text=draft;FlushRecovery();
            var reopened=new WriterPage(desk);
            Check(reopened.Brief.Text==draft&&reopened.Folder.Text==Folder.Text&&reopened.Exercise.SelectedIndex==Exercise.SelectedIndex,"Recovery after reopening");
            reopened.Recovery.IsChecked=false;
            Check(studio.ReadPad()==null,"Disabling recovery did not delete the draft");
        }
    }

    internal static MainWindow CreateStudioLive(string directory,int port,IClassicDesktopStyleApplicationLifetime app)
    {
        if(port<1024||port>65535||port==11434)throw new ArgumentException("Use an isolated Ollama port.");
        var data=new ChatStore(Path.Combine(directory,"session-"+Guid.NewGuid().ToString("N")));
        new DeskSettings{ServerOrigin=$"http://127.0.0.1:{port}",WorkingFolder=data.Root,RunNotifications=false,StartInAgent=false}.Save(data.Root);
        var w=new MainWindow(true,new OllamaClient(),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        w.Opened+=async(_,_)=>{
            string path=Path.Combine(directory,"studio-live.txt");
            try{
                await w.RefreshModels();await w.ShowWriterWorkspace();
                await w.writerPage!.CheckLivePair(path);
                app.Shutdown(0);
            }catch(Exception e){File.AppendAllText(path,"FAIL "+e.Message+"\n");app.Shutdown(1);}
        };
        return w;
    }
    sealed partial class WriterPage
    {
        internal async Task CheckLivePair(string path){
            const string first="gemma4-styletune:12b-q5km",second="wayfarer-2-12b:q5km";
            if(!installed.Contains(first)||!installed.Contains(second)||desk.installedModels.Count!=2)throw new IOException("Unexpected isolated catalog.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if(await ModelUnload.Residents(desk.ollama,timeout.Token) is not {Count:0})throw new IOException("Isolated catalog is busy.");
            Exercise.SelectedIndex=Array.FindIndex(WriterWorkspace.Exercises,t=>t.Name=="Tighten prose");
            Guide.SelectedItem=Guide.ItemsSource!.OfType<ListBoxItem>().Single(x=>((WriterWorkspace.Model)x.Tag!).Id==first);
            opponent.SelectedItem=WriterWorkspace.Models.Single(x=>x.Id==second);
            const string passage="At seven, Nora made her way slowly up the stairs to the lighthouse lamp. She paused for a moment and listened to the rain outside.";
            Brief.Text="Chapter opening. "+passage+" End of chapter.";
            Brief.SelectionStart="Chapter opening. ".Length;Brief.SelectionEnd=Brief.SelectionStart+passage.Length;
            await RunPass(true);
            if(trials.Count!=2||trials.Any(t=>t.Rate is not >0||t.PeakBytes is not >0))throw new IOException(notice.Text??"Incomplete comparison.");
            string old=Brief.Text!;
            Apply(trials[0]);if(Brief.Text!="Chapter opening. "+trials[0].Text+" End of chapter.")throw new IOException("Accepted text mismatch.");
            UndoRevision();if(Brief.Text!=old)throw new IOException("Live undo mismatch.");
            using var check=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if((await ModelUnload.Residents(desk.ollama,check.Token)).Count!=0)throw new IOException("Final resident remains.");
            File.WriteAllText(path,"PASS live comparison, exact selected span, accept, undo, zero resident models after both stages.\n"+
                string.Join("\n",trials.Select(t=>t.Model+" | "+t.Metrics+" | "+t.Text)));
        }
    }

    async Task CheckComposerApproval(){
        var saved=current.Mode;current.Mode="agent";SetBusy(true);requestStreaming=true;
        try{
            ObserveComposerTool("prior","Read scene manifest","completed");
            ObserveComposerTool("now","Reading PlayerController.cs","in_progress");
            if(!agentStrip.IsVisible||!agentPhase.Text!.Contains("PlayerController")||!agentRecent.Text!.Contains("scene manifest"))throw new IOException("Composer did not show actual activity.");
            var dialog=UtilityWindow("Fixture approval",420,220);
            var pending=ReviewToolAtComposer(dialog,"edit selected file",CancellationToken.None);
            if(!approvalActions.IsVisible||!agentPhase.Text!.Contains("edit selected file")||dialog.IsVisible)throw new IOException("Composer approval missing");
            var queued=ReviewToolAtComposer(UtilityWindow("Second fixture",420,220),"second action",CancellationToken.None);
            if(!agentPhase.Text!.Contains("edit selected file"))throw new IOException("Overlapping approval replaced the pending request");
            approvalActions.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            if(!dialog.IsVisible)throw new IOException("Review button did not open the existing decision dialog");
            dialog.Close(ToolApproval.Once);
            if(await pending!=ToolApproval.Once)throw new IOException("Approval result lost");
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            if(!agentPhase.Text!.Contains("second action"))throw new IOException("Queued approval never reached the composer");
            approvalActions.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if(await queued!=ToolApproval.Decline)throw new IOException("Composer decline did not resolve queued approval");
            using var cancel=new CancellationTokenSource();
            var cancelled=ReviewToolAtComposer(UtilityWindow("Cancel fixture",420,220),"test action",cancel.Token);
            cancel.Cancel();
            if(await cancelled!=ToolApproval.Decline||pendingToolReview!=null)throw new IOException("Cancelled approval persisted");
        }finally{requestStreaming=false;current.Mode=saved;SetBusy(false);}
    }
}
