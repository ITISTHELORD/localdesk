using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
namespace LocalDesk;
internal sealed record ResponseMetric(string Label,string Value);
internal sealed record ResponseBar(string Label,double Value);
internal sealed record ResponseFlashcard(string Question,string Answer);
internal sealed record NativeResponse(string Title,string Summary,ResponseMetric[] Metrics,string[] Columns,string[][] Rows,ResponseBar[] Bars,string[] Checklist,ResponseFlashcard[] Flashcards);
internal static class NativeResponsePreview
{
    internal const string Instructions="""
Produce a single fenced JSON block (no other text) for LocalDesk's native interactive response preview. Use only these optional data fields:
{"title":"short heading","summary":"explanation","metrics":[{"label":"name","value":"display value"}],"columns":["Column A","Column B"],"rows":[["cell","cell"]],"bars":[{"label":"category","value":12.5}],"checklist":["action"],"flashcards":[{"question":"question","answer":"answer"}]}
Required: title. Include only relevant sections. Values are data, not code. Use real values with consistent units; do not invent facts, chart points or URLs. Plain text, no HTML, JavaScript, expressions, file paths or actions. For study flashcards provide clear question and independently justified answer. No external actions.
""";
    internal static NativeResponse Parse(string raw){
        if(raw.Length>64000)throw new IOException("Structured preview exceeds 64,000 characters.");
        var f=new string((char)96,3);string s=raw.Trim();
        if(s.StartsWith(f,StringComparison.Ordinal)&&s.EndsWith(f,StringComparison.Ordinal)&&s.Split(f).Length==3){
            int line=s.IndexOf('\n');if(line<0)throw new IOException("Missing JSON block.");
            s=s[(line+1)..^3].Trim();
        }
        using var doc=JsonDocument.Parse(s,new JsonDocumentOptions{MaxDepth=8});
        var obj=doc.RootElement;
        if(obj.ValueKind!=JsonValueKind.Object)throw new IOException("Expected one JSON object.");
        void Keys(JsonElement e,params string[] allowed){
            if(e.ValueKind!=JsonValueKind.Object)throw new IOException("Expected object.");
            var seen=new HashSet<string>();
            foreach(var p in e.EnumerateObject())if(!allowed.Contains(p.Name)||!seen.Add(p.Name))throw new IOException("Unknown or duplicate property: "+p.Name);
        }
        string String(JsonElement e,int max){
            if(e.ValueKind!=JsonValueKind.String)throw new IOException("Expected text value.");
            string value=e.GetString()??"";
            if(value.Length>max)throw new IOException("Text value exceeds size limit.");
            return value;
        }
        string Field(JsonElement e,string key,int max,bool required=true)=>e.TryGetProperty(key,out var v)?String(v,max):required?throw new IOException("Missing "+key):"";
        JsonElement[] Array(JsonElement e,int limit){
            if(e.ValueKind!=JsonValueKind.Array||e.GetArrayLength()>limit)throw new IOException("Unexpected or oversized array.");
            return e.EnumerateArray().ToArray();
        }
        JsonElement[] Items(string key,int max)=>obj.TryGetProperty(key,out var e)?Array(e,max):[];
        Keys(obj,"title","summary","metrics","columns","rows","bars","checklist","flashcards");
        string title=Field(obj,"title",160);if(string.IsNullOrWhiteSpace(title))throw new IOException("Title required.");
        var metrics=Items("metrics",12).Select(e=>{Keys(e,"label","value");return new ResponseMetric(Field(e,"label",120),Field(e,"value",300));}).ToArray();
        var columns=Items("columns",6).Select(e=>String(e,100)).ToArray();
        var rows=Items("rows",30).Select(e=>Array(e,6).Select(c=>String(c,500)).ToArray()).ToArray();
        if(rows.Any(r=>r.Length!=columns.Length)||rows.Length>0&&columns.Length==0)throw new IOException("Table shape does not match columns.");
        var bars=Items("bars",20).Select(e=>{Keys(e,"label","value");if(!e.TryGetProperty("value",out var v)||v.ValueKind!=JsonValueKind.Number||!v.TryGetDouble(out double n)||!double.IsFinite(n)||Math.Abs(n)>1e12)throw new IOException("Invalid chart number.");return new ResponseBar(Field(e,"label",120),n);}).ToArray();
        var checks=Items("checklist",30).Select(e=>String(e,300)).ToArray();
        var cards=Items("flashcards",24).Select(e=>{Keys(e,"question","answer");return new ResponseFlashcard(Field(e,"question",400),Field(e,"answer",800));}).ToArray();
        return new(title,Field(obj,"summary",4000,false),metrics,columns,rows,bars,checks,cards);
    }
    internal static void Check(){
        var x=Parse("""{"title":"Test","metrics":[{"label":"Total","value":"4"}],"columns":["A"],"rows":[["B"]],"bars":[{"label":"A","value":-4}],"checklist":["Read"],"flashcards":[{"question":"Q","answer":"A"}]}""");
        if(x.Metrics.Length!=1||x.Rows[0][0]!="B"||x.Bars[0].Value!=-4||x.Flashcards.Length!=1)throw new IOException("Native response fixture failed.");
        foreach(var bad in new[]{"""{"title":"Test","action":"run"}""","""{"title":"Test","title":"Other"}""","""{"title":"Test","columns":["A"],"rows":[["A","B"]]}""","""{"title":"Test","bars":[{"label":"A","value":1e300}]}"""})
        {try{Parse(bad);throw new InvalidOperationException("Unsafe/invalid structured preview accepted.");}catch(IOException){}}
    }
}
public sealed partial class MainWindow
{
    async Task ShowNativeResponsePreview(){
        if(busy||sendingRequest)return;
        var dialog=UtilityWindow("Interactive response preview",850,690);
        var source=new TextBox{AcceptsReturn=true,Height=180,TextWrapping=Avalonia.Media.TextWrapping.Wrap,Text=current.Messages.LastOrDefault(m=>m.Role=="assistant")?.Text??""};
        var note=EvidenceText("Native data-only preview: no generated scripts, network, file actions or commands. Model values remain unverified. Checklist and flashcard state last only while this window is open.");
        var content=new StackPanel{Spacing=10};
        var prompt=Button("Add structured response instructions to chat draft",(_,_)=>{input.Text=(input.Text??"").TrimEnd()+"\n\n"+NativeResponsePreview.Instructions;dialog.Close();});
        var render=Button("Render preview",(_,_)=>{
            content.Children.Clear();
            try{
                var data=NativeResponsePreview.Parse(source.Text??"");
                content.Children.Add(new TextBlock{Text=data.Title,FontSize=24,TextWrapping=Avalonia.Media.TextWrapping.Wrap});
                if(data.Summary.Length>0)content.Children.Add(EvidenceText(data.Summary));
                foreach(var metric in data.Metrics)content.Children.Add(EvidenceText(metric.Label+": "+metric.Value));
                if(data.Columns.Length>0){
                    var table=new StackPanel{Spacing=3};
                    void Row(string[] cells,bool header){
                        var grid=new Grid();
                        foreach(var unused in cells)grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1,GridUnitType.Star)));
                        for(int i=0;i<cells.Length;i++){
                            var cell=new TextBlock{Text=cells[i],Margin=new Thickness(3),TextWrapping=Avalonia.Media.TextWrapping.Wrap,FontWeight=header?Avalonia.Media.FontWeight.Bold:Avalonia.Media.FontWeight.Normal};Grid.SetColumn(cell,i);grid.Children.Add(cell);
                        }table.Children.Add(grid);
                    }
                    Row(data.Columns,true);foreach(var row in data.Rows)Row(row,false);content.Children.Add(table);
                }
                if(data.Bars.Length>0){
                    content.Children.Add(EvidenceText("Chart — original values; bars represent absolute magnitude, negative values retain their sign."));
                    double max=Math.Max(1,data.Bars.Max(b=>Math.Abs(b.Value)));
                    foreach(var b in data.Bars){
                        content.Children.Add(EvidenceText(b.Label+": "+b.Value.ToString("G")));
                        content.Children.Add(new ProgressBar{Minimum=0,Maximum=max,Value=Math.Abs(b.Value),Height=12});
                    }
                }
                if(data.Checklist.Length>0){
                    var count=EvidenceText("0/"+data.Checklist.Length+" checked");int done=0;content.Children.Add(count);
                    foreach(var item in data.Checklist){
                        var check=new CheckBox{Content=EvidenceText(item)};
                        check.IsCheckedChanged+=(_,_)=>{done+=check.IsChecked==true?1:-1;count.Text=done+"/"+data.Checklist.Length+" checked";};
                        content.Children.Add(check);
                    }
                }
                if(data.Flashcards.Length>0){
                    content.Children.Add(EvidenceText("Flashcards — reveal the answer after trying to recall it."));
                    foreach(var card in data.Flashcards){
                        var answer=EvidenceText(card.Answer);answer.IsVisible=false;
                        content.Children.Add(EvidenceText(card.Question));content.Children.Add(Button("Reveal / hide answer",(_,_)=>answer.IsVisible=!answer.IsVisible));content.Children.Add(answer);
                    }
                }
                note.Text="Preview rendered locally. No executable model output.";
            }catch(Exception e) when(e is IOException or JsonException or InvalidOperationException){note.Text="Preview unavailable: "+e.Message;}
        });
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={note,prompt,source,render,content,Button("Close",(_,_)=>dialog.Close())}}};
        await dialog.ShowDialog(this);
    }
}
