using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace LocalDesk;
public sealed partial class MainWindow {
    void TaskStatus(string text){
        if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(()=>{if(busy)TaskStatus(text);});return;}
        scopeHint.Text=text;ToolTip.SetTip(scopeHint,text);SetMiniPhase(text);
    }
    void ShowWorkLine(){
        if(!QwenProjectDraft||current.FromPhone||busy||!string.IsNullOrWhiteSpace(input.Text))return;
        if(AgentSteps.Previous(current,current.Messages.Count) is not {} work)return;
        scopeHint.Text="Task  ·  "+work.Line()+"  ›";
        ToolTip.SetTip(scopeHint,"View task, checks and restore options\n"+work.Next);
    }
    async Task WorkDetails(){
        var owner=current;
        var reply=owner.Messages.LastOrDefault();
        if(!QwenProjectDraft||owner.FromPhone||reply?.Work is not {} work||work.Chat!=owner.Id||
            reply.ProjectUsed!=owner.Project)return;
        var dialog=UtilityWindow("Task details",650,590);
        var body=new StackPanel{Spacing=10,Margin=new Thickness(22)};
        void Section(string title,string value){
            if(string.IsNullOrWhiteSpace(value))return;
            body.Children.Add(MenuLabel(title));body.Children.Add(EvidenceText(value));
        }
        Section("Goal",work.Goal);
        Section("Approach",work.Port?"Compare the old and new implementations, check callers and verify parity.":"Locate relevant code, check callers and verify the result.");
        Section("Steps",string.Join("\n",work.Stages.Select((s,i)=>(i<work.Completed?"✓ ":"○ ")+s)));
        Section("Earlier change",work.PriorEdit);
        Section("Inspected or indexed",string.Join("\n",work.Sources));
        Section("Changed in the copy",string.Join("\n",work.Changed));
        Section("Checks",work.Check+"\n"+work.Detail);
        Section("Next",work.Next);
        bool canRestore=owner.AutonomousCopy&&work.Restorable;
        var actions=new WrapPanel{ItemSpacing=8,LineSpacing=6};
        actions.Children.Add(Button("Close",(_,_)=>dialog.Close(false)));
        if(canRestore)actions.Children.Add(Button("Restore before this turn…",(_,_)=>dialog.Close(true)));
        body.Children.Add(actions);
        dialog.Content=new ScrollViewer{Content=body};
        if(!await dialog.ShowDialog<bool>(this)||!canRestore)return;
        bool Ready()=>current==owner&&!busy&&!sendingRequest&&owner.Messages.LastOrDefault()==reply&&
            !HasDraft&&session.Running==null&&session.Pending.Count==0&&RunJournal.Load(store.Root,owner.Id)==null;
        if(!Ready())throw new IOException("Finish or dismiss the pending run and save or clear any draft before restoring.");
        var point=new CopyCheckpoint(store.Root,owner,reply);
        var paths=point.Preview();
        var ask=UtilityWindow("Restore working copy",600,440);
        ask.Content=new ScrollViewer{Content=new StackPanel{Spacing=12,Margin=new Thickness(22),Children={
            MenuLabel("Undo the last request and reply?"),
            EvidenceText("Restore the listed source files in this copy and move the last exchange to a local recovery backup. Applied changes in the original project and build outputs stay as they are."),
            EvidenceText(string.Join("\n",paths)),
            new WrapPanel{ItemSpacing=8,Children={Button("Cancel",(_,_)=>ask.Close(false)),Button("Restore copy and chat",(_,_)=>ask.Close(true),"#284345")}}
        }}};
        if(!await ask.ShowDialog<bool>(this))return;
        if(!Ready())throw new IOException("Workspace changed. Check the current chat.");
        _=new WorkingCopy(owner,store.Root);
        point.Undo(Save);
        agent.Dispose();Show(owner);RefreshHistory();RefreshScopeHint();
        AddActivity("restore","Restored "+paths.Length+" file(s) and the conversation before the last request.");
        status.Text="Restored working copy and chat. The original project was left alone.";
    }
    async Task<CheckChoice?> ApproveChecks(Conversation owner,CopyCheckpoint point,CancellationToken ct){
        _=new WorkingCopy(owner,store.Root);
        string? target=null;
        if(owner.LastCopyBuild is {} prior&&ProjectBrief.Resolve(owner.Project,prior.Target) is {} previous&&IsBuildProject(previous))target=previous;
        if(target==null){
            var choices=Directory.EnumerateFiles(owner.Project).Where(IsBuildProject).Take(2).ToArray();
            if(choices.Length==1)target=choices[0];
        }
        while(true){
            ct.ThrowIfCancellationRequested();
            if(owner!=current||closingWorkspace||owner.FromPhone)return null;
            if(target==null){
                var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{
                    Title="Select a trusted project in the copy, or cancel to skip checks",
                    SuggestedStartLocation=await StorageProvider.TryGetFolderFromPathAsync(owner.Project),
                    FileTypeFilter=[new FilePickerFileType("Rust or .NET project"){Patterns=["Cargo.toml","*.csproj","*.fsproj","*.vbproj","*.sln","*.slnx"]}]});
                if(files.Count!=1)return null;
                target=files[0].Path.LocalPath;
            }
            if(!IsBuildProject(target)||WorkspaceScope.RelativeFile(owner.Project,target)==null||WorkspaceScope.HasReparsePoint(target))
                throw new IOException("Select a trusted manifest inside this working copy.");
            var recipes=await Task.Run(()=>CopyRepairs.Recipes(owner.Project,ct),ct);
            var spec=CopyBuild.Command(target);
            string test=ProjectEvidence.IsCargo(target)?"cargo test --locked --offline --manifest-path "+target:
                "dotnet test "+target+" -c Release --no-build --no-restore --nologo --logger trx --results-directory <local test results>";
            var dialog=UtilityWindow("Check this change",675,505);
            var repair=new CheckBox{Content="Allow one focused repair and repeat these checks once",IsChecked=true};
            bool change=false;
            dialog.Content=new ScrollViewer{Content=new StackPanel{Spacing=12,Margin=new Thickness(22),Children={
                MenuLabel("Build and test this working copy?"),
                EvidenceText(string.Join("\n",point.Preview().Select(x=>x[(x.IndexOf('·')+1)..].Trim()))),
                EvidenceText(Path.GetFileName(spec.Command)+" "+string.Join(" ",spec.Args)+"\n"+test),
                EvidenceText("Run only trusted code. Builds and tests run as your Windows user with access outside the copy. .NET may restore packages. Skipping keeps the edits for review."),
                repair,EvidenceText("Repair is limited to one replacement in a changed implementation file. Approval ends with this request."),
                new WrapPanel{ItemSpacing=8,Children={Button("Skip checks",(_,_)=>dialog.Close(false)),Button("Change project…",(_,_)=>{change=true;dialog.Close(false);}),Button("Build and test",(_,_)=>dialog.Close(true),"#284345")}}
            }}};
            using var registration=ct.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close(false);}));
            bool yes=await dialog.ShowDialog<bool>(this);
            ct.ThrowIfCancellationRequested();
            if(change){target=null;continue;}
            if(!yes||owner!=current||closingWorkspace)return null;
            point.Preview();
            return new(target,recipes,repair.IsChecked==true);
        }
    }
}