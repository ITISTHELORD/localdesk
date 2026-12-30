using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LocalDesk;

public sealed partial class MainWindow
{
    Button ActivityToggle = null!;
    Control ActivityPanel = null!;
    Control ActivitySplitter = null!;
    double lastActivityWidth = 300;

    void ToggleActivity(bool? visible = null)
    {
        if (workspace.ColumnDefinitions.Count != 3 || ActivityPanel == null) return;
        bool show = visible ?? !preferences.ShowActivity;
        if (!show && ActivityPanel.Bounds.Width >= 220) lastActivityWidth = ActivityPanel.Bounds.Width;
        ActivityPanel.IsVisible = ActivitySplitter.IsVisible = show;
        workspace.ColumnDefinitions[1].Width = new GridLength(show ? 5 : 0);
        workspace.ColumnDefinitions[2].MinWidth = show ? 220 : 0;
        workspace.ColumnDefinitions[2].Width = new GridLength(show ? lastActivityWidth : 0);
        ActivityToggle.Content = show ? "Hide activity" : "Activity";
        preferences.ShowActivity = show; PremiumDockActivityPreferenceChanged();
        if (visible == null) { preferences.Save(store.Root); PersistWorkspace(); }
    }

    void SaveActivityWidth()
    {
        if (!ActivityPanel.IsVisible) return;
        var width = workspace.ColumnDefinitions[2].Width;
        lastActivityWidth = Math.Clamp(width.IsAbsolute ? width.Value : ActivityPanel.Bounds.Width, 220, 700); RefreshPremiumDockLayout();
        PersistWorkspace();
    }

    Button WorkspaceNav(string label, EventHandler<Avalonia.Interactivity.RoutedEventArgs> onClick)
    {
        var button = Button(label, onClick, "#181F27");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Padding = new Thickness(9, 4);
        button.FontSize = 13;
        return button;
    }

    async Task ShowCommands()
    {
        if (busy || sendingRequest) return;
        var dialog = UtilityWindow("Quick actions", 1100, 720);
        dialog.MinWidth=780;dialog.MinHeight=510;
        var actions = new List<(string Label, Func<Task> Run)>
        {
            ("Workspace hub", ShowFeatureHub),
            (WriterName, ShowWriterWorkspace),
            ("Learning evidence",()=>ShowUnifiedActivitySection("Learning")),
            ("Workflow recovery overview",()=>ShowUnifiedActivitySection("Recovery")),
            ("Resource readiness",()=>ShowUnifiedActivitySection("Resources")),
            ("New chat", () => { NewChat(); return Task.CompletedTask; }),
            ("Application update and recovery", ShowReleaseMaintenance),
            ("Browse chat history by date", BrowseHistory),
            ("Create chat history backup", CreateHistoryBackup),
            ("Export this chat as Markdown", () => ExportChat(current, this)),
            ("Attach files", Attach),
            ("Capture desktop screenshot for local AI", ShowDesktopCapture),
            ("Reviewed vision desktop assistant", ShowScreenAssistant),
            ("Offline OCR and scanned PDF analysis", ShowOfflineOcr),
            ("Open reviewed browser workspace", ShowBrowserWorkspace),
            ("Branch current chat", () => BranchChat()),
            ("Apply branch changes", ApplyBranchChanges),
            ("Pin or unpin current chat", () => { TogglePin(); return Task.CompletedTask; }),
            ("Projects", ManageProjects),
            ("Run setup and acceptance checks", ConfigureRun),
            ("Search project files and notes", ShowProjectSearch),
            ("Search the web and add citations", ShowWebSearch),
            ("Open a project folder", OpenProjectFolder),
            ("Model library", () => ManageModels()),
            ("Model connections", ConfigureConnection),
            ("Unload model", async () => await UnloadModel()),
            (nativeServer == null ? "Start native llama.cpp engine" : "Stop native llama.cpp and restore connection", ShowNativeLlama),
            ("Basalt / Inkling 2 Mini (experimental)", ShowBasalt),
            ("Find a model that fits", ShowModelFit),
            ("Automatically tune GPU context profile", TuneGpu),
            ("Edit persistent project checklist", EditProjectPlan),
            ("Run verified project checklist", RunProjectPlan),
            ("Configure project developer and reviewer", ConfigurePeerReview),
            ("View agent conversation", () => ShowAgentDiscussion()),
            ("Inference sampling and presets", ShowSamplingProfiles),
            ("Intelligent inference and adaptive reasoning", ShowSmartInference),
            ("Adaptive intelligence policy", ShowIntelligencePolicy),
            ("Choose best model for draft", RouteDraft),
            (current.AutoRoute ? "Disable automatic routing for this chat" : "Enable automatic routing for this chat", ToggleAutomaticRouting),
            ("Edit local memory", EditDeskMemory),
            ("Long-term memory library", ShowMemoryLibrary),
            ("Compare submission kits", CompareSubmissionKits),
            ("Local skill library", ShowSkillLibrary),
            ("Ask a document folder", AskDocuments), ("Show Sources / Evidence Library", ShowSources),
            ("Manuscript continuity", ShowManuscriptContinuity),
            ("Model status and performance", ShowModelStatusPanel),
            ("Dock model details", ShowPremiumModelDetails),
            ("Inspect draft context", ShowDraftContextInspector),
            ("Private prompt templates", ShowPromptLibrary),
            ("Export a compact run report", ShowCompactRunExport),
            ("Project profiles", ShowProjectProfile),
            ("Preview or undo a reviewed edit run", ShowEditRunUndo),
            ("Saved run tests and replay", ShowRunTestLibrary),
            ("Generate images or videos (ComfyUI)", ShowComfyWorkspace),
            ("Krea 2 Turbo · Generate an image",()=>ShowImageWorkspace(true)),
            ("Manage ComfyUI model library", ManageComfyModels),
            ("Project MCP tools", ShowProjectTools),
            ("Interactive response preview and study flashcards",ShowNativeResponsePreview),
            ("Study library and spaced repetition",ShowStudyLibrary),
            ("Evidence graph and claim review",ShowEvidenceGraph),
            ("Research notebook and source review",ShowResearchNotebook),
              ("Source-grounded research team",ShowGroundedResearchTeam),
              ("Research workflow and agent activity",ShowResearchWorkflow),
              ("Unified activity monitor",ShowUnifiedActivity),
            ("Scenario workshop and decision comparison",ShowScenarioWorkshop),
            ("Offline knowledge library",ShowOfflineKnowledge),
            ("Calculator",ShowCalculator),
            ("Stop reading aloud", () => { StopReading(); return Task.CompletedTask; }),
            ("Offline Whisper voice transcription", ShowWhisper),
            ("Continuous foreground voice conversation", ShowVoiceConversation),
            ("Offline voice settings and spoken replies", VoiceSettings),
            ("Model storage", () => ManageModelStorage(this)),
            ("Compare models", CompareModels),
            ("Benchmark GPU context profiles", ShowGpuBenchmark),
            ("Compare Ollama and llama.cpp engines", CompareEngines),
            ("Benchmark speculative decoding", ShowSpeculativeBenchmark),
            ("Performance center and run metrics", ShowPerformanceCenter),
            ("Model proficiency benchmark", ShowQualityBenchmark),
            ("Writing and reasoning benchmarks",ShowTaskSpecialistBenchmarks),
            ("Discover models for local inference", DiscoverModels),
            ("Review latest answer with a local model", ReviewLastAnswer),
            ("Multi-model specialist workflow", ShowSpecialists),
            ("Run queue", () => { ShowQueue(); return Task.CompletedTask; }),
            ("Open the mini-window", () => { ShowMiniWindow(); return Task.CompletedTask; }),
            ("Settings", Preferences),
            ("Compact context", CompactContext),
            ("Context breakdown and compaction preview", ShowContextInspector),
            ("Live memory", () => { ShowMemory(); return Task.CompletedTask; }),
            ("Show or hide activity", () => { ToggleActivity(); return Task.CompletedTask; })
        };
        if (current.Messages.LastOrDefault(message => message.Summary != null) is { } result)
            actions.Add(("Review latest results", () => ReviewResults(result)));
        var dynamicEntries=new List<PaletteEntry>();
        foreach (var chat in ChatCatalog.Search(store.Chats.Where(c => !session.Pending.Contains(c.Id)), null))
            dynamicEntries.Add(new("chat:"+chat.Id,"Chat — "+chat.Title,"Chats","Open this saved conversation.","chat conversation history",()=>{Show(chat);RefreshHistory();return Task.CompletedTask;}));
        foreach (var entry in Projects.Items.Where(p => Directory.Exists(p.Folder)))
            dynamicEntries.Add(new("project:"+PersistentVectors.Hash(entry.Folder),"Project — "+entry,"Projects & agents","Open this saved project.","workspace folder",()=>{OpenSavedProject(entry,resumeWorkspace:true);return Task.CompletedTask;}));
        foreach (var choice in availableModels)
            dynamicEntries.Add(new("model:"+choice.Id,"Switch model — "+choice.Name,"Models & inference","Select this local model using the existing model switch workflow.","llm inference ollama engine",async () =>
            {
                changing = true;
                model.SelectedItem = choice;
                changing = false;
                await SwitchModel(choice.Id);
            }));
        var state=PaletteState.Read(store.Root);
        bool project=Directory.Exists(current.Project)&&!WorkspaceScope.IsBroad(current.Project,preferences.Folder);
        bool local=!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;
        var entries=actions.Select(a=>CommandPalette.Describe(a.Label,a.Run,project,local)).Concat(dynamicEntries).ToArray();
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),Margin=new Thickness(12)};
        var header=new StackPanel{Spacing=8,Margin=new Thickness(0,0,0,12)};
        header.Children.Add(new TextBlock{Text="Command centre",FontSize=26,FontWeight=FontWeight.SemiBold});
        header.Children.Add(EvidenceText(current.Title+"  |  "+ShownModel(current)+"  |  "+(project?"Project selected":"No specific project selected")));
        header.Children.Add(EvidenceText("Browse features, saved chats, models and projects. Search by task or use the categories."));
        var search=new TextBox{PlaceholderText="Search by action, alias or task (e.g. RAM reserve, OCR, flashcards)",FontSize=17};
        var searchAll=new CheckBox{Content="Search across all categories",IsChecked=true};
        var clearSearch=Button("Clear",(_,_)=>{search.Text="";search.Focus();});
        // Keep the search control a direct child for UI automation and keyboard focus.
        header.Children.Add(search);
        var searchOptions=new WrapPanel{Children={searchAll,clearSearch,
            Button("Learning evidence",(_,_)=>{searchAll.IsChecked=true;search.Text="learning evidence";}),
            Button("Recovery",(_,_)=>{searchAll.IsChecked=true;search.Text="workflow recovery overview";}),
            Button("Benchmarks",(_,_)=>{searchAll.IsChecked=true;search.Text="model proficiency benchmark";})}};header.Children.Add(searchOptions);
        layout.Children.Add(header);
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("205,*,290"),ColumnSpacing=8};Grid.SetRow(body,1);layout.Children.Add(body);
        var categories=new ListBox{ItemsSource=CommandPalette.Categories,SelectedIndex=0};body.Children.Add(categories);
        var list=new ListBox();Grid.SetColumn(list,1);body.Children.Add(list);
        var displayEntries=new Dictionary<string,PaletteEntry>(StringComparer.Ordinal);
        list.ItemTemplate=new FuncDataTemplate<string>((label,_)=>{
            if(label==null||!displayEntries.TryGetValue(label,out var item))return new TextBlock{Text=label??""};
            var row=new StackPanel{Spacing=2,Margin=new Thickness(3,3)};
            row.Children.Add(new TextBlock{Text=(state.Favorites.Contains(item.Id)?"★ ":"")+item.Label,FontSize=14,FontWeight=FontWeight.Medium,TextTrimming=TextTrimming.CharacterEllipsis});
            row.Children.Add(new TextBlock{Text=item.Disabled??item.Category+"  ·  "+item.Description,FontSize=11,Foreground=Brush("#A7B3C0"),TextTrimming=TextTrimming.CharacterEllipsis});
            return row;
        },supportsRecycling:false);
        categories.ItemTemplate=new FuncDataTemplate<string>((category,_)=>{
            var label=category??"All";
            return new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(2,4)};
        },supportsRecycling:false);
        var side=new StackPanel{Spacing=7,Margin=new Thickness(3)};
        var title=new TextBlock{FontSize=19,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap};
        side.Children.Add(new TextBlock{Text="Selected action",FontSize=12,Foreground=Brush("#A7B3C0")});
        var detail=EvidenceText("");var availability=EvidenceText("");
        var favourite=Button("Add to favourites",null);var launch=Button("Open selected action",null);
        side.Children.Add(title);side.Children.Add(detail);side.Children.Add(availability);side.Children.Add(favourite);side.Children.Add(launch);
        var detailsScroll=new ScrollViewer{Content=side,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        var detailsCard=new Border{Child=detailsScroll,Padding=new Thickness(10),CornerRadius=new CornerRadius(8),Background=Brush("#222B34")};Grid.SetColumn(detailsCard,2);body.Children.Add(detailsCard);
        var bottom=new StackPanel{Spacing=6,Margin=new Thickness(0,12,0,0)};
        var count=EvidenceText("");bottom.Children.Add(count);bottom.Children.Add(EvidenceText("Up / Down: select   |   Enter: open   |   Ctrl+F: search   |   Ctrl+D: favourite   |   Esc: close"));
        Grid.SetRow(bottom,2);layout.Children.Add(bottom);
        PaletteEntry[] matches=[];Func<Task>? chosen=null;
        PaletteEntry? Selected()=>list.SelectedIndex>=0&&list.SelectedIndex<matches.Length?matches[list.SelectedIndex]:null;
        void Details(){
            var item=Selected();title.Text=item?.Label??"No matching commands";
            detail.Text=item==null?"Try a different search or category.":item.Category+"\n\n"+item.Description;
            availability.Text=item?.Disabled??(item==null?"":"Ready to open");
            favourite.IsEnabled=item!=null;favourite.Content=item!=null&&state.Favorites.Contains(item.Id)?"Remove from favourites":"Add to favourites";
            launch.IsEnabled=item!=null&&item.Disabled==null;
        }
        void Filter(string? preserve=null){
            string category=categories.SelectedItem as string??"All";
            string effective=searchAll.IsChecked==true&&!string.IsNullOrWhiteSpace(search.Text)?"All":category;
            matches=CommandPalette.Filter(entries,effective,search.Text??"",state);
            displayEntries.Clear();
            var labels=matches.Select(e=>{
                var label=(state.Favorites.Contains(e.Id)?"★ ":"")+e.Label+(e.Disabled!=null?"  [unavailable]":"");
                displayEntries.TryAdd(label,e);
                return label;
            }).ToArray();
            list.ItemsSource=labels;
            int found=Array.FindIndex(matches,e=>e.Id==preserve);
            list.SelectedIndex=found>=0?found:matches.Length>0?0:-1;
            count.Text=$"{matches.Length} matches in {effective}  |  {entries.Length} commands total";
            Details();
        }
        void Select(){
            var item=Selected();if(item==null||item.Disabled!=null)return;
            state.Use(item.Id);try{state.Save(store.Root);}catch(IOException){}catch(UnauthorizedAccessException){}
            chosen=item.Run;dialog.Close();
        }
        void ToggleFavourite(){var item=Selected();if(item==null)return;if(!state.Favorites.Remove(item.Id))state.Favorites.Add(item.Id);try{state.Save(store.Root);Filter(item.Id);}catch(Exception e){availability.Text=e.Message;}}
        favourite.Click+=(_,_)=>ToggleFavourite();
        launch.Click+=(_,_)=>Select();list.SelectionChanged+=(_,_)=>Details();categories.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();searchAll.IsCheckedChanged+=(_,_)=>Filter();
        dialog.KeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){dialog.Close();e.Handled=true;}
            else if(e.KeyModifiers.HasFlag(KeyModifiers.Control)&&e.Key==Key.F){search.Focus();search.SelectAll();e.Handled=true;}
            else if(e.KeyModifiers.HasFlag(KeyModifiers.Control)&&e.Key==Key.D){ToggleFavourite();e.Handled=true;}
            else if(e.Key==Key.Enter&&(search.IsFocused||list.IsFocused)){Select();e.Handled=true;}
            else if(search.IsFocused&&matches.Length>0&&e.Key is Key.Down or Key.Up){list.SelectedIndex=Math.Clamp(list.SelectedIndex+(e.Key==Key.Down?1:-1),0,matches.Length-1);if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);e.Handled=true;}
        };
        list.DoubleTapped+=(_,_)=>Select();dialog.Opened+=(_,_)=>search.Focus();
        Filter();dialog.Content=layout;await dialog.ShowDialog(this);
        if (chosen != null) await chosen();
    }
}
