using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LocalDesk;

public sealed partial class MainWindow
{
    Task ShowProjectProfile()
    {
        if(busy||sendingRequest)return Task.CompletedTask;
        if(!Directory.Exists(current.Project)||WorkspaceScope.IsBroad(current.Project,preferences.Folder)||
           WorkspaceScope.HasReparsePoint(current.Project)||current.BranchFolder!=null)
        {
            status.Text="Open a specific saved project (not a branch) before editing its profile.";
            return Task.CompletedTask;
        }
        var entry=Projects.Find(current.Project)??new SavedProject {Folder=current.Project,BuildTarget=current.BuildProject};
        return EditProjectProfile(entry,this);
    }

    async Task EditProjectProfile(SavedProject entry,Window owner)
    {
        if(WorkspaceScope.IsBroad(entry.Folder,preferences.Folder)||!Directory.Exists(entry.Folder)||WorkspaceScope.HasReparsePoint(entry.Folder))
            return;
        var dialog=UtilityWindow("Project profile",780,680);
        var panel=new StackPanel{Margin=new Thickness(22),Spacing=10};
        panel.Children.Add(EvidenceText(entry.Folder));
        panel.Children.Add(EvidenceText("A preferred model is pinned when you open this project. Changes here don't switch the current chat's model."));
        var choices=ModelChoices(entry.Model,"Use the default model");
        var model=new ComboBox{ItemsSource=choices,SelectedItem=choices.FirstOrDefault(x=>x.Id==(entry.Model??""))};
        panel.Children.Add(model);
        panel.Children.Add(EvidenceText("Writing rules included with this project's agent requests"));
        var rules=new TextBox{Text=entry.WritingRules,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=125,MaxLength=5000,PlaceholderText="Voice, spelling preferences, manuscript constraints"};
        panel.Children.Add(rules);
        var limit=new CheckBox{Content="Limit existing project permission presets to these folders and actions",IsChecked=entry.LimitPresetScope};
        panel.Children.Add(limit);
        panel.Children.Add(EvidenceText("This only narrows previously allowed actions. It never grants access or lets a chat access another project. Configured builds/tests require a whole-project scope (.). Other actions still follow the existing review rules."));
        var folders=new TextBox{Text=string.Join("\n",entry.PresetFolders),Height=82,AcceptsReturn=true,MaxLength=3000,PlaceholderText="One relative folder per line, e.g. chapters. Use . for this project root."};
        panel.Children.Add(folders);
        var actionPanel=new WrapPanel();
        var tools=ProjectProfile.ReviewedActions.Select(x=>new CheckBox{Content=x,IsChecked=entry.PresetToolScope.Contains(x,StringComparer.Ordinal),Margin=new Thickness(0,0,10,5)}).ToArray();
        foreach(var tool in tools) actionPanel.Children.Add(tool);
        panel.Children.Add(actionPanel);
        var enabled=EvidenceText($"Existing permissions: supported edits {(entry.ApproveProjectEdits?"allowed":"ask")}; configured checks {(entry.ApproveConfiguredChecks?"allowed":"ask")}.");
        panel.Children.Add(enabled);
        var note=EvidenceText("");
        var buttons=new WrapPanel();
        buttons.Children.Add(Button("Save project profile",(_,_)=>{
            if(model.SelectedItem is not LocalModel selected){note.Text="Choose a model or the default.";return;}
            var requested=(folders.Text??"").Replace("\r","").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(requested.Length>24){note.Text="Use up to 24 project folders.";return;}
            var normalized=requested.Select(x=>ProjectProfile.RelativeFolder(entry.Folder,x)).ToArray();
            if(limit.IsChecked==true&&normalized.Any(x=>x==null)){note.Text="Every folder must already exist inside this project and cannot be a linked or excluded folder.";return;}
            var saved=Projects.Remember(entry.Folder);
            var prior=(saved.Model,saved.WritingRules,saved.LimitPresetScope,saved.PresetFolders,saved.PresetToolScope);
            saved.Model=string.IsNullOrEmpty(selected.Id)?null:selected.Id;
            saved.WritingRules=rules.Text?.Trim()??"";
            saved.LimitPresetScope=limit.IsChecked==true;
            saved.PresetFolders=normalized.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            saved.PresetToolScope=tools.Where(x=>x.IsChecked==true).Select(x=>x.Content!.ToString()!).ToList();
            try{Projects.Save();}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                (saved.Model,saved.WritingRules,saved.LimitPresetScope,saved.PresetFolders,saved.PresetToolScope)=prior;
                note.Text="Could not save this profile: "+e.Message;return;
            }
            (entry.Model,entry.WritingRules,entry.LimitPresetScope,entry.PresetFolders,entry.PresetToolScope)=
                (saved.Model,saved.WritingRules,saved.LimitPresetScope,saved.PresetFolders,saved.PresetToolScope);
            dialog.Close();
        }));
        buttons.Children.Add(Button("Cancel",(_,_)=>dialog.Close()));
        panel.Children.Add(buttons);panel.Children.Add(note);
        dialog.Content=new ScrollViewer{Content=panel};
        await dialog.ShowDialog(owner);
    }
}
