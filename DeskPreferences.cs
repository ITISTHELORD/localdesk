using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace LocalDesk;

public sealed partial class MainWindow
{
    List<LocalModel> ModelChoices(string? preferred, string noPreference)
    {
        List<LocalModel> choices = [new("", noPreference, ""), .. installedModels];
        if (!string.IsNullOrEmpty(preferred) && choices.All(item => item.Id != preferred))
            choices.Add(LocalModel.FromTag(preferred));
        return choices;
    }

    async Task Preferences()
    {
        if (busy || sendingRequest) return;
        var dialog = UtilityWindow("LocalDesk settings", 650, 680);
        var theme = new ComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedItem = preferences.Theme };
        var textSize = new NumericUpDown { Minimum = 13, Maximum = 24, Value = ChatTextSize, FormatString = "0" };
        var activityVisible = new CheckBox { Content = "Show activity pane", IsChecked = preferences.ShowActivity };
        var oraDefault = new CheckBox { Content = "Start with Glimmer Ora, DFlash and Pi in Project agent", IsChecked = preferences.DefaultOraWorkflow };
        var agentDefault = new CheckBox { Content = "Start new chats in Project agent mode", IsChecked = preferences.StartInAgent };
        var startup = new CheckBox { Content = "Load a model at startup", IsChecked = preferences.LoadModelAtStartup };
        var alerts = new CheckBox { Content = "Show Windows notifications for background runs", IsChecked = preferences.RunNotifications };
        var tokenGuard = new CheckBox { Content = "Shorten repeated file results (Token Guard)", IsChecked = preferences.ReduceDuplicateReads };
        var automaticRouting = new CheckBox { Content = "Automatically choose a model on the first request of new chats", IsChecked = preferences.AutoRouteNewChats };
        var automaticHandoff = new CheckBox { Content = "Try another model once after a project run fails", IsChecked = preferences.AutomaticModelHandoff };
        var effort=new ComboBox{ItemsSource=SmartInference.Modes,SelectedItem=preferences.DefaultEffortMode};
        var collaboration=new ComboBox{ItemsSource=AgentDiscussion.Modes,SelectedItem=preferences.DefaultCollaborationMode};
        var reviewer=new CheckBox{Content="Enable Gemma 4 reviewer for new project chats when installed",IsChecked=preferences.DefaultPeerReview};
        var tester=new CheckBox{Content="Enable Qwen 9B test specialist for new project chats when installed",IsChecked=preferences.DefaultTestReview};
        var repair=new CheckBox{Content="Reasoning escalation for approved repairs",IsChecked=preferences.DefaultEscalateRepair};
        var retry=new CheckBox{Content="Retry empty chat responses with supported reasoning",IsChecked=preferences.DefaultEscalateChat};
        var teams=new CheckBox{Content="Allow Intelligent mode to consult specialist models",IsChecked=preferences.IntelligentTeams};
        var applyCurrent=new CheckBox{Content="Also apply these intelligence preferences to the current chat (keeps files, history and token profile)"};
        var recommended=Button("Restore recommended intelligence defaults",(_,_)=>{effort.SelectedItem="Intelligent";collaboration.SelectedItem="Collaborative";automaticRouting.IsChecked=automaticHandoff.IsChecked=reviewer.IsChecked=tester.IsChecked=repair.IsChecked=retry.IsChecked=teams.IsChecked=true;});
        var folder = new TextBox { Text = preferences.Folder, PlaceholderText = "Default project folder" };
        var keepAlive=new NumericUpDown{Minimum=0,Maximum=120,Increment=5,Value=Math.Clamp(preferences.ModelKeepAliveMinutes,0,120)};
        var startupRam=new NumericUpDown{Minimum=6000,Maximum=16000,Increment=500,Value=Math.Clamp(preferences.WorkflowStartupRamMiB,6000,16000),FormatString="0"};
        var benchmarkReserve=new NumericUpDown{Minimum=2,Maximum=8,Increment=1,Value=Math.Clamp(preferences.BenchmarkRamReserveGiB,2,8),FormatString="0"};
        var ram = new NumericUpDown { Minimum = 0, Maximum = 4096, Increment = 1, Value = preferences.ModelRamGiB, FormatString = "0.##" };
        var vram = new NumericUpDown { Minimum = 0, Maximum = 1024, Increment = 1, Value = preferences.ModelVramGiB, FormatString = "0.##" };
        var choices = ModelChoices(preferences.DefaultModel, "First installed model");
        var defaultModel = new ComboBox { ItemsSource = choices, SelectedItem = choices.First(item => item.Id == (preferences.DefaultModel ?? "")) };
        var note = EvidenceText("");
        var picker = Button("Browse…", async (_, _) =>
        {
            var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Default project folder" });
            if (picked.Count > 0) folder.Text = picked[0].TryGetLocalPath();
        });
        var advanced = new StackPanel { Spacing = 8, Children = { tokenGuard, EvidenceText("Ollama model retention (minutes; 0 releases after chat replies)"),keepAlive,EvidenceText("Coding benchmark minimum available RAM (GiB; 2 is less conservative, 4 recommended if Windows becomes unstable). Only affects running coding regressions, not model loading or Basalt."),benchmarkReserve,EvidenceText("Workflow startup free RAM (MiB; 7000 default, 9000 conservative). Effective minimum is also at least 1 GiB above the running reserve. Coding and research only; Basalt unchanged."),startupRam,EvidenceText("Model RAM budget (GiB)"), ram,
            EvidenceText("Model VRAM budget (GiB)"), vram,
            EvidenceText("Use 0 to turn off a budget. LocalDesk checks Ollama’s reported allocation after loading and unloads an over-budget model before it can start the task. Loading can briefly use more memory.") } };
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 10, Children = {
            new TextBlock { Text = "Appearance", FontSize = 21 }, EvidenceText("Theme"), theme,
            EvidenceText("Chat text size"), textSize, activityVisible,
            new TextBlock { Text = "New chats", FontSize = 21 }, oraDefault,
            EvidenceText("DFlash runs when memory allows. A saved project model takes priority."),
            EvidenceText("Standard chat model"), defaultModel,
            agentDefault, EvidenceText("Default project folder"), folder, picker, startup, alerts, automaticRouting, automaticHandoff,
            new TextBlock{Text="Intelligence defaults",FontSize=21},EvidenceText("Reasoning effort for new chats"),effort,teams,EvidenceText("Project-agent collaboration"),collaboration,reviewer,tester,repair,retry,applyCurrent,recommended,
            new Expander { Header = "Advanced and memory budgets", Content = advanced }, note } };
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Button("Cancel", (_, _) => dialog.Close()));
        row.Children.Add(Button("Save", (_, _) =>
        {
            var path = folder.Text?.Trim() ?? "";
            if (agentDefault.IsChecked == true && (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)))
            {
                note.Text = "Choose an existing folder for new Project agent chats.";
                return;
            }
            preferences.Theme = theme.SelectedItem as string ?? "System";
            preferences.ChatTextSize = (int)(textSize.Value ?? 16);
            preferences.DefaultOraWorkflow = oraDefault.IsChecked == true;
            preferences.StartInAgent = agentDefault.IsChecked == true;
            preferences.LoadModelAtStartup = startup.IsChecked == true;
            preferences.RunNotifications = alerts.IsChecked == true;
            preferences.ReduceDuplicateReads = tokenGuard.IsChecked == true;
            preferences.AutoRouteNewChats = automaticRouting.IsChecked == true;
            preferences.AutomaticModelHandoff = automaticHandoff.IsChecked == true;
            preferences.DefaultEffortMode=effort.SelectedItem as string??"Intelligent";preferences.DefaultCollaborationMode=collaboration.SelectedItem as string??"Off";preferences.DefaultPeerReview=reviewer.IsChecked==true;preferences.DefaultTestReview=tester.IsChecked==true;preferences.DefaultEscalateRepair=repair.IsChecked==true;preferences.DefaultEscalateChat=retry.IsChecked==true;preferences.IntelligentTeams=teams.IsChecked==true;
            if(applyCurrent.IsChecked==true){CaptureDraft();RecommendedDefaults.ApplyChat(current,preferences,installedModels,!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true,ollamaReady);Save();}
            preferences.WorkingFolder = path;
            preferences.DefaultModel = defaultModel.SelectedItem is LocalModel selected && selected.Id.Length > 0 ? selected.Id : null;
            preferences.WorkflowStartupRamMiB=Math.Clamp((int)(startupRam.Value??WorkflowRam.DefaultMiB),6000,16000);
            preferences.BenchmarkRamReserveGiB=Math.Clamp((int)(benchmarkReserve.Value??2),2,8);
            preferences.ModelRamGiB = ram.Value ?? 0;
            preferences.ModelVramGiB = vram.Value ?? 0;
            ollama.MemoryBudget = new(preferences.ModelRamGiB, preferences.ModelVramGiB);
            preferences.ModelKeepAliveMinutes=(int)(keepAlive.Value??10);ollama.KeepAliveMinutes=preferences.ModelKeepAliveMinutes;
            loadedModel = null;
            ApplyAppearance();
            ToggleActivity(activityVisible.IsChecked == true);
            preferences.Save(store.Root);
            Show(current);
            dialog.Close();
            status.Text = "Settings saved.";
        }));
        panel.Children.Add(row);
        dialog.Content = new ScrollViewer { Content = panel };
        await dialog.ShowDialog(this);
    }
}
