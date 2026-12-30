using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record ModelSuggestion(string Tag,string Purpose,string SizeHint)
{
    public override string ToString()=>Tag+" · "+Purpose+" · "+SizeHint;
}
public sealed partial class MainWindow
{
    async Task DiscoverModels()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Model discovery",800,600);
        var suggestions=new[]{new ModelSuggestion("qwen3.5:9b-q5km","General chat and coding","~8 GB weights"),new("gemma4:12b","Review and vision","~8 GB installed weights"),new("qwen3-embedding:0.6b","Semantic search","~640 MB weights"),new("qwen3.5:4b","Smaller general model","Check registry size"),new("qwen3.5:0.8b","Small-model experiments","Check registry size")};
        var list=new ListBox{ItemsSource=suggestions,Height=230,SelectedIndex=0};
        var tag=new TextBox{PlaceholderText="Choose a suggestion or enter an Ollama tag",Text=suggestions[0].Tag};
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is ModelSuggestion m)tag.Text=m.Tag;};
        var note=EvidenceText("Curated starting points, not a live registry or measured ranking. Verify model availability, license, download size and capability before installing. The model manager handles progress, cancellation and GGUF imports. No downloads start here.");
        string? selected=null;
        var next=Button("Open model manager with selected tag",(_,_)=>{var t=tag.Text?.Trim()??"";if(t.Length>0){selected=t;dlg.Close();}});
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,list,tag,next,Button("Close",(_,_)=>dlg.Close())}}};
        await dlg.ShowDialog(this);if(selected!=null)await ManageModels(selected);
    }
}
