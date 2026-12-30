
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace LocalDesk;

internal static class WriterWorkspace
{
    internal sealed record Model(string Id, string Name, string Role, string Note) { public override string ToString()=>Name; }
    internal sealed record Exercise(string Name, string Brief, string[] Suggestions);
    internal static readonly Model[] Models =
    [
        new("gemma4-styletune:12b-q5km","Gemma 4 StyleTune","Voice and line editing","Try for polishing prose and keeping a consistent voice."),
        new("goetia:26b-iq3xs","Goetia 26B","Scene and character work","Try for developing a scene, character tension or dialogue."),
        new("hemmingway-1.5:q3km","Hemmingway 1.5","Alternate drafts","Try for a fresh take on a passage or an alternative line edit."),
        new("wayfarer-2-12b:q5km","Wayfarer 2 12B","Exploration and ideas","Try for brainstorming, character choices or setting ideas."),
        new("qwen3.8-27b-unsloth:ud-q3-k-xl","Qwen3.8 27B","Outline and structure","A general-purpose option for breaking down plots and constraints."),
        new("gemma4:12b","Gemma 4 12B","Independent critique","A general-purpose second reader for structure, clarity and inconsistencies.")
    ];
    internal static readonly Exercise[] Exercises =
    [
        new("Draft a scene","Draft a scene using my brief. Keep the point of view, tense, voice and established facts. Show the scene rather than explaining your process.",["goetia:26b-iq3xs","gemma4-styletune:12b-q5km","hemmingway-1.5:q3km"]),
        new("Brainstorm","Give me several genuinely different ideas. For each, say what tension it creates and what might make it feel predictable. Do not select one for me.",["wayfarer-2-12b:q5km","goetia:26b-iq3xs","qwen3.8-27b-unsloth:ud-q3-k-xl"]),
        new("Outline","Build a compact sequence of beats from this brief. Track the protagonist's goal, the turning point and what changes. Flag assumptions separately.",["qwen3.8-27b-unsloth:ud-q3-k-xl","goetia:26b-iq3xs","gemma4:12b"]),
        new("Revise prose","Give me one polished pass. Preserve the facts, point of view, tense and distinctive voice. Avoid adding plot details or rewriting more than necessary. ",["gemma4-styletune:12b-q5km","hemmingway-1.5:q3km","gemma4:12b"]),
        new("Tighten prose","Tighten the prose while preserving viewpoint, tense, voice and all material facts.",["gemma4-styletune:12b-q5km","hemmingway-1.5:q3km"]),
        new("Improve dialogue","Make the dialogue more natural and distinctive. Preserve speaker identities, intent and established facts.",["goetia:26b-iq3xs","gemma4-styletune:12b-q5km"]),
        new("Critique only","Act as a second reader. Give three specific observations grounded in the text, distinguishing continuity issues from taste. Suggest a next revision, but do not rewrite the passage.",["gemma4:12b","qwen3.8-27b-unsloth:ud-q3-k-xl","gemma4-styletune:12b-q5km"])
    ];
    internal static Model[] Available(IEnumerable<LocalModel> source)
    {
        var ids=source.Select(x=>x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Models.Where(x=>ids.Contains(x.Id)).ToArray();
    }
    internal static string? Scope(string path,string fallback)
    {
        if(string.IsNullOrWhiteSpace(path))return "";
        try {
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)
                ||!Directory.Exists(path)||WorkspaceScope.IsBroad(path,fallback)||WorkspaceScope.HasReparsePoint(path))return null;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){return null;}
    }
    internal static string Prompt(Exercise exercise,string brief)
        => exercise.Brief+"\n\nMy material and instructions:\n"+brief.Trim();

    internal static bool Matches(Conversation c,string scope)
        =>c.WriterModel!=null&&string.Equals(c.WriterScope,scope,StringComparison.OrdinalIgnoreCase);

    internal static string? Block(Conversation c,bool local,bool foreignRuntime,bool hasAttachments,bool replay,string fallback)
    {
        if(c.WriterModel==null)return null;
        if(!local||foreignRuntime)return "Writer's Space sends only to local Ollama. Switch back to local Ollama first.";
        if(c.Mode!="chat"||c.PreferBasalt||c.Model!=c.WriterModel||!Models.Any(m=>m.Id==c.WriterModel))
            return "This writing draft is locked to its selected model and Chat. Open Writer's Space to start on a different model.";
        if(!string.Equals(Scope(c.Project,fallback),c.WriterScope,StringComparison.OrdinalIgnoreCase))
            return "The writing project changed or is no longer available. Open Writer's Space and choose its folder again.";
        if(hasAttachments||replay)return "Writer's Space stages text only. Paste the agreed excerpt or use the separate source tools; saved requests aren't replayed here.";
        return null;
    }
}

public sealed partial class MainWindow
{
    const string WriterName = "Writer's Space";
    bool WriterLocal => !ollama.Compatible && ollama.Http.BaseAddress?.IsLoopback == true;
    bool WriterForeign => beforeQwen != null || nativeServer != null;
    readonly ContentControl writerHost = new() { IsVisible = false, HorizontalContentAlignment=HorizontalAlignment.Stretch, VerticalContentAlignment=VerticalAlignment.Stretch };
    Grid chatSurface = null!;
    Button writerNav = null!;
    WriterPage? writerPage;

    async Task ShowWriterWorkspace()
    {
        if (busy || sendingRequest || closingWorkspace || dictation != null) return;
        writerPage ??= new WriterPage(this);
        writerHost.Content = writerPage;
        chatSurface.IsVisible = false;
        writerHost.IsVisible = true;
        writerNav.Background = Brush("#284345");
        await writerPage.Enter();
    }

    void ReturnToChat()
    {
        if (!writerHost.IsVisible) return;
        if(writerPage?.Running==true){writerPage.Report("Finish or cancel the writing run before leaving.");return;}
        writerPage?.FlushRecovery();
        writerHost.IsVisible = false;
        chatSurface.IsVisible = true;
        writerNav.Background = Brush("#181F27");
        input.Focus();
    }

    sealed partial class WriterPage : Grid
    {
        readonly MainWindow desk;
        internal readonly ComboBox Exercise = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        internal readonly TextBox Folder = new() { PlaceholderText = "Optional project folder" };
        internal readonly TextBox Brief = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 240,
            MaxHeight = 480, FontSize = 17, Padding = new Thickness(14), PlaceholderText = "Write a brief or paste a passage…" };
        internal readonly ListBox Guide = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        internal readonly Button Stage = Button("Open draft in Chat", null, "#284345");
        internal readonly Button FocusMode = Button("Focus mode",null);
                readonly Button refresh = Button("Refresh", null);
        readonly TextBlock scopeNote = EvidenceText("");
        readonly TextBlock modelStatus = EvidenceText("");
        readonly TextBlock workflowHint = EvidenceText("");
        readonly TextBlock notice = EvidenceText("");
        internal void Report(string message) { notice.Text=message;notice.IsVisible=true; }
        readonly TextBlock words = EvidenceText("0 words");
        readonly StackPanel recent = new() { Spacing = 5 };
        readonly DispatcherTimer countTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
        readonly HashSet<string> installed = new(StringComparer.OrdinalIgnoreCase);
        string? scope;
        HttpClient? verifiedClient;
        DateTime verifiedAt;
        bool reading;
        WriterWorkspace.Exercise TaskType => WriterWorkspace.Exercises[Math.Max(0, Exercise.SelectedIndex)];
        WriterWorkspace.Model? Choice => (Guide.SelectedItem as ListBoxItem)?.Tag as WriterWorkspace.Model;
        bool Local => desk.WriterLocal && !desk.WriterForeign;

        static TextBlock Heading(string text, int size) => new() { Text = text, FontSize = size, FontWeight = FontWeight.SemiBold };
        static Border Card(Control child) => new() { Background = Brush("#1C2631"), BorderBrush = Brush("#354454"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(17), Child = child };

        internal WriterPage(MainWindow window)
        {
            desk = window;
            studio=new WriterStudioStore(desk.store.Root);
            Margin = new Thickness(22,16);
            RowDefinitions = new RowDefinitions("Auto,*");
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing=8, Margin = new Thickness(0,0,0,14) };
            header.Children.Add(Heading(WriterName, 30));
            var back = Button("Back to chat", (_,_) => desk.ReturnToChat());
            SetColumn(FocusMode,1);header.Children.Add(FocusMode);SetColumn(back,2); header.Children.Add(back); Children.Add(header);

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,0"), ColumnSpacing = 0 };
            SetRow(columns,1); Children.Add(columns);
            Exercise.ItemsSource = WriterWorkspace.Exercises.Select(x => x.Name).ToArray();
            Exercise.SelectedIndex = 0;
            Folder.Text = WriterWorkspace.Scope(desk.NotebookScope(),desk.preferences.Folder) ?? "";
            var browse = Button("Choose folder", async (_,_) => {
                var folders = await desk.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title="Choose a writing project" });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is {} target) Folder.Text = target;
            });
            var location = new StackPanel { Spacing=7, Children={Folder,new WrapPanel { ItemSpacing=6, Children={browse,Button("Personal",(_,_)=>Folder.Text="")} }} };
            var foot = new Grid { ColumnDefinitions=new ColumnDefinitions("*,Auto") };
            words.VerticalAlignment=VerticalAlignment.Center;
            foot.Children.Add(words); SetColumn(Stage,1); foot.Children.Add(Stage);
            notice.IsVisible=false;
            modelSummary = Button("Choose writing model",null);
            modelSummary.HorizontalContentAlignment=HorizontalAlignment.Left;
            var choices=new Grid {ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};
            choices.Children.Add(new StackPanel {Spacing=4,Children={Heading("Writing task",14),Exercise}});
            var modelChoice=new StackPanel {Spacing=4,Children={Heading("Writing model",14),modelSummary}};
            SetColumn(modelChoice,1);choices.Children.Add(modelChoice);
            var editor=new StackPanel {Spacing=9,Children={choices,workflowHint,Heading("Manuscript",21),Brief,
                BuildWritingActions(),notice,reviewArea,foot}};
            var links=new WrapPanel { ItemSpacing=6,LineSpacing=6 };
            void Link(string name,Func<Task> open)=>links.Children.Add(Button(name,async (_,_)=>{desk.ReturnToChat();await open();}));
            Link("Manuscript continuity",desk.ShowManuscriptContinuity);Link("Sources",desk.ShowSources);Link("Prompt library",desk.ShowPromptLibrary);
            var locationTools=new StackPanel {Spacing=7,Children={scopeNote,location,Heading("Recent writing chats",15),recent,links}};
            projectTools=new Expander{Header="Writing project and reference tools",Content=locationTools};
            var left=new StackPanel {Spacing=10,Children={Card(editor),Recovery,projectTools}};
            manuscriptScroll=new ScrollViewer{Content=left};
            columns.Children.Add(manuscriptScroll);
            var guideHeader=new Grid {ColumnDefinitions=new ColumnDefinitions("*,Auto")};
            guideHeader.Children.Add(Heading("Writing models",19));SetColumn(refresh,1);guideHeader.Children.Add(refresh);
            var rail=new ScrollViewer { IsVisible=false,Content=Card(new StackPanel {Spacing=9,Children={guideHeader,modelStatus,Guide}})};
            SetColumn(rail,1);columns.Children.Add(rail);
            void SetGuide(bool open){
                guideOpen=open;rail.IsVisible=open;
                columns.ColumnDefinitions[1].Width=new GridLength(open?270:0);
                columns.ColumnSpacing=open?12:0;
                modelSummary.SetValue(Avalonia.Automation.AutomationProperties.HelpTextProperty,open?"Close model guide":"Open model guide");
            }
            modelSummary.Click+=(_,_)=>SetGuide(!guideOpen);
            Guide.DoubleTapped+=(_,_)=>SetGuide(false);
            FocusMode.Click+=(_,_)=>{
                focused=!focused;SetGuide(false);projectTools.IsVisible=Recovery.IsVisible=!focused;
                choices.IsVisible=workflowHint.IsVisible=!focused;
                Brief.MinHeight=focused?Math.Clamp(desk.ClientSize.Height-325,290,720):240;
                Brief.MaxHeight=focused?double.PositiveInfinity:480;
                FocusMode.Content=focused?"Exit focus mode":"Focus mode";Brief.Focus();
            };
            Avalonia.Automation.AutomationProperties.SetName(Guide,"Writing models");
            Avalonia.Automation.AutomationProperties.SetName(Exercise,"Writing task");
            Avalonia.Automation.AutomationProperties.SetName(Brief,"Brief or excerpt");
            Exercise.SelectionChanged+=(_,_)=>{RenderGuide(false);ScheduleRecovery();};
            Guide.SelectionChanged+=(_,_)=>{ SyncModelSummary(); UpdateStage(); ScheduleRecovery(); };
            Folder.PropertyChanged+=(_,e)=>{ if(e.Property==TextBox.TextProperty){UpdateScope();ScheduleRecovery();} };
            Brief.PropertyChanged+=(_,e)=>{ if(e.Property==TextBox.TextProperty){ countTimer.Stop(); countTimer.Start(); manuscriptVersion++; UpdateStage(); ScheduleRecovery(); } };
            countTimer.Tick+=(_,_)=>{ countTimer.Stop(); UpdateWordCount(); };
            refresh.Click+=async (_,_)=>await ReadModels();
            Stage.Click+=(_,_)=>StageDraft();
            workflowHint.Text=TaskType.Brief;
            InitializeRecovery();
        }

        internal async Task Enter()
        {
            UpdateScope(); UpdateWordCount(); Brief.Focus();
            if (!Local || verifiedClient != desk.ollama.Http || DateTime.UtcNow-verifiedAt > TimeSpan.FromMinutes(1))
                await ReadModels();
            else UpdateStage();
        }

        void UpdateWordCount()
        {
            int n=WritingQuality.Words(Brief.Text ?? "");
            words.Text = n == 1 ? "1 word" : $"{n:N0} words";
        }

        void UpdateScope()
        {
            scope=WriterWorkspace.Scope(Folder.Text ?? "",desk.preferences.Folder);
            scopeNote.Text=scope switch {null=>"Choose an existing local project folder.",""=>"Personal",_=>scope};
            recent.Children.Clear();
            if(scope!=null) {
                foreach(var c in desk.store.Chats.Where(x=>WriterWorkspace.Matches(x,scope)&&!desk.session.Pending.Contains(x.Id)).OrderByDescending(x=>x.Updated).Take(5)){
                    var b=Button(c.Title,(_,_)=>{ if(Local && !desk.busy && !desk.sendingRequest){desk.Show(c);desk.RefreshHistory();} });
                    b.IsEnabled=Local; recent.Children.Add(b);
                }
            }
            if(recent.Children.Count==0)recent.Children.Add(EvidenceText("No writing chats in this project yet."));
            UpdateStage();
        }

        void RenderGuide(bool keepChoice)
        {
            string? old=restoreModel??(keepChoice ? Choice?.Id : null);
            var exercise=TaskType;
            var votes=ReadVotes(exercise.Name);
            int Votes(WriterWorkspace.Model m)=>votes.GetValueOrDefault((m.Id,digests.GetValueOrDefault(m.Id,"")));
            var favourite=WriterWorkspace.Models.Where(m=>installed.Contains(m.Id)&&Votes(m)>0).OrderByDescending(Votes).FirstOrDefault();
            var suggested=favourite?.Id??exercise.Suggestions.FirstOrDefault(installed.Contains);
            PopulateChallengers();
            var ordered=WriterWorkspace.Models.OrderByDescending(m=>installed.Contains(m.Id)).ThenByDescending(m=>m.Id==suggested);
            var rows=new List<ListBoxItem>();
            foreach(var m in ordered){
                bool available=installed.Contains(m.Id);
                var detail=EvidenceText(m.Role);
                var info=new StackPanel { Spacing=2, Children={Heading(m.Name,15),detail} };
                string tag=Votes(m)>0?$"Your pick · {Votes(m)} {(Votes(m)==1?"vote":"votes")}":m.Id==suggested?"Suggested for this task":available?"Installed":verifiedClient==null?"Availability unknown":"Not installed";
                info.Children.Add(new TextBlock { Text=tag,FontSize=12,Foreground=Brush(available?"#AFCDBF":"#A6B2BF") });
                var row=new ListBoxItem { Tag=m, Content=info,IsEnabled=available,Padding=new Thickness(9,7),HorizontalContentAlignment=HorizontalAlignment.Stretch };
                var measured=recentTrials.GetValueOrDefault((m.Id,digests.GetValueOrDefault(m.Id,"")));
                if(measured!=null)info.Children.Add(EvidenceText("Last comparison · "+measured.Metrics));
                ToolTip.SetTip(row,m.Note+"\n"+m.Id);rows.Add(row);
            }
            Guide.ItemsSource=rows;
            Guide.SelectedItem=rows.FirstOrDefault(r=>r.IsEnabled && ((WriterWorkspace.Model)r.Tag!).Id==old)
                ?? rows.FirstOrDefault(r=>r.IsEnabled && ((WriterWorkspace.Model)r.Tag!).Id==suggested) ?? rows.FirstOrDefault(r=>r.IsEnabled);
            if(verifiedClient!=null)restoreModel=null;
            SyncModelSummary();
            workflowHint.Text=exercise.Name switch {
                "Draft a scene"=>"Give the viewpoint, the scene goal and what changes by the end.",
                "Brainstorm"=>"Describe the premise and the kind of possibilities you want to explore.",
                "Outline"=>"Set out the starting point, the ending and any beats you want to keep.",
                "Tighten prose" or "Improve dialogue" or "Revise prose"=>"Paste a passage and describe the voice or details to preserve.",
                _=>"Paste a passage and tell your reader where you want feedback."
            };
            UpdateStage();
        }

        async Task ReadModels()
        {
            if(reading)return;
            var client=desk.ollama.Http;
            reading=true;refresh.IsEnabled=false;UpdateStage();
            try{
                verifiedClient=null;installed.Clear();digests.Clear();
                if(!Local){modelStatus.Text="Switch to local Ollama to use a writing model.";return;}
                modelStatus.Text="Checking installed models…";
                using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var json=await client.GetStringAsync("/api/tags",ct.Token);
                if(!Local||client!=desk.ollama.Http){modelStatus.Text="Connection changed. Refresh to see available models.";return;}
                using var doc=System.Text.Json.JsonDocument.Parse(json);
                foreach(var row in doc.RootElement.GetProperty("models").EnumerateArray())
                    if(row.TryGetProperty("name",out var tag)&&tag.GetString() is {} id){installed.Add(id);if(row.TryGetProperty("digest",out var fingerprint)&&fingerprint.GetString() is {} hash)digests[id]=hash;}
                verifiedClient=client;verifiedAt=DateTime.UtcNow;
                int count=WriterWorkspace.Models.Count(m=>installed.Contains(m.Id));
                modelStatus.Text=$"{count} of {WriterWorkspace.Models.Length} installed";
            }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException){
                installed.Clear();modelStatus.Text="Model list unavailable. Refresh to try again.";
            }finally{reading=false;refresh.IsEnabled=true;RenderGuide(true);}
        }

        internal void UpdateStage() { Stage.IsEnabled = !reading && Local && verifiedClient==desk.ollama.Http && !desk.busy && !desk.sendingRequest &&
            scope!=null && Choice is {} m && installed.Contains(m.Id) && !string.IsNullOrWhiteSpace(Brief.Text);
            SyncWritingActions();
        }

        void StageDraft()
        {
            UpdateScope();
            if (!Stage.IsEnabled || Choice is not {} choice || scope==null || desk.closingWorkspace) return;
            var profile=desk.ProfileFor(choice.Id,false);
            var chat=new Conversation {Title="Writing: "+TaskType.Name,Mode="chat",Model=choice.Id,WriterModel=choice.Id,WriterScope=scope,Project=scope,
                Draft=WriterWorkspace.Prompt(TaskType,Brief.Text!),ContextTokens=Math.Clamp(profile.Context,4096,8192),OutputTokens=Math.Clamp(profile.Output,256,2048),
                TimeLimitMinutes=0,AutoRoute=false,EffortMode="Manual",Thinking=false};
            desk.CaptureDraft();desk.store.Save(desk.current);
            desk.store.Chats.Add(chat);desk.store.Save(chat);
            desk.Show(chat);desk.RefreshHistory();desk.PersistWorkspace();
            Brief.Text="";
            desk.status.Text=$"Draft ready. Send it to {choice.Name} when you're ready.";
        }
    }
}
