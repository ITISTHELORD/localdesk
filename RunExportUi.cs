using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace LocalDesk;

public sealed partial class MainWindow{
    async Task ShowCompactRunExport(){
        if(busy||sendingRequest)return;
        var runs=CompactRunExport.Select(current);
        if(runs.Length==0){status.Text="There are no assistant runs to export in this chat.";return;}
        var dlg=UtilityWindow("Export a run report",670,620);
        var list=new ComboBox{ItemsSource=runs,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
        var request=new CheckBox{Content="Include preceding user message (may contain private text)"};
        var reply=new CheckBox{Content="Include original reply (may contain private text)"};
        var preview=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=220,MaxHeight=340};
        var note=EvidenceText("");
        var pane=new StackPanel{Spacing=10,Margin=new Thickness(20)};
        pane.Children.Add(EvidenceText("Choose one run and review the exact export. By default it contains outcomes and counts only: no prompts, replies, chat title, paths, filenames, attachments, logs or diffs."));
        pane.Children.Add(list);pane.Children.Add(request);pane.Children.Add(reply);
        pane.Children.Add(preview);pane.Children.Add(note);
        void Refresh(){
            if(list.SelectedItem is not CompactRunExport.Selection item){preview.Text="";return;}
            request.IsEnabled=!string.IsNullOrWhiteSpace(item.Request?.Text);
            if(!request.IsEnabled)request.IsChecked=false;
            preview.Text=CompactRunExport.Create(item,request.IsChecked==true,reply.IsChecked==true);
        }
        list.SelectionChanged+=(_,_)=>{request.IsChecked=reply.IsChecked=false;Refresh();};
        request.Click+=(_,_)=>Refresh();reply.Click+=(_,_)=>Refresh();
        pane.Children.Add(Button("Save reviewed report locally",async(_,_)=>{
            Refresh();
            var text=preview.Text;
            if(string.IsNullOrWhiteSpace(text))return;
            try{
                var picked=await dlg.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{
                    Title="Save LocalDesk run report",SuggestedFileName="LocalDesk run report",
                    DefaultExtension="md",FileTypeChoices=[new FilePickerFileType("Markdown"){Patterns=["*.md"]}]});
                if(picked==null)return;
                if(picked.TryGetLocalPath() is not {} path){note.Text="Choose a local file for this report.";return;}
                await using var stream=await picked.OpenWriteAsync();
                if(!stream.CanSeek){note.Text="Cannot safely replace the selected local file.";return;}
                stream.SetLength(0);
                await using var writer=new StreamWriter(stream,new UTF8Encoding(false),leaveOpen:true);
                await writer.WriteAsync(text);await writer.FlushAsync();
                status.Text="Run report saved locally.";dlg.Close();
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or NotSupportedException){
                note.Text="Could not save the selected report.";
            }
        }));
        dlg.Content=new ScrollViewer{Content=pane};Refresh();await dlg.ShowDialog(this);
    }
}
