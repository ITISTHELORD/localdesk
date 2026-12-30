using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record MemoryRecord(string Id,string Scope,string Tags,string Text,bool Pinned,DateTime UpdatedUtc)
{
    public override string ToString()=>$"{(Pinned?"★ ":"")}{(Scope.Length==0?"Global":Path.GetFileName(Scope))} · {Tags} · {Text[..Math.Min(90,Text.Length)]}";
}
internal static class MemoryLibrary
{
    static string PathFor(string root)=>Path.Combine(root,"memory-library.json");
    internal static List<MemoryRecord> Read(string root)
    {
        var path=PathFor(root);if(!File.Exists(path))return [];
        if(new FileInfo(path).Length>4_000_000)throw new IOException("Memory library exceeds its size limit.");
        return JsonSerializer.Deserialize<List<MemoryRecord>>(File.ReadAllText(path))??[];
    }
    internal static void Save(string root,List<MemoryRecord> entries)
    {
        if(entries.Count>1000||entries.Any(m=>m.Text.Length>4000||m.Tags.Length>300||m.Scope.Length>1000))throw new IOException("Memory library limit: 1,000 records, 4,000 characters per record.");
        Directory.CreateDirectory(root);
        var path=PathFor(root);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(entries));File.Move(temp,path,true);SemanticMemory.Clear(root);}finally{File.Delete(temp);}
    }
    static HashSet<string> Terms(string value)=>Regex.Matches(Regex.Replace(value,@"([a-z0-9])([A-Z])","$1 $2"),@"[\p{L}\p{N}_]{3,}").Select(m=>m.Value.ToLowerInvariant()).Where(t=>t is not ("the" or "and" or "for" or "with" or "this" or "that" or "please" or "what" or "how" or "can")).Take(200).ToHashSet();
    internal static string Retrieve(IEnumerable<MemoryRecord> records,string prompt,string scope,int limit=2400)
    {
        var terms=Terms(prompt);
        var ranked=records.Where(m=>m.Scope.Length==0||string.Equals(m.Scope,scope,StringComparison.OrdinalIgnoreCase)).Select(m=>{
            var body=Terms(m.Text);var tags=Terms(m.Tags);int score=terms.Count(body.Contains)+3*terms.Count(tags.Contains);
            return (Memory:m,Score:score+(m.Pinned?6:0)+(m.Scope.Length>0?2:0),Relevant:score>0||m.Pinned);
        }).Where(x=>x.Relevant).OrderByDescending(x=>x.Score).ThenByDescending(x=>x.Memory.UpdatedUtc);
        var output=new System.Text.StringBuilder();
        foreach(var row in ranked.Take(12)){var line=(row.Memory.Tags.Length>0?"["+row.Memory.Tags+"] ":"")+row.Memory.Text;if(output.Length+line.Length+1>limit)continue;output.AppendLine(line);}
        return output.ToString();
    }
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"memory-library-"+Guid.NewGuid().ToString("N"));
        List<MemoryRecord> rows=[new("a","","sqlite","Use transactions.",false,DateTime.UtcNow),new("b","ProjectA","sqlite","Only A.",false,DateTime.UtcNow),new("c","ProjectB","sqlite","Only B.",true,DateTime.UtcNow)];
        Save(dir,rows);var text=Retrieve(Read(dir),"SQLite database","ProjectA");
        if(!text.Contains("transactions")||!text.Contains("Only A")||text.Contains("Only B"))throw new Exception("Memory scope isolation failed.");
        Save(dir,[]);if(Read(dir).Count!=0)throw new Exception("Memory deletion failed.");
    }
}
public sealed partial class MainWindow
{
    async Task ShowMemoryLibrary()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Long-term memory library",850,720);
        List<MemoryRecord> entries;
        try{entries=MemoryLibrary.Read(store.Root);}catch(Exception e){status.Text=e.Message;return;}
        var note=EvidenceText("Explicitly saved memories only. Global or current-project scope; tags improve retrieval; pinned records may be included without a keyword match. Stored locally as readable JSON. Never store passwords or credentials.");
        var list=new ListBox{Height=180};var tags=new TextBox{PlaceholderText="Tags, e.g. LocalDesk SQLite",MaxLength=300};
        var text=new TextBox{PlaceholderText="Fact, preference or project decision",AcceptsReturn=true,MinHeight=115,MaxLength=4000,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
        var scoped=new CheckBox{Content="Only for the current project",IsEnabled=Directory.Exists(current.Project)};
        var pin=new CheckBox{Content="Pin for matching scope"};
        var semantic=new CheckBox{Content="Use semantic memory retrieval in this chat (local embeddings; may add latency)",IsChecked=current.SemanticMemoryEnabled};
        semantic.IsCheckedChanged+=(_,_)=>{current.SemanticMemoryEnabled=semantic.IsChecked==true;Save();};
        var query=new TextBox{PlaceholderText="Preview retrieval for a request"};var preview=EvidenceText("");
        string? selected=null;
        void Refresh(){list.ItemsSource=entries.ToArray();preview.Text=MemoryLibrary.Retrieve(entries,query.Text??"",current.Project);}
        void Reset(){selected=null;list.SelectedIndex=-1;tags.Text="";text.Text="";scoped.IsChecked=false;pin.IsChecked=false;}
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is MemoryRecord item){selected=item.Id;tags.Text=item.Tags;text.Text=item.Text;scoped.IsChecked=item.Scope.Length>0;pin.IsChecked=item.Pinned;}};
        query.TextChanged+=(_,_)=>preview.Text=MemoryLibrary.Retrieve(entries,query.Text??"",current.Project);
        var save=Button("Save memory record",(_,_)=>{
            try{
                if(string.IsNullOrWhiteSpace(text.Text))throw new IOException("Enter a memory first.");
                var existing=entries.FirstOrDefault(e=>e.Id==selected);
                var scope=scoped.IsChecked==true?(existing is {Scope.Length:>0}?existing.Scope:current.Project):"";
                if(scoped.IsChecked==true&&string.IsNullOrWhiteSpace(scope))throw new IOException("Choose a project first.");
                var record=new MemoryRecord(selected??Guid.NewGuid().ToString("N"),scope,tags.Text?.Trim()??"",text.Text.Trim(),pin.IsChecked==true,DateTime.UtcNow);
                var next=entries.Where(e=>e.Id!=record.Id).Append(record).ToList();MemoryLibrary.Save(store.Root,next);entries=next;Reset();Refresh();note.Text="Memory saved.";
            }catch(Exception e){note.Text=e.Message;}
        });
        var remove=Button("Delete selected record",(_,_)=>{if(selected==null)return;try{var next=entries.Where(e=>e.Id!=selected).ToList();MemoryLibrary.Save(store.Root,next);entries=next;Reset();Refresh();note.Text="Record deleted from the active library.";}catch(Exception e){note.Text=e.Message;}});
        var capture=Button("Review latest chat reply as memory",(_,_)=>{Reset();var reply=current.Messages.LastOrDefault(m=>m.Role=="assistant"&&!string.IsNullOrWhiteSpace(m.Text));if(reply!=null){text.Text=reply.Text[..Math.Min(4000,reply.Text.Length)];note.Text="Review and edit this excerpt before saving. Model replies may contain errors."; }});
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=9,Children={note,semantic,list,Button("New record",(_,_)=>Reset()),capture,tags,text,scoped,pin,save,remove,query,preview,Button("Close",(_,_)=>dlg.Close())}}};
        Refresh();await dlg.ShowDialog(this);
    }
}
