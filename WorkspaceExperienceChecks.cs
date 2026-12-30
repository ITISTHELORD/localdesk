using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LocalDesk;

public sealed partial class MainWindow
{
    internal static MainWindow CreateWorkspaceCheck(string directory, IClassicDesktopStyleApplicationLifetime app, bool agentCheck = false,bool rustCheck=false)
    {
        var root = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        var data = new ChatStore(root);
        new DeskSettings { WorkingFolder = root, StartInAgent = agentCheck, RunNotifications = false,DefaultEffortMode="Manual",AutoRouteNewChats=false,AutomaticModelHandoff=false,DefaultCollaborationMode="Off",DefaultPeerReview=false,DefaultTestReview=false,DefaultEscalateRepair=false,DefaultEscalateChat=false }.Save(root);
        var model = new WorkspaceCheckModel();
        var window = new MainWindow(true, new OllamaClient(model), data) { ShowInTaskbar = false };
        var report = Path.Combine(directory, rustCheck?"project-211-ui-result.txt":agentCheck ? "agent-answer-ui-result.txt" : "workspace-ui-result.txt");
        window.Opened += async (_, _) =>
        {
            try
            {
                if(rustCheck)await window.CheckProject211(model);
                else if (agentCheck) await window.CheckAgentAnswerRecovery(model);
                else await window.CheckWorkspace(model);
                File.WriteAllText(report, rustCheck?"PASS: project controls, Cargo recheck, bounded repair, read-only request. Qwen4 pack present = "+Qwen4BasaltPreset.Available():agentCheck ? "PASS: bundled Cline recovered a reasoning-only reply and marked an empty retry incomplete."
                    : "PASS: workspace, queue, rich chat, result review, chat approvals, project presets, investigation checkpoints, workspace hub, recovery and learning tabs.");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(report, error.ToString());
                app.Shutdown(1);
            }
        };
        return window;
    }

    async Task CheckAgentAnswerRecovery(WorkspaceCheckModel backend)
    {
        foreach (var recover in new[] { true, false })
        {
            NewChat();
            backend.AgentRequests.Clear();
            backend.ProduceFinalAnswer = recover;
            input.Text = "Explain whether the evidence supports the requested conclusion.";
            await Send();
            var result = current.Messages.LastOrDefault();
            Require(backend.AgentRequests.Count == 2 && !backend.AgentRequests[1].ContainsKey("tools") &&
                backend.AgentRequests[1]["think"]?.GetValue<bool>() == false,
                "The agent did not make exactly one tool-free retry: " + status.Text);
            Require(result?.Successful == recover && (recover
                ? result.Text.Contains("The evidence was inconclusive — no action yet.", StringComparison.Ordinal) &&
                    result.SummaryFromRun && result.Summary?.Contains("No file changes were verified", StringComparison.Ordinal) == true
                : result.PauseReason?.Contains("without a visible final answer", StringComparison.Ordinal) == true),
                "LocalDesk did not report the actual outcome: " + result?.Summary);
            if (recover)
            {
                Show(current);
                var card = (StackPanel)((Border)messageCards[result!.Marker]).Child!;
                Require(card.Children.OfType<Expander>().Any(panel => panel.Header is "Model response" && panel.IsExpanded),
                    "A saved project answer was hidden behind its run summary.");
            }
        }

        NewChat();
        backend.AgentRequests.Clear();
        backend.ProduceFinalAnswer = true;
        input.Text = "Please add an option to the Firefox extension.";
        await Send();
        var edit = current.Messages.Last();
        Require(!edit.Successful && edit.VerifiedFiles.Count == 0 &&
            edit.EvidenceNote?.Contains(EditRunOutcome.NoVerifiedChanges, StringComparison.Ordinal) == true,
            "A finished edit response without verified changes was marked successful: " + status.Text);

        NewChat();
        backend.AgentRequests.Clear();
        backend.ProduceFinalAnswer = false;
        backend.IncludeAlternatives = true;
        await RefreshModels();
        preferences.AutomaticModelHandoff = true;
        preferences.ModelVramGiB = 8;
        preferences.Profiles[LocalModel.Large.Id] = new(16384, 4096, false);
        preferences.Profiles[LocalModel.Gemma.Id] = new(16384, 4096, false);
        input.Text = "Explain whether the evidence is sufficient.";
        await Send();
        var attempts = current.Messages.Where(message => message.Role == "assistant").ToList();
        Require(attempts.Count == 2 && attempts[0].RunModel == LocalModel.Fast.Id &&
            attempts[1].RunModel != attempts[0].RunModel && attempts[1].RetryOf == attempts[0].Marker &&
            current.Activity.Count(entry => entry.Kind == "handoff") == 1,
            "Automatic handoff should run only once and retain the first attempt: " + status.Text);
    }

    async Task CheckProject211(WorkspaceCheckModel backend)
    {
        if(Qwen4BasaltPreset.Available()){
            await Qwen4BasaltPreset.VerifyRuntime(CancellationToken.None);
            NewChat();SyncMainModelPicker();
            Require(model.Items.Cast<LocalModel>().Any(m=>m.Id==QwenProjectSession.Id),"Missing Qwen4 in Project agent");
            SelectQwenProject();
            Require(current.QwenProject&&!current.AutoRoute&&((LocalModel?)model.SelectedItem)?.Id==QwenProjectSession.Id,"Qwen4 not selected");
        }
        foreach(string variant in new[]{"repair","bounded","readonly"}){
            NewChat();
            backend.AgentRequests.Clear();
            backend.RustFixture=variant;
            var root=Path.Combine(store.Root,"cargo-"+variant);
            Directory.CreateDirectory(Path.Combine(root,"src"));
            File.WriteAllText(Path.Combine(root,"src","lib.rs"),"pub fn value() -> u32 { \"bad\" }\n");
            File.WriteAllText(Path.Combine(root,"Cargo.toml"),"[workspace]\n\n[package]\nname=\"ldprobe\"\nversion=\"0.1.0\"\nedition=\"2021\"\n");
            File.WriteAllText(Path.Combine(root,"Cargo.lock"),"version = 4\n\n[[package]]\nname = \"ldprobe\"\nversion = \"0.1.0\"\n");
            project.Text=root;
            CommitProject();
            var entry=Projects.Remember(root);
            entry.ApproveProjectEdits=true;
            entry.ApproveConfiguredChecks=true;
            Projects.Save();
            var dialog=ChooseBuildCheck();
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            var menu=(StackPanel)OwnedWindows.Single(w=>w.Title=="Build check").Content!;
            menu.Children.OfType<CheckBox>().Single().IsChecked=true;
            menu.Children.OfType<Button>().Single(b=>Equals(b.Content,"Use this folder’s Cargo.toml")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await dialog;
            Require(current.BuildProject==Path.Combine(root,"Cargo.toml")&&current.AutoRepairBuild,"Wrong build settings");
            current.TimeLimitMinutes=1;
            input.Text=variant=="readonly"?"Explain this function.":"Fix the type mismatch in src/lib.rs to return 42.";
            await Send();
            var result=current.Messages.Last();
            string detail=variant+" "+status.Text+" attempts="+result.RepairAttempts+" exit="+result.BuildCheck?.ExitCode+" requests="+backend.AgentRequests.Count+" "+result.PauseReason;
            File.AppendAllText(Path.Combine(store.Root,"report.txt"),detail+"\n");
            if(variant=="repair"){
                Require(result.Successful&&result.RepairAttempts==1&&result.BuildCheck?.ExitCode==0&&result.VerifiedFiles.Count==1,detail);
                Require(backend.AgentRequests.Skip(1).Any(x=>x.ToJsonString().Contains("E0308")),"Missing compiler feedback");
            }else if(variant=="bounded")Require(!result.Successful&&result.RepairAttempts==2&&result.BuildCheck is {ExitCode:not 0}&&backend.AgentRequests.Count==3,detail);
            else Require(result.RepairAttempts==0&&backend.AgentRequests.Count==1,detail);
        }
    }

    async Task CheckWorkspace(WorkspaceCheckModel backend)
    {
        Require(current.Mode == "chat" && !projectBar.IsVisible && !reviewLatest.IsVisible, "A fresh chat unexpectedly opened Project agent.");
        var sourceChat = current;
        SyncMainModelPicker();
        Require(model.Items.Cast<LocalModel>().Any(m=>m.Id==BasaltPickerId),"Basalt missing from main picker.");
        Require(!availableModels.Any(m=>m.Id==BasaltPickerId)&&!installedModels.Any(m=>m.Id==BasaltPickerId),"Backend selector leaked into model catalog.");
        var fallback=sourceChat.Model;
        sourceChat.PreferBasalt=true;SyncMainModelPicker();
        Require((model.SelectedItem as LocalModel)?.Id==BasaltPickerId&&SelectedModel.Id==fallback&&sourceChat.Model==fallback,"Basalt changed fallback model.");
        sourceChat.PreferBasalt=false;SyncMainModelPicker();

        var originalResource=basaltResourceProfile;
        var originalContext=sourceChat.BasaltContext;
        var opening=ShowBasalt(isolatedFixture:true);
        try{
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            for(int i=0;i<200&&!opening.IsCompleted&&!OwnedWindows.Any(w=>w.Title?.StartsWith("Basalt",StringComparison.Ordinal)==true);i++)
                await Task.Delay(50);
            var modal=OwnedWindows.Single(w=>w.Title?.StartsWith("Basalt",StringComparison.Ordinal)==true);
            try{
                var presetPanel=(StackPanel)((ScrollViewer)modal.Content!).Content!;
                var presets=presetPanel.Children.OfType<ComboBox>().Single(b=>b.Items.Cast<object>().Contains(BasaltPolicy.CpuOffload));
                var serverContext=presetPanel.Children.OfType<ComboBox>().Single(b=>b.Items.Cast<object>().Contains(65536));
                Require(Equals(presets.SelectedItem,originalResource),"Basalt changed the default preset.");
                presets.SelectedItem=BasaltPolicy.CpuOffload;
                Require(Equals(serverContext.SelectedItem,8192)&&!serverContext.IsEnabled&&basaltResourceProfile==BasaltPolicy.CpuOffload&&
                    DeskSettings.Load(store.Root).BasaltResourcePolicy==BasaltPolicy.CpuOffload&&sourceChat.BasaltContext==originalContext,
                    "8K preset selection, context lock, persistence, or original chat context failed.");
                presets.SelectedItem=originalResource;
                Require(serverContext.IsEnabled&&basaltResourceProfile==originalResource,"Leaving 8K did not restore normal controls.");
            }finally{modal.Close();}
        }finally{await opening.WaitAsync(TimeSpan.FromSeconds(10));}
        var previousDefaults=preferences;
        preferences=new DeskSettings();
        var recommendedChat=NewConversation();
        Require(recommendedChat.EffortMode=="Intelligent"&&recommendedChat.AutoRoute&&recommendedChat.CollaborationMode=="Collaborative"&&recommendedChat.TestSpecialistModel==LocalModel.Fast.Id&&recommendedChat.EscalateRepair,"Recommended defaults were not used for a fresh chat.");
        preferences=previousDefaults;store.Chats.Remove(recommendedChat);store.Save();
        var fixture = Projects.Remember(Path.Combine(store.Root, "saved-project"));
        Directory.CreateDirectory(fixture.Folder);
        fixture.Model = LocalModel.Large.Id;
        fixture.Instructions = "Use the existing project conventions.";
        OpenSavedProject(fixture);
        Require(current.Project == fixture.Folder && current.Mode == "agent" && current.Model == fixture.Model &&
            Projects.Find(current.Project)?.Instructions == fixture.Instructions, "Opening a saved project lost its model or instructions.");
        var originalWorkspaceChat=current; input.Text="unsent project workspace draft";CaptureDraft();PersistWorkspace(includeChats:true);
        var anotherWorkspaceChat=NewConversation();Show(anotherWorkspaceChat);
        OpenSavedProject(fixture,resumeWorkspace:true);
        Require(ReferenceEquals(current,originalWorkspaceChat)&&input.Text=="unsent project workspace draft","Project resume did not restore the last chat and its draft.");
        store.Chats.Remove(anotherWorkspaceChat);store.Save();RefreshHistory();
        input.Text="";CaptureDraft();
        File.WriteAllText(Path.Combine(fixture.Folder,"manifest.json"),"""{"manifest_version":2,"content_security_policy":"script-src 'self'","browser_specific_settings":{"gecko":{"id":"fixture@example.test"}}}""");
        current.PeerReviewerModel=LocalModel.Fast.Id;
        current.TestSpecialistModel=LocalModel.Fast.Id;
        current.CollaborationMode="Collaborative";
        backend.AgentRequests.Clear();
        var originalModel=current.Model;
        current.PreferBasalt=true;RestoreBackendChoice(current);SyncMainModelPicker();
        Require((model.SelectedItem as LocalModel)?.Id==BasaltPickerId&&current.Model==originalModel,"Project Basalt selection lost fallback.");
        // A folder reference remains read-only even with the native Basalt tool route.
        ImportFiles([fixture.Folder]);
        input.Text="Implement improvements";
        int beforeAudit=current.Messages.Count;
        await Send();
        Require(current.Messages.Count==beforeAudit&&backend.AgentRequests.Count==0&&(status.Text??"").Contains("read-only"),"Basalt folder edit was dispatched.");
        pendingFiles.Clear();attachments.Children.Clear();CaptureDraft();
        current.PreferBasalt=false;RestoreBackendChoice(current);SyncMainModelPicker();
        input.Text="What improvements would you make to this extension?";
        await Send();
        var audit=current.Messages.Last();
        Require(audit.ReadOnlyAudit&&audit.Successful&&audit.VerifiedFiles.Count==0&&backend.AgentRequests.Count==0&&
            !audit.PeerReviewRequired&&!audit.TestReviewRequired&&audit.Text.Contains("Existing CSP")&&
            audit.Summary!.Contains("No project files written or extracted"),"Read-only audit dispatched an agent or misreported the result: "+status.Text);
        Require(Directory.GetFiles(fixture.Folder).Length==1,"Audit wrote project files.");
        string fixtureManifest=Path.Combine(fixture.Folder,"manifest.json");
        var beforeFeatureAudit=File.ReadAllBytes(fixtureManifest);
        Directory.CreateDirectory(Path.Combine(fixture.Folder,".git"));
        trustedToolChats.Add(current.Id);
        foreach(var preferBasalt in new[]{false,true}){
            current.PreferBasalt=preferBasalt;
            int activityBefore=current.Activity.Count;
            input.Text=ProjectAudit.FeatureReviewExample;
            await Send();
            var featureAudit=current.Messages.Last();
            Require(featureAudit.ReadOnlyAudit&&featureAudit.Successful&&featureAudit.RunModel==null&&
                featureAudit.Text.Contains("Existing CSP")&&!featureAudit.Text.Contains("### Git history")&&
                current.Activity.Skip(activityBefore).All(e=>e.Kind!="tool")&&backend.AgentRequests.Count==0&&
                current.PreferBasalt==preferBasalt&&trustedToolChats.Contains(current.Id)&&
                (!preferBasalt||featureAudit.Text.Contains("Model advisory skipped")),
                "Feature request left the read-only path or changed backend/approval: "+featureAudit.Text);
        }
        Require(beforeFeatureAudit.SequenceEqual(File.ReadAllBytes(fixtureManifest))&&Directory.GetFiles(fixture.Folder).Length==1,"Feature review changed project files.");
        current.PreferBasalt=false;RestoreBackendChoice(current);SyncMainModelPicker();
        var attachedChat=NewConversation();Show(attachedChat);mode.SelectedIndex=0;
        current.PreferBasalt=false;RestoreBackendChoice(current);SyncMainModelPicker();
        ImportFiles([fixture.Folder]);
        Require(pendingFiles.Count==1&&pendingFiles[0].IsFolder&&string.IsNullOrEmpty(pendingFiles[0].StoredPath),"Folder not attached as a reference.");
        input.Text="Implement improvements";
        int beforeFolder=current.Messages.Count;
        await Send();
        Require(current.Messages.Count==beforeFolder&&backend.AgentRequests.Count==0&&(status.Text??"").Contains("Folder attachments"),"Folder edits were not blocked.");
        input.Text="What improvements would you make to this extension?";
        await Send();
        Require(current.Messages.Last() is {ReadOnlyAudit:true,Successful:true} folderReply&&folderReply.Text.Contains("Existing CSP")&&folderReply.VerifiedFiles.Count==0&&current.Messages[^2].Files.Single().IsFolder,"Chat folder audit did not complete.");
        ImportFiles([Path.Combine(fixture.Folder,"manifest.json")]);
        input.Text="What improvements would you make to this extension?";
        await Send();
        Require(current.Messages.Last() is {ReadOnlyAudit:true,Successful:true} manifestReply&&manifestReply.Text.Contains("Manifest-only review")&&manifestReply.Summary!.Contains("native audit")&&backend.AgentRequests.Count==0,"Manifest attachment audit did not complete.");
        Require(Directory.GetFiles(fixture.Folder).Length==1,"Attachment review wrote project files.");

        miniResult=null;
        OpenSample();
        Require(File.Exists(Path.Combine(current.Project, "README.md")) && current.AcceptanceCheck?.Kind == "Text present" &&
            input.Text?.Contains("LocalDesk sample completed", StringComparison.Ordinal) == true,
            "The sample project did not open with a practice task and a check.");
        Show(sourceChat);
        preferences.Theme = "Dark";
        preferences.ChatTextSize = 20;
        ApplyAppearance();
        Require(input.FontSize == 20 && ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark, "Appearance settings did not apply.");
        preferences.Theme = "Light";
        ApplyAppearance();
        Require(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light, "The light theme did not apply.");
        ShowMiniWindow();
        var monitor=miniWindow??throw new InvalidOperationException("The mini-window did not open.");
        Require(monitor.Update().State==MiniRunState.Idle&&monitor.Topmost&&monitor.Owner==null,"The mini-window is not an independent pinned monitor.");
        SetBusy(true);
        Require(workingHighlight.IsVisible && workingHighlight.IsIndeterminate && runState.Text == "Working", "The activity highlight or run status did not start.");
        SetMiniPhase("Checking fixture");
        Require(monitor.Update() is {State:MiniRunState.Working,Phase:"Checking fixture",Elapsed:not null},"The mini-window lost its active phase or timer.");
        var approval=UtilityWindow("Fixture approval",380,220);
        var approvalReview=ShowRunApproval(approval);
        Require(monitor.IsVisible&&monitor.Update().State==MiniRunState.Waiting&&runState.Text=="Needs your approval","The approval state was missing from the workspace or mini-window.");
        OpenMiniDestination(false);
        Require(approval.IsVisible,"The mini-window lost the approval dialog.");
        approval.Close(false);
        await approvalReview;
        SetBusy(false);
        Require(!workingHighlight.IsVisible && !workingHighlight.IsIndeterminate, "The activity highlight kept running while idle.");
        var source = current;
        var path = Path.Combine(store.Root, "fixture.txt");
        File.WriteAllText(path, "workspace evidence");
        input.Text = "A saved draft";
        ImportFiles([path]);
        CaptureDraft();
        ToggleActivity(true);
        workspace.ColumnDefinitions[2].Width = new GridLength(365);
        SaveActivityWidth();
        PersistWorkspace(includeChats: true);
        var saved = new ChatStore(store.Root).Chats.Single(c => c.Id == source.Id);
        var layoutState = WorkspaceSession.Load(store.Root);
        Require(saved.Draft == "A saved draft" && saved.DraftFiles.Single().SourcePath == path &&
            layoutState.ChatId == source.Id && layoutState.ActivityWidth == 365, "Workspace did not persist the draft and divider.");
        NewChat();
        Show(source);
        Require(input.Text == saved.Draft && pendingFiles.Single().SourcePath == path, "Draft or attachment did not restore.");

        mode.SelectedIndex = 0;
        current.ContextTokens = 8192;
        input.Text = "First queued request";
        EnqueueDraft();
        var first = store.Chats.Single(c => c.Id == session.Pending.Single());
        input.Text = "Second queued request";
        current.ContextTokens = 12288;
        current.Model = LocalModel.Large.Id;
        EnqueueDraft();
        var second = store.Chats.Single(c => c.Id == session.Pending[1]);
        Require(first.DraftFiles.Count == 1 && second.DraftFiles.Count == 0 && first.Model != second.Model &&
            first.ContextTokens == 8192 && second.ContextTokens == 12288, "Queue did not capture independent settings.");
        Require(WorkspaceSession.Load(store.Root).Pending.SequenceEqual(new[] { first.Id, second.Id }), "Queue order was not persisted.");
        Require(monitor.Update() is {Queued:2,QueuePaused:true},"The mini-window lost the paused queue count.");
        ShowQueue();
        var queueLayout = (Grid)queueWindow!.Content!;
        var queueList = queueLayout.Children.OfType<ListBox>().Single();
        var queueActions = queueLayout.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToList();
        queueList.SelectedIndex = 1;
        queueActions.Single(b => Equals(b.Content, "Move up")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(WorkspaceSession.Load(store.Root).Pending.SequenceEqual(new[] { second.Id, first.Id }), "Move up did not persist queue order.");
        queueActions.Single(b => Equals(b.Content, "Move down")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        queueWindow.Close();
        queueEnabled = true;
        await DrainQueue();
        if (session.Pending.Count > 0) await DrainQueue();
        Require(backend.Prompts.Count == 2 && backend.Prompts[0].Contains("First queued request") &&
            backend.Prompts[0].Contains("workspace evidence") && backend.Prompts[1].Contains("Second queued request") &&
            first.Messages.Last().Successful && second.Messages.Last().Successful && session.Pending.Count == 0, "Queue did not complete both independent requests in order.");

        var rendered = (StackPanel)RenderMarkdown("# Heading\n\n**Bold** and `inline`\n\n```cs\nreturn 42;\n```\n\n| A | B |\n|---|---|\n| 1 | 2 |");
        Require(rendered.Children.Count == 4 && rendered.Children[2] is Border && rendered.Children[3] is Grid, "Markdown did not render heading, prose, code and table.");
        var result = second.Messages.Last();
        Require(monitor.Update() is {State:MiniRunState.Finished,HasResult:true},"The mini-window did not retain the completion.");
        OpenMiniDestination(false);
        Require(!monitor.Update().HasResult&&current==second,"The mini-window did not acknowledge the right result.");
        monitor.Topmost=false;
        monitor.Close();
        Require(!WorkspaceSession.Load(store.Root).MiniTopmost&&miniWindow==null,"The mini-window did not remember its pin setting or close cleanly.");
        Require(ChatMarkdownExport(second).Contains("Second queued request") && ChatMarkdownExport(second).Contains("return 42;"), "Chat export omitted a visible turn.");
        result.ProjectUsed = store.Root;
        result.BuildCheck = new(0, path);
        result.VerifiedFiles.Add(new(path, "Added", "sample change") { AfterSnapshot = path });
        Require(RunReport.Checks(result) == "Build passed", "Independent check badge was incorrect.");
        result.CollaborationState="Round limit reached; unresolved concerns";
        result.AgentMessages.Add(new AgentMessage("Reviewer","Developer","fixture","Unresolved fixture concern","needs_review",DateTime.UtcNow));
        var summary=SummaryCard(result);
        var summaryBody=(StackPanel)summary.Child!;
        var actionRow=summaryBody.Children.OfType<WrapPanel>().FirstOrDefault(w=>w.Children.OfType<Button>().Any(b=>Equals(b.Content,"Review results")));
        Require(actionRow!=null&&actionRow.Orientation==Avalonia.Layout.Orientation.Horizontal,"Result actions are not horizontally wrapping.");
        Require(!summaryBody.Children.OfType<Button>().Any(b=>Equals(b.Content,"Review results")),"Result action is still stacked.");
        Require(summary.Padding.Top<=8,"Summary is not compact.");
        Require(summaryBody.Children.OfType<TextBlock>().First().Text=="RESULT - REVIEW NEEDED","Unresolved concerns were hidden by successful completion.");
        Require(actionRow!.Children.OfType<Button>().Any(b=>Equals(b.Content,"Agent conversation"))&&actionRow.Children.OfType<Button>().Count()>=3,"Agent action was not compacted.");
        // Attach to a real window so Avalonia creates button templates and measures text.
        var layoutFixture=new Window{Width=1050,Height=500,ShowInTaskbar=false,Content=summary};
        try{
            layoutFixture.Show(this);
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            var buttons=actionRow.Children.OfType<Button>().ToArray();
            actionRow.Width=960;
            actionRow.Measure(new Size(960,1000));actionRow.Arrange(new Rect(0,0,960,actionRow.DesiredSize.Height));
            Require(buttons[0].DesiredSize.Width>40&&buttons[0].Bounds.Y==buttons[1].Bounds.Y&&buttons[1].Bounds.X>buttons[0].Bounds.X,"Wide result did not arrange rendered controls horizontally.");
            actionRow.Width=260;
            actionRow.InvalidateMeasure();
            actionRow.Measure(new Size(260,1000));actionRow.Arrange(new Rect(0,0,260,actionRow.DesiredSize.Height));
            Require(buttons.Any(b=>b.Bounds.Y>buttons[0].Bounds.Y),"Narrow result did not wrap rendered controls: "+string.Join("; ",buttons.Select(b=>b.Content+" "+b.Bounds)));
        }finally{layoutFixture.Close();}
        result.AgentMessages.Clear();result.CollaborationState=null;

        var review = ReviewResults(result);
        var reviewWindow = OwnedWindows.Single(w => w.Title == "Review results");
        var panel = (StackPanel)((ScrollViewer)reviewWindow.Content!).Content!;
        var row = panel.Children.OfType<Border>().Single();
        Require(((StackPanel)row.Child!).Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Any(b => Equals(b.Content, "Open diff")), "Verified file has no diff action.");
        reviewWindow.Close();
        await review;

        var palette = ShowCommands();
        if(palette.IsCompleted)await palette;
        var paletteWindow = OwnedWindows.Single(w => w.Title == "Quick actions");
        var layout=(Grid)paletteWindow.Content!;
        var body=layout.Children.OfType<Grid>().Single();
        var lists=body.Children.OfType<ListBox>().ToArray();
        var list=lists[1];
        Require(lists[0].Items.Cast<string>().Contains("Favourites")&&lists[0].Items.Cast<string>().Contains("Knowledge & research"),"Command palette categories missing.");
        Require(list.Items.Cast<string>().Any(label => label.StartsWith("Switch model")) &&
            list.Items.Cast<string>().Contains("Review latest results"), "Palette did not expose model and results actions.");
        var commandSearch=layout.Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
        commandSearch.Text="study library";
        Require(list.Items.Cast<string>().Any(x=>x.Contains("Study library and spaced repetition")),"Study command not searchable.");
        lists[0].SelectedItem="Models & inference";
        commandSearch.Text="saved citations";
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        Require(list.Items.Cast<string>().Any(x=>x.Contains("Research notebook and source review")),"Global task search failed from another category.");
        commandSearch.Text="proficency";
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        Require(list.Items.Cast<string>().Any(x=>x.Contains("Model proficiency benchmark")),"Typo recovery failed.");
        Require(list.ItemTemplate!=null,"Command rows did not receive native detail template.");
        commandSearch.Text="uncertain restart";
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        Require(list.Items.Cast<string>().Any(x=>x.Contains("Workflow recovery overview")),"Recovery command not searchable.");
        commandSearch.Text="cross session writing";
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        Require(list.Items.Cast<string>().Any(x=>x.Contains("Learning evidence")),"Learning command not searchable.");
        commandSearch.Text="show sources";
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        var sourceCommand=list.Items.Cast<string>().Single(x=>x.Contains("Show Sources / Evidence Library"));
        list.SelectedItem=sourceCommand;
        var launch=((StackPanel)((ScrollViewer)body.Children.OfType<Border>().Last().Child!).Content!).Children.OfType<Button>()
            .Single(b=>Equals(b.Content,"Open selected action"));
        await CheckEvidenceLibraryWindow(palette,launch);
        await CheckManuscriptContinuity();

        await CheckDraftContextUi(); await CheckPremiumWorkspaceViewUi();
        ShowQueue();
        var queueTestWindow=OwnedWindows.Single(w=>w.Title=="Run queue");
        var idleCheck=((Grid)queueTestWindow.Content!).Children.OfType<WrapPanel>().Single().Children.OfType<CheckBox>().Single();
        Require(idleCheck.IsChecked!=true,"Idle-only queue must be opt-in.");
        idleCheck.IsChecked=true;
        Require(WorkspaceSession.Load(store.Root).RunOnlyWhenIdle,"Idle gate was not persisted.");
        idleCheck.IsChecked=false;
        queueTestWindow.Close();
        await palette;
        var hub=ShowFeatureHub();
        var hubWindow=OwnedWindows.Single(w=>w.Title=="Workspace hub");
        var hubStack=(StackPanel)((ScrollViewer)hubWindow.Content!).Content!;
        var hubGrid=hubStack.Children.OfType<Grid>().Single();
        Require(hubGrid.Children.OfType<Border>().Count()==6,"Dedicated hub cards missing.");
        Require(hubGrid.Children.OfType<Border>().SelectMany(b=>((StackPanel)b.Child!).Children.OfType<Button>()).Any(b=>Equals(b.Content,"Recovery overview")),"Recovery hub entry missing.");
        hubWindow.Close();await hub;
        await ShowUnifiedActivitySection("Learning");
        Require(activityTabs?.SelectedIndex==2&&activityTabs.Items.Count==4,"Learning tab not selected.");
        await ShowUnifiedActivitySection("Recovery");
        Require(activityTabs?.SelectedIndex==1,"Existing monitor did not select recovery tab.");
        unifiedActivityWindow!.Close();
        Require(unifiedActivityWindow==null&&activityTabs==null,"Monitor did not close cleanly.");
        CheckPremiumWorkspace();
        await CheckSearchApproval();
        await CheckApproveAll();
        await CheckRunSetup();
        var kept=current;var removed=NewConversation();RefreshHistory();
        var menu=ChatHistoryMenu(removed);
        var item=menu.Items.OfType<MenuItem>().Single();
        Require(Equals(item.Header,"Delete chat"),"Chat context menu missing Delete chat.");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        var confirm=OwnedWindows.Single(w=>w.Title=="Delete chat?");
        var delete=(StackPanel)confirm.Content!;
        delete.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b=>Equals(b.Content,"Delete chat")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        Require(current==kept&&!store.Chats.Any(c=>c.Id==removed.Id)&&!new ChatStore(store.Root).Chats.Any(c=>c.Id==removed.Id),"Right-click deletion targeted the wrong chat or did not persist.");
    }

    async Task CheckRunSetup()
    {
        var root=Path.Combine(store.Root,"ProjectSetup");
        Directory.CreateDirectory(root);
        current.Project=root;
        var projectEntry=Projects.Remember(root);
        projectEntry.ApproveProjectEdits=true;
        projectEntry.ApproveConfiguredChecks=true;
        Projects.Save();
        var valid=JsonNode.Parse("""{"path":"file.cs","new_text":"hello"}""")!.AsObject();
        var escape=JsonNode.Parse("""{"path":"../file.cs","new_text":"hello"}""")!.AsObject();
        Require(ReviewProjectPreset("editor",valid,false)&&!ReviewProjectPreset("editor",escape,false)&&
            !ReviewProjectPreset("build check",valid,false)&&ReviewProjectPreset("build check",valid,true),"Project preset exceeded its allowed scope.");
        var checkpoint=new RunCheckpoint{Project=root,Reply="fixture",ReviewBeforeChanges=true,AcceptanceCriteria="Confirm the project still builds."};
        activeCheckpoint=checkpoint;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var waiting=ReviewTool(new("editor",valid.ToJsonString()),timeout.Token);
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        var dialog=OwnedWindows.Single(w=>w.Title=="Review investigation");
        var panel=(StackPanel)((ScrollViewer)dialog.Content!).Content!;
        panel.Children.OfType<TextBox>().Single().Text="First inspect the button handler.";
        panel.Children.OfType<Button>().Single(button=>Equals(button.Content,"Pause here")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(!await waiting&&RunJournal.Load(store.Root,current.Id)?.Steering=="First inspect the button handler.","A paused edit escaped the checkpoint or lost its steering note.");
        activeCheckpoint=null;
        RunJournal.Complete(store.Root,current.Id,checkpoint);
    }

    async Task CheckApproveAll()
    {
        var trusted = current;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var command = new ToolProposal("run_commands", """{"command":"echo fixture"}""");
        var decision = ReviewTool(command, timeout.Token);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        var approval = OwnedWindows.Single(w => w.Title == "Review agent action");
        var actions = ((Grid)approval.Content!).Children.OfType<StackPanel>().Last();
        actions.Children.OfType<Button>().Single(b => Equals(b.Content, "Approve all in this chat"))
            .RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(await decision && await ReviewTool(command, timeout.Token), "Approve all did not remember tool approvals in the selected chat.");
        NewChat();
        Require(!trustedToolChats.Contains(current.Id) && !webSearchPermission.IsVisible, "The new chat inherited tool approval.");
        Show(trusted);
        webSearchPermission.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(!trustedToolChats.Contains(trusted.Id) && !webSearchPermission.IsVisible, "Revocation did not restore individual approvals.");
    }

    async Task CheckSearchApproval()
    {
        var chat = current;
        var action = new ToolProposal(ToolReviewGate.WebFetchTool, """{"requests":[{"url":"https://www.bing.com/search?q=fixture","prompt":"Find relevant articles"}]}""");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var decision = ReviewTool(action, timeout.Token);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        var approval = OwnedWindows.Single(w => w.Title == "Review agent action");
        var buttons = ((Grid)approval.Content!).Children.OfType<StackPanel>().Last();
        buttons.Children.OfType<Button>().Single(b => Equals(b.Content, "Allow searches in this chat"))
            .RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(await decision && await ReviewTool(action, timeout.Token), "Search permission did not apply to the following search.");
        Require(new ChatStore(store.Root).Chats.Single(c => c.Id == chat.Id).AllowWebSearch, "Search permission was not saved with the chat.");
        NewChat();
        Require(!current.AllowWebSearch, "A new chat inherited search permission.");
        Show(chat);
        webSearchPermission.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Require(!chat.AllowWebSearch && !webSearchPermission.IsVisible, "Revocation did not clear search permission.");
    }

    static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    sealed class WorkspaceCheckModel : HttpMessageHandler
    {
        public List<string> Prompts { get; } = [];
        public List<JsonObject> AgentRequests { get; } = [];
        public bool ProduceFinalAnswer { get; set; }
        public bool IncludeAlternatives { get; set; }
        public string? RustFixture { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var response = path switch
            {
                "/api/tags" => IncludeAlternatives
                    ? JsonSerializer.Serialize(new { models = new[] { LocalModel.Fast, LocalModel.Large, LocalModel.Gemma }
                        .Select(model => new { name = model.Id, size = 1L << 30 }) })
                    : "{\"models\":[]}",
                // Make the simulated handoff independent of other programs using the physical GPU.
                "/api/ps" when IncludeAlternatives => JsonSerializer.Serialize(new{models=new[]{
                    new{name=LocalModel.Large.Id,size=3L<<30,size_vram=3L<<30,context_length=16384}}}),
                "/api/ps" => "{\"models\":[]}",
                "/api/show" => "{\"capabilities\":[\"vision\",\"tools\"]}",
                _ => "{}"
            };
            if (path == "/api/chat")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct));
                Prompts.Add(body!["messages"]!.AsArray().Last()!["content"]!.ToString());
                response = JsonSerializer.Serialize(new { message = new { content = "**Done.**\n\n```cs\nreturn 42;\n```" }, done = true, eval_count = 9, prompt_eval_count = 20 });
            }
            if (path == "/v1/chat/completions")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
                AgentRequests.Add(body);
                string Chunk(object delta, string? finish = null) => "data: " + JsonSerializer.Serialize(new
                {
                    id = "fixture-completion", @object = "chat.completion.chunk", model = LocalModel.Fast.Id, created = 1,
                    choices = new[] { new { index = 0, delta, finish_reason = finish } }
                }) + "\n\n";
                if(RustFixture!=null){
                    bool edit=RustFixture=="repair"&&AgentRequests.Count==2;
                    var trial=Chunk(new{role="assistant"})+(edit
                        ?Chunk(new{tool_calls=new[]{new{index=0,id="fix_sample",type="function",function=new{name="editor",arguments=JsonSerializer.Serialize(new{path="src/lib.rs",old_text="\"bad\"",new_text="42"})}}}})
                        :Chunk(new{content="Ready for LocalDesk to check."}))+Chunk(new{},edit?"tool_calls":"stop")+"data: [DONE]\n\n";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(trial, Encoding.UTF8, "text/event-stream") };
                }
                var stream = Chunk(new { role = "assistant" }) + (ProduceFinalAnswer && AgentRequests.Count == 2
                    ? Chunk(new { content = "The evidence was inconclusive — no action yet." }) : Chunk(new { reasoning_content = "Test reasoning without an answer." })) +
                    Chunk(new { }, "stop") + "data: [DONE]\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream, Encoding.UTF8, "text/event-stream") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }
}
