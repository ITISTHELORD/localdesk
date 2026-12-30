using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace LocalDesk;

public sealed partial class MainWindow
{
    Task ShowSources()=>ShowSourcesCore(null);
    async Task ShowSourcesCore(EvidenceLibrary? fixture)
    {
        if(busy||sendingRequest)return;
        var library=fixture??new EvidenceLibrary(store.Root,preferences.Folder);
        var dialog=UtilityWindow("Show Sources | Evidence Library",850,680);
        var folders=new ComboBox{PlaceholderText="Choose an indexed folder",HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch};
        var query=new TextBox{PlaceholderText="Search by name, phrase or keyword",MaxLength=2000};
        var note=EvidenceText("");
        var matches=new StackPanel{Spacing=8};
        var buttons=new WrapPanel();
        var add=Button("Add folder…",null);
        var refresh=Button("Refresh changed files",null);
        var rebuild=Button("Rebuild index",null);
        var remove=Button("Remove from index",null);
        var search=Button("Find sources",null);
        var continuity=Button("Manuscript continuity",async(_,_)=>await ShowManuscriptContinuityCore(dialog,folders.SelectedItem as string));
        foreach(var b in new[]{add,refresh,rebuild,remove,search,continuity}){b.Margin=new Thickness(0,0,6,4);buttons.Children.Add(b);}
        var panel=new StackPanel{Margin=new Thickness(16),Spacing=8,Children={
            EvidenceText("Offline keyword search. LocalDesk stores extracted text for folders you add. Search refreshes changed files. No model or internet is used here."),folders,query,buttons,note,matches}};
        dialog.Content=new ScrollViewer{Content=panel};
        using var lifetime=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        bool working=false;
        string? Selected()=>folders.SelectedItem as string;
        void Enable(){
            add.IsEnabled=folders.IsEnabled=!working;
            refresh.IsEnabled=rebuild.IsEnabled=remove.IsEnabled=search.IsEnabled=continuity.IsEnabled=Selected()!=null&&!working;
            query.IsEnabled=!working;
        }
        void Reload(string? select=null){
            var paths=library.Folders();folders.ItemsSource=paths;
            folders.SelectedItem=select!=null&&paths.Contains(select)?select:paths.FirstOrDefault();
            Enable();
        }
        async Task Run(Func<CancellationToken,Task> action){
            if(working||lifetime.IsCancellationRequested)return;
            working=true;Enable();matches.Children.Clear();
            using var run=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            run.CancelAfter(TimeSpan.FromMinutes(2));var ct=run.Token;
            try{await action(ct);}
            catch(OperationCanceledException){if(!lifetime.IsCancellationRequested)note.Text="Index operation timed out. No incomplete index refresh was saved.";}
            catch(Exception e){if(!lifetime.IsCancellationRequested)note.Text=e.Message;}
            finally{working=false;if(!lifetime.IsCancellationRequested)Enable();}
        }
        folders.SelectionChanged+=(_,_)=>{matches.Children.Clear();Enable();};
        add.Click+=async(_,_)=>
        {
            await Run(async ct=>{
                var picked=await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Choose a local folder to index",AllowMultiple=false});
                if(picked.FirstOrDefault()?.TryGetLocalPath() is not {} path)return;
                var selected=library.Add(path);Reload(selected);
                note.Text="Indexing…";
                var stats=await Task.Run(()=>library.Refresh(selected,ct),ct);
                if(!ct.IsCancellationRequested)note.Text=stats.Summary;
            });
        };
        async Task Update(bool rebuildAll){
            if(Selected() is not {} folder)return;
            await Run(async ct=>{
                note.Text="Checking files…";
                var stats=await Task.Run(()=>library.Refresh(folder,ct,rebuildAll),ct);
                if(!ct.IsCancellationRequested)note.Text=stats.Summary;
            });
        }
        refresh.Click+=async(_,_)=>await Update(false);
        rebuild.Click+=async(_,_)=>await Update(true);
        remove.Click+=async(_,_)=>
        {
            if(Selected() is not {} folder)return;
            await Run(async ct=>{
                await Task.Run(()=>library.Remove(folder),ct);
                if(!ct.IsCancellationRequested){Reload();note.Text="Folder removed from the local index. Original files were not changed.";}
            });
        };
        async Task Search(){
            if(Selected() is not {} folder||string.IsNullOrWhiteSpace(query.Text))return;
            var text=query.Text.Trim();
            await Run(async ct=>{
                note.Text="Refreshing index and finding passages…";
                var (found,stats)=await Task.Run(()=>{
                    var updated=library.Refresh(folder,ct);return (library.Find(folder,text,ct),updated);
                },ct);
                if(ct.IsCancellationRequested)return;
                note.Text=(found.Length==0?"No indexed passage matched.":$"{found.Length} matching passages (up to 16).")+" "+stats.Summary;
                foreach(var source in found)
                    matches.Children.Add(SourceRow(library,source,dialog));
            });
        }
        search.Click+=async(_,_)=>await Search();
        query.KeyDown+=async(_,e)=>{if(e.Key==Avalonia.Input.Key.Enter){e.Handled=true;await Search();}};
        try{Reload();note.Text=Selected()==null?"No folders indexed. Choose Add folder to opt in.":"Choose a folder and enter a search term.";}
        catch(Exception e){note.Text=e.Message;Enable();}
        await dialog.ShowDialog(this);
    }

    Expander SourceRow(EvidenceLibrary library,LibrarySource source,Window owner,string? number=null)
    {
        var detail=new StackPanel{Spacing=6,Children={new SelectableTextBlock{Text=source.Text,TextWrapping=TextWrapping.Wrap}}};
        detail.Children.Add(Button("Open cited passage",async(_,_)=>
        {
            try{
                using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var path=await Task.Run(()=>library.VerifySource(source,lifetime.Token),lifetime.Token);
                if(!owner.IsVisible)return;
                var dialog=UtilityWindow("Cited passage",820,560);
                var view=new StackPanel{Margin=new Thickness(16),Spacing=10,Children={
                    EvidenceText(path),EvidenceText(source.Location),
                    new SelectableTextBlock{Text=source.Text,TextWrapping=TextWrapping.Wrap}
                }};
                view.Children.Add(Button("Show file in Explorer",(_,_)=>{
                    if(File.Exists(path)&&!WorkspaceScope.HasReparsePoint(path))RevealFile(path);
                }));
                dialog.Content=new ScrollViewer{Content=view};
                await dialog.ShowDialog(owner);
            }catch(Exception e){
                if(!owner.IsVisible)return;
                var error=UtilityWindow("Citation unavailable",460,170);
                error.Content=new StackPanel{Margin=new Thickness(16),Spacing=6,Children={EvidenceText(e is OperationCanceledException?"Reading the original timed out.":e.Message),Button("Close",(_,_)=>error.Close())}};
                await error.ShowDialog(owner);
            }
        }));
        return new Expander{Header=(number==null?"":"["+number+"] ")+source.Relative+" | "+source.Location,Content=detail};
    }
}

