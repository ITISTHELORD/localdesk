using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
namespace LocalDesk;

public sealed partial class MainWindow
{
    readonly TextBlock scopeHint=new(){VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,
        TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,Foreground=Brush("#AFC9BA"),Margin=new Thickness(10,0)};
    readonly Button endSpeech=Button("Stop dictation",null);
    Button toolsMenu=null!,composeMenu=null!,folderMenu=null!;
    static TextBlock MenuLabel(string label)=>new(){Text=label,FontWeight=FontWeight.SemiBold,FontSize=12,
        Foreground=Brush("#B8D6CF"),Margin=new Thickness(8,6,0,4)};
    static Button Popup(string caption,Control panel,string hint,PlacementMode placement=PlacementMode.TopEdgeAlignedLeft){
        var button=Button(caption,null,"#293440");
        var flyout=new Flyout{Placement=placement,Content=new ScrollViewer{MaxHeight=460,Content=panel,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        button.Flyout=flyout;
        ToolTip.SetTip(button,hint);
        // Keep selectors and disclosure controls usable inside the menu.
        panel.AddHandler(Avalonia.Controls.Button.ClickEvent,(_,e)=>{
            if(e.Source is Button b&&b is not ToggleButton&&b.Flyout==null)flyout.Hide();
        },Avalonia.Interactivity.RoutingStrategies.Bubble,true);
        return button;
    }
    Button WorkspaceTools(Button commands,Button remove){
        StackPanel Column(string label,params Control[] choices){
            var group=new StackPanel{Spacing=3,Width=194};
            group.Children.Add(MenuLabel(label));
            foreach(var item in choices)group.Children.Add(item);
            return group;
        }
        queueMenu=WorkspaceNav("Run queue",(_,_)=>ShowQueue());
        unloadButton=WorkspaceNav("Unload model",async(_,_)=>await UnloadModel());
        var left=Column("Workspace",commands,WorkspaceNav("Workspace hub",async(_,_)=>await ShowFeatureHub()),
            writerNav,WorkspaceNav("Projects",async(_,_)=>await ManageProjects()),queueMenu,
            WorkspaceNav("Mini-window",(_,_)=>ShowMiniWindow()),MenuLabel("Chats"),
            WorkspaceNav("Browse history",async(_,_)=>await BrowseHistory()),pinChat,remove);
        var right=Column("Models",WorkspaceNav("Manage models",async(_,_)=>await ManageModels()),
            unloadButton,WorkspaceNav("Performance center",async(_,_)=>await ShowPerformanceCenter()),
            WorkspaceNav("Model setup",async(_,_)=>await ShowModelSetup()),residencyText,MenuLabel("Connection"),connection,
            MenuLabel("Getting started"),DailyButton("Import sources…",ImportSources),DailyButton("Inspect an app…",InspectDesktopApp),
            WorkspaceNav("Try a sample project",(_,_)=>OpenSample()),libraryOverview);
        var panel=new StackPanel{Orientation=Orientation.Horizontal,Spacing=14,Children={left,right}};
        var menu=Popup("Tools  ▴",panel,"Models, projects, chat actions and more · Ctrl+K for quick actions");
        menu.HorizontalAlignment=HorizontalAlignment.Stretch;
        menu.HorizontalContentAlignment=HorizontalAlignment.Center;
        return menu;
    }

    Button ProjectFolderMenu(){
        var workflow=DailyButton("Agent & workflow…",WorkflowOptions);
        var make=DailyButton("Make working copy",BeginWorkCopy);
        var build=DailyButton("Build copy…",BuildWorkingCopy);
        var taskInfo=DailyButton("Task details…",WorkDetails);
        var choose=Button("Choose folder",async(_,_)=>await Browse());
        var recent=EvidenceText("");
        var setup=new WrapPanel{ItemSpacing=6,LineSpacing=4,Children={
            Button("Build check…",async(_,_)=>await ChooseBuildCheck()),
            Button("Run setup…",async(_,_)=>await ConfigureRun())}};
        var panel=new StackPanel{Width=458,Spacing=6,Children={MenuLabel("Working folder"),project,
            new WrapPanel{ItemSpacing=6,LineSpacing=4,Children={choose,DailyButton("Open folder",RevealWorkFolder),
                DailyButton("Teach project…",TeachProject),workflow,make,build,taskInfo}},recent,setup}};
        var menu=Popup("Choose folder",panel,"Choose a working folder or configure project checks",PlacementMode.BottomEdgeAlignedLeft);
        var name=new TextBlock{MaxWidth=350,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=13};
        menu.Content=name;menu.Background=Brush("#1C2732");
        void Label(){
            choose.IsVisible=current.BranchFolder==null;
            workflow.IsVisible=QwenProjectDraft&&!current.FromPhone;
            make.IsVisible=QwenProjectDraft&&current.BranchFolder==null&&!current.FromPhone;
            build.IsVisible=QwenProjectDraft&&current.AutonomousCopy&&!current.FromPhone;
            taskInfo.IsVisible=QwenProjectDraft&&!current.FromPhone&&current.Messages.LastOrDefault()?.Work?.Chat==current.Id;
            setup.IsVisible=!current.AutonomousCopy;
            recent.IsVisible=current.AutonomousCopy&&current.LastCopyBuild!=null;
            recent.Text=current.LastCopyBuild is {} check?"Last build · "+check.Summary():"";
            var path=project.Text?.Trim()??"";
            var folder=Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            name.Text=(folder.Length==0?"Choose project":(current.AutonomousCopy?"Copy   /   ":"Project   /   ")+folder)+"   ▾";
            ToolTip.SetTip(menu,(path.Length==0?"Choose a working folder":path)+"\nFolder and run settings");
        }
        menu.Click+=(_,_)=>Label();
        project.TextChanged+=(_,_)=>Label();Label();
        return menu;
    }
    void RefreshScopeHint(){
        bool projectMode=current.Mode=="agent";
        compareCopy.IsVisible=projectMode&&current.AutonomousCopy;
        compareCopy.IsEnabled=!busy;
        scopeHint.IsVisible=projectMode;
        if(!projectMode||busy&&QwenProjectDraft)return;
        var draft=input.Text?.Trim()??"";
        var prior=current.Messages.LastOrDefault(m=>m.Role=="assistant");
        bool editing=QwenProjectDraft?DailyProject.WantsCopyEdit(draft,prior):EditRunOutcome.ExpectsChanges(draft,prior is {ProjectUsed:not null}&&(prior.ExpectedEdits||prior.VerifiedFiles.Count>0));
        if(!(QwenProjectDraft&&qwenExcerpts.Count>0)&&(ProjectAudit.IsAudit(draft)||ProjectAudit.IsNamedHostReview(draft)||
            AttachmentAudit.CanReview(draft,pendingFiles,pendingImages.Count)))editing=false;
        scopeHint.Text=draft.Length==0?"":QwenProjectDraft&&current.GlimmerProject&&current.OraProject&&string.IsNullOrWhiteSpace(project.Text)?"Text only · no folder":editing?(QwenProjectDraft&&!current.FromPhone&&(current.BranchFolder==null||current.AutonomousCopy)?"Edit in copy":"Edit request"):"Read-only request";
        ToolTip.SetTip(scopeHint,"Estimated from this message. Say what to change explicitly, for example “Update the heading in README.md”. Attachments stay read-only.");
        ShowWorkLine();
    }
}