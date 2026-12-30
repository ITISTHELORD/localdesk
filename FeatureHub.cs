using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
namespace LocalDesk;
public sealed partial class MainWindow
{
    async Task ShowFeatureHub(){
        if(busy||sendingRequest)return;
        var dialog=UtilityWindow("Workspace hub",1000,760);
        dialog.MinWidth=700;dialog.MinHeight=500;
        Func<Task>? chosen=null;
        var header=new StackPanel{Spacing=5};
        header.Children.Add(new TextBlock{Text="Workspace hub",FontSize=26,FontWeight=FontWeight.SemiBold});
        header.Children.Add(EvidenceText(current.Title+" | "+ShownModel(current)+" | "+(NotebookScope().Length>0?"Project selected":"Personal workspace")));
        header.Children.Add(EvidenceText("Open the workspaces below, or use Ctrl+K to search every action. Opening a workspace does not start inference or execute a tool."));
        var overview=EvidenceText("");
        try{
            var research=ResearchWorkflow.Read(store.Root,NotebookScope());
            var reports=RegressionHistory.Read(store.Root,true);
            int uncertain=McpCallJournal.CountPending(store.Root);
            overview.Text=$"WORKSPACE STATUS  |  {session.Pending.Count} queued  |  {research.Count(r=>r.Stage!="Complete")} saved research checkpoints  |  {reports.Count(r=>!r.Complete)} incomplete benchmark reports  |  {(uncertain<0?"MCP status unavailable":uncertain+" uncertain MCP markers")}";
        }catch(Exception e){overview.Text="Saved status unavailable: "+AdaptiveIntelligence.ClipReason(e.Message);}
        header.Children.Add(overview);
        var tiles=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),RowDefinitions=new RowDefinitions("Auto,Auto,Auto"),ColumnSpacing=12,RowSpacing=12};
        void Card(int row,int col,string heading,string description,params (string Name,Func<Task> Run,bool Enabled)[] actions){
            var stack=new StackPanel{Spacing=9};
            stack.Children.Add(new TextBlock{Text=heading,FontSize=18,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap});
            stack.Children.Add(EvidenceText(description));
            foreach(var a in actions){
                var button=Button(a.Name,(_,_)=>{chosen=a.Run;dialog.Close();});
                button.IsEnabled=a.Enabled;button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Left;
                stack.Children.Add(button);
            }
            var card=new Border{Child=stack,Padding=new Thickness(15),CornerRadius=new CornerRadius(10),Background=Brush("#222B34")};
            Grid.SetRow(card,row);Grid.SetColumn(card,col);tiles.Children.Add(card);
        }
        bool project=NotebookScope().Length>0;
        bool local=!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;
        Card(0,0,"Research & knowledge","Plan approved searches, resume analysis, review exact source excerpts.",
            ("Research workflow",ShowResearchWorkflow,true),("Research notebook",ShowResearchNotebook,true),("Ask a document folder",AskDocuments,true),("Show Sources / Evidence Library",ShowSources,true),("Manuscript continuity",ShowManuscriptContinuity,true),("Writer's Space",ShowWriterWorkspace,true));
        Card(0,1,"Learning & model quality","Separate measured writing, coding, document and research evidence. Compilation is not behavioral testing.",
            ("Learning evidence",()=>ShowUnifiedActivitySection("Learning"),true),("Coding benchmarks and resume",ShowQualityBenchmark,local),("Writing / reasoning benchmarks",ShowTaskSpecialistBenchmarks,local),("Find a model that fits",ShowModelFit,true));
        Card(1,0,"Recovery & activity","Inspect pending work and uncertain calls. Review any uncertain outcome before approving a retry."+(project?"":" Select a specific project to open MCP tools."),
            ("Recovery overview",()=>ShowUnifiedActivitySection("Recovery"),true),("Project MCP tools",ShowProjectTools,project),("Application update and recovery",ShowReleaseMaintenance,true));
        Card(1,1,"Models & resources","Review engine settings and resource limits. Basalt's runtime fit is not a GPU validation result.",
            ("Resource readiness",()=>ShowUnifiedActivitySection("Resources"),true),("Basalt / Inkling settings",ShowBasalt,true),("Live RAM and GPU memory",()=>{ShowMemory();return Task.CompletedTask;},true),("Performance center",ShowPerformanceCenter,true),("Model status and performance",ShowModelStatusPanel,true));
        Card(2,0,"Projects & agents","Manage projects, queued work and specialist collaboration.",
            ("Projects",ManageProjects,true),("Project profiles",ShowProjectProfile,true),("Run queue",()=>{ShowQueue();return Task.CompletedTask;},true),("Specialist workflow",ShowSpecialists,true));
        Card(2,1,"Tools & preferences","Discover all available actions, local skills and settings.",
            ("All commands / Ctrl+K",ShowCommands,true),("Local skill library",ShowSkillLibrary,true),("Settings",Preferences,true));
        var stack=new StackPanel{Spacing=14,Margin=new Thickness(20),Children={header,tiles,Button("Close",(_,_)=>dialog.Close())}};
        dialog.Content=new ScrollViewer{Content=stack};
        dialog.KeyDown+=(_,e)=>{if(e.Key==Avalonia.Input.Key.K&&e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)){chosen=ShowCommands;dialog.Close();e.Handled=true;}};
        await dialog.ShowDialog(this);
        if(chosen!=null)await chosen();
    }
}
