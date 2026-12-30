using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
public sealed record ProjectPlanItem(string Task,bool Done=false,string? Evidence=null);
internal static class ProjectPlan
{
    internal static List<ProjectPlanItem> Parse(string text)=>text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Take(20)
        .Select(s=>new ProjectPlanItem(s.StartsWith("[x] ",StringComparison.OrdinalIgnoreCase)||s.StartsWith("[ ] ")?s[4..]:s,s.StartsWith("[x] ",StringComparison.OrdinalIgnoreCase)))
        .Where(x=>x.Task.Length>0&&x.Task.Length<=500).ToList();
    internal static string Format(IEnumerable<ProjectPlanItem> items)=>string.Join("\n",items.Select(x=>(x.Done?"[x] ":"[ ] ")+x.Task));
    internal static void Check(){var p=Parse("[x] Inspect\n[ ] Verify");if(p.Count!=2||!p[0].Done||p[1].Done||Format(p)!="[x] Inspect\n[ ] Verify")throw new Exception("Project plan check failed.");}
}
public sealed partial class MainWindow
{
    async Task EditProjectPlan()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Persistent project checklist",750,560);
        var edit=new TextBox{Text=ProjectPlan.Format(current.Plan),AcceptsReturn=true,MinHeight=300,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
        var note=EvidenceText("One task per line. [ ] pending, [x] reviewed complete. Up to 20 items. LocalDesk sends this checklist to the project agent on future requests and keeps it with this chat. Only mark an item complete after reviewing its evidence.");
        var goal=new TextBox{Text=input.Text??"",PlaceholderText="Describe the project goal for a suggested checklist",AcceptsReturn=true,MinHeight=80};
        var suggest=Button("Suggest checklist with local model",null);bool planning=false;
        var save=Button("Save checklist",(_,_)=>{current.Plan=ProjectPlan.Parse(edit.Text??"");Save();dlg.Close();});
        suggest.Click+=async(_,_)=>{
            if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true){note.Text="Choose a local Ollama model for suggestions.";return;}
            if(string.IsNullOrWhiteSpace(goal.Text)){note.Text="Enter the goal.";return;}
            planning=true;suggest.IsEnabled=save.IsEnabled=false;note.Text="Planning with the local model…";
            try{
                using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(3));var answer=new System.Text.StringBuilder();
                var draft=new Conversation{Model=current.Model,ContextTokens=current.ContextTokens,OutputTokens=Math.Min(1024,current.OutputTokens),Messages=[new ChatMessage{Text="Draft a project checklist for the goal below. Output only 3 to 10 short lines, each prefixed [ ] . Include verification and avoid assuming any step is complete. Do not execute anything.\nGoal: "+goal.Text}]};
                await ollama.Load(draft.Model,ct.Token,draft.ContextTokens);loadedModel=null;await ollama.Chat(draft,s=>answer.Append(s),ct.Token);
                var tasks=ProjectPlan.Parse(answer.ToString()).Where(x=>!x.Task.StartsWith("```")).Select(x=>x with{Done=false}).ToList();
                if(tasks.Count==0)throw new IOException("Model returned no usable checklist.");
                edit.Text=ProjectPlan.Format(tasks);note.Text="Suggested tasks are unverified. Review and edit before saving.";
            }catch(Exception e){note.Text=e.Message;}
            finally{planning=false;suggest.IsEnabled=save.IsEnabled=true;}
        };
        dlg.Closing+=(_,e)=>{if(planning)e.Cancel=true;};
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,goal,suggest,edit,save,Button("Cancel",(_,_)=>dlg.Close())}}};
        await dlg.ShowDialog(this);
    }
}
