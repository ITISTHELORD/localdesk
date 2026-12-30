namespace LocalDesk;
public sealed partial class MainWindow
{
    async Task CreateHistoryBackup()
    {
        if(busy||sendingRequest)return;
        var dialog=UtilityWindow("Chat history backup",650,300);
        var note=EvidenceText("Creates a consistent SQLite snapshot of chat messages, metadata and attachment references. For complete recovery, also retain the data folder containing the actual attached files and project records.");
        var backup=Button("Create backup",null);
        backup.Click+=async(_,_)=>{
            backup.IsEnabled=false;
            try
            {
                Save();
                var path=Path.Combine(store.Root,"history-backups","chats-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+".sqlite");
                await Task.Run(()=>SqlHistory.Backup(store.Root,path));
                note.Text="Backup created and verified:\n"+path;
            }
            catch(Exception e){note.Text="Backup failed: "+e.Message;}
            finally{backup.IsEnabled=true;}
        };
        dialog.Content=new Avalonia.Controls.StackPanel{Margin=new Avalonia.Thickness(22),Spacing=12,Children={note,backup,Button("Close",(_,_)=>dialog.Close())}};
        await dialog.ShowDialog(this);
    }
}
