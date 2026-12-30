using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LocalDesk;

public sealed partial class MainWindow
{
    async Task<BranchEditSelection?> PickEditHunks(Window owner,TextEditPreview preview,bool prose)
    {
        if(preview.Hunks.Count==0)return null;
        var dialog=UtilityWindow(prose?"Review selected prose edits":"Review selected file edits",1050,720);
        var selected=new HashSet<int>();
        var list=new ComboBox{ItemsSource=preview.Hunks.Select((h,i)=>$"Change {i+1}: {h.Label}").ToArray(),SelectedIndex=0};
        var pick=new CheckBox{Content="Include this change"};
        var before=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=195};
        var after=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=195};
        var count=EvidenceText("");
        var okay=Button("Keep selected changes",(_,_)=>dialog.Close(true));
        var cancel=Button("Cancel",(_,_)=>dialog.Close(false));
        bool refreshing=false;
        void Reflect()
        {
            if(list.SelectedIndex is var i&&i>=0&&i<preview.Hunks.Count)
            {
                var value=preview.Display(preview.Hunks[i]);
                before.Text=value.Before;after.Text=value.After;
                refreshing=true;pick.IsChecked=selected.Contains(i);refreshing=false;
            }
            okay.IsEnabled=selected.Count>0;
            count.Text=$"{selected.Count} of {preview.Hunks.Count} changes selected. Nothing is written here.";
        }
        list.SelectionChanged+=(_,_)=>Reflect();
        pick.IsCheckedChanged+=(_,_)=>{
            if(refreshing||list.SelectedIndex<0)return;
            if(pick.IsChecked==true)selected.Add(list.SelectedIndex);else selected.Remove(list.SelectedIndex);
            Reflect();
        };
        var buttons=new WrapPanel{Children={okay,cancel}};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=8,Children={
            EvidenceText("Review each change and choose what to include. Unselected sections stay untouched."),list,pick,
            EvidenceText(prose?"Original prose":"Before"),before,EvidenceText(prose?"Proposed prose":"After"),after,count,buttons}}};
        Reflect();
        return await dialog.ShowDialog<bool>(owner)?preview.Select(selected):null;
    }

    async Task ShowEditRunUndo()
    {
        if(busy||sendingRequest)return;
        string folder=current.Project;
        if(current.BranchFolder is { } branch)
        {
            try{folder=BranchApply.ReadOrigin(branch).Source;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {status.Text="Can't confirm the original project for this branch.";return;}
        }
        if(!Directory.Exists(folder)||WorkspaceScope.IsBroad(folder,preferences.Folder)||WorkspaceScope.HasReparsePoint(folder))
        {status.Text="Open a specific project to review its applied changes.";return;}
        var dialog=UtilityWindow("Undo a reviewed edit run",780,600);
        var list=new ComboBox();
        var note=EvidenceText("");
        var names=new TextBox{AcceptsReturn=true,IsReadOnly=true,Height=205,TextWrapping=TextWrapping.Wrap};
        var undo=Button("Review and undo selected run...",null);
        bool changing=false;
        void Load()
        {
            list.ItemsSource=EditPreviewUndo.List(store.Root,folder);
            list.SelectedIndex=list.ItemCount>0?0:-1;
            if(list.SelectedIndex<0)note.Text="There are no reviewed branch edit runs to undo for this project.";
        }
        list.SelectionChanged+=(_,_)=>{
            var run=list.SelectedItem as ReviewedEditRun;
            names.Text=run==null?"":string.Join("\n",run.Files.Select(f=>f.Relative+(f.Undone?" (already undone)":"")));
            undo.IsEnabled=run!=null&&!changing;
        };
        undo.Click+=async(_,_)=>{
            if(changing||list.SelectedItem is not ReviewedEditRun run)return;
            var confirm=UtilityWindow("Confirm undo of selected run",640,520);
            var fileNames=new TextBox{Text=names.Text,IsReadOnly=true,AcceptsReturn=true,Height=245};
            confirm.Content=new StackPanel{Margin=new Thickness(22),Spacing=10,Children={
                EvidenceText("Restore only the files from the selected run in "+folder+". Later edits block undo."),
                fileNames,Button("Undo this run",(_,_)=>confirm.Close(true)),Button("Cancel",(_,_)=>confirm.Close(false))}};
            if(!await confirm.ShowDialog<bool>(dialog))return;
            changing=true;undo.IsEnabled=false;list.IsEnabled=false;
            int restored=0;
            try
            {
                await Task.Run(()=>EditPreviewUndo.Validate(store.Root,run));
                for(int i=0;i<run.Files.Count;i++)
                {
                    if(run.Files[i].Undone)continue;
                    var file=run.Files[i];
                    await Task.Run(()=>EditPreviewUndo.UndoEntry(store.Root,run,file));
                    restored++;
                    run.Files[i]=file with {Undone=true};
                    await Task.Run(()=>EditPreviewUndo.Record(store.Root,run));
                }
                Load();
                note.Text=$"Restored {restored} files from this run only.";
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {note.Text=$"Restored {restored} before stopping. "+e.Message;}
            finally{changing=false;list.IsEnabled=true;undo.IsEnabled=list.SelectedItem!=null;}
            if(restored>0)
            {
                AddActivity("branch undo",$"Undid {restored} reviewed changes in {folder}.");
                agent.Dispose();
                foreach(var chat in store.Chats.Where(x=>x.Project.Equals(folder,StringComparison.OrdinalIgnoreCase)))
                {chat.AgentSession=null;chat.BridgeSummary="";chat.BridgeBoundary="";chat.ContextSummary+="\nReviewed branch edits were undone. Re-read the affected files.";}
                store.Save();
            }
        };
        dialog.Closing+=(_,e)=>{if(changing)e.Cancel=true;};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=10,Children={
            EvidenceText(folder),EvidenceText("Only unchanged reviewed branch applications can be undone. Original backups are retained."),
            list,names,undo,note}}};
        Load();
        await dialog.ShowDialog(this);
    }
}
