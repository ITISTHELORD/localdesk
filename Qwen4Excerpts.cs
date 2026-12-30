using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
namespace LocalDesk;

internal sealed record QwenExcerpt(string Name,int First,int Last,string Preview,bool Whole=false,string? Description=null,bool Keep=false)
{
    // Only the draft holds local paths. A request can contain text snapshots only.
    internal QwenSource? Source {get;init;}
    internal int Bytes=>Encoding.UTF8.GetByteCount(Preview);
}
internal static class QwenExcerptReader
{
    internal const int Budget=2200, MaxFiles=3, MaxInput=500, MaxLine=20000, MaxCount=120, FileLimit=512*1024;
    internal const int FastMaxPayload=48*1024;
    internal static QwenExcerpt Read(string source,int start,int count,int budget,bool fast=false)
    {
        if(start is <1 or >MaxLine||count is <1 or >MaxCount||budget<64||budget>(fast?FastMaxPayload:Budget))
            throw new IOException("Choose a smaller line range or remove an existing excerpt.");
        var (path,name)=ValidatePath(source);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>FileLimit)throw new IOException("Choose a text file up to 512 KiB, or save a smaller copy.");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
        int n=0,last=start-1;
        string? line;
        var body=new StringBuilder();
        var header="File: "+name+"\n";
        int remain=budget-Encoding.UTF8.GetByteCount(header);
        while(n<start+count-1&&(line=reader.ReadLine())!=null)
        {
            n++;
            if(n<start)continue;
            if(line.Any(c=>char.IsControl(c)&&c!='\t'||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
                throw new IOException("This range includes binary or hidden control characters. Choose plain text.");
            string part=n+": "+line+"\n";
            int bytes=Encoding.UTF8.GetByteCount(part);
            if(bytes>remain)break;
            remain-=bytes;body.Append(part);last=n;
        }
        if(last<start)throw new IOException("No complete line in this range fits in the remaining preview.");
        return new(name,start,last,header+body.ToString());
    }
    internal static (string Path,string Name) ValidatePath(string source,bool documents=false)
    {
        if(!Path.IsPathFullyQualified(source)||source.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("Choose a local file, not a network or device path.");
        var path=Path.GetFullPath(source);
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)
           ||!File.Exists(path)||WorkspaceScope.HasReparsePoint(path)||!(AttachedFiles.HasTextExtension(path)||documents&&UniversalDocuments.Supported(path)))
            throw new IOException(documents?"Choose a regular local document, text or source file.":"Choose a regular local text, log or source file.");
        var name=Path.GetFileName(path);
        if(name.Length>128||name.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
            throw new IOException("Choose a file with a short, plain name.");
        return (path,name);
    }
    internal static QwenExcerpt Whole(string source,int remaining)
    {
        var (path,name)=ValidatePath(source);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(remaining<64||stream.Length>Math.Min(FileLimit,(long)FastMaxPayload*2))
            throw new IOException("The whole file is too large to preview here. Preview a line range instead.");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
        var text=reader.ReadToEnd();
        if(text.Length==0)throw new IOException("The selected file is empty.");
        if(text.Any(c=>char.IsControl(c)&&c is not ('\t' or '\n' or '\r')||
            char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
            throw new IOException("The file contains binary or hidden control characters. Preview a plain-text range.");
        string preview="File: "+name+" (whole file)\n\n"+text;
        if(Encoding.UTF8.GetByteCount(preview)>remaining)
            throw new IOException("The whole file is too large to preview here. Preview a line range instead.");
        return new(name,1,1+text.Count(c=>c=='\n'),preview,true);
    }
    internal static string Request(string prompt,IEnumerable<QwenExcerpt> snippets,bool fast=false,int maxBytes=FastMaxPayload)
    {
        var a=snippets.ToArray();
        if(a.Any(s=>s.Source!=null))throw new IOException("Wait for LocalDesk to read the attached files.");
        if(a.Length<1||a.Length>(fast&&maxBytes==Qwen4BasaltPreset.PreviewBytes(Qwen4BasaltPreset.EverydayContext)?8:MaxFiles)||(!fast&&(a.Sum(s=>s.Bytes)>Budget||Encoding.UTF8.GetByteCount(prompt)>MaxInput)))
            throw new IOException("Shorten the question or remove an approved file or excerpt.");
        string result="Question:\n"+prompt+"\n\nRead-only references:\n"+string.Join("\n\n",a.Select(s=>s.Preview));
        if(fast&&Encoding.UTF8.GetByteCount(result)>maxBytes)
            throw new IOException("This draft is too large to measure at once. Choose a smaller line range.");
        return result;
    }
}
public sealed partial class MainWindow
{
    readonly List<QwenExcerpt> qwenExcerpts=[];
    bool reviewingQwenExcerpt;
    void ClearQwenExcerpts()
    {
        if(qwenExcerpts.Count==0)return;
        qwenExcerpts.Clear();attachments.Children.Clear();
    }
    int DraftAttachmentLimit=>QwenProjectDraft||QwenBalanced?8:QwenExcerptReader.MaxFiles;
    void AttachQwenFiles(IEnumerable<string> paths)
    {
        if(reviewingQwenExcerpt||!CanEditDraft||sendingRequest||beforeQwen==null&&!QwenProjectDraft)return;
        try{
            var incoming=paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p=>!qwenExcerpts.Any(e=>string.Equals(e.Source?.Path,p,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(incoming.Length==0){status.Text="Already attached.";return;}
            if(incoming.Length+qwenExcerpts.Count>DraftAttachmentLimit){status.Text=$"Attach up to {DraftAttachmentLimit} references. For more files use Tools → Import sources.";return;}
            var batch=incoming.Select(p=>QwenSource.Attach(p,Qwen4Fast||QwenProjectDraft)).ToArray();
            foreach(var item in batch)AddQwenExcerpt(item);
            status.Text=QwenProjectDraft?"Reference files · use More → Make project from files to edit a copy.":"Ask about your files. Click a name to choose text or × to remove it.";
            CaptureDraft();RestorePremiumComposerFocus(current);
        }catch(Exception e){status.Text="Could not attach files. "+e.Message;}
    }
    async Task CustomizeQwenFile(QwenExcerpt item)
    {
        if(item.Source==null||reviewingQwenExcerpt||busy||sendingRequest)return;
        var session=beforeQwen;var chat=current;
        reviewingQwenExcerpt=true;
        try{
            string path=item.Source.Path;
            int remaining=SelectionBytes-qwenExcerpts.Sum(s=>s.Bytes);
            var selected=QwenZip.Supports(path)?await ReviewQwenZip(path,remaining):
                session?.Fast==true||QwenProjectDraft?await ReviewQwenFastFile(path,remaining):await ReviewQwenFile(path,remaining);
            int index=qwenExcerpts.IndexOf(item);
            if(selected==null||index<0||beforeQwen!=session||chat!=current||session==null&&!QwenProjectDraft)return;
            qwenExcerpts[index]=selected;
            attachments.Children.Clear();
            foreach(var file in qwenExcerpts)ShowQwenChip(file);
            status.Text="Using the text you selected.";
        }catch(Exception e){status.Text="Could not attach the selection. "+e.Message;}
        finally{reviewingQwenExcerpt=false;}
    }
    void AddQwenExcerpt(QwenExcerpt item)
    {
        if((beforeQwen==null&&!QwenProjectDraft)||qwenExcerpts.Count>=DraftAttachmentLimit||qwenExcerpts.Sum(s=>s.Bytes)+item.Bytes>SelectionBytes)
            throw new IOException("This excerpt no longer fits. Remove an existing excerpt.");
        qwenExcerpts.Add(item);ShowQwenChip(item);
        status.Text=item.Keep?"File selection kept for follow-up questions in this session.":"The approved selection is attached for the next reply.";
    }
    void ShowQwenChip(QwenExcerpt item)
    {
        if(item.Source!=null){
            var chip=Button(item.Name,async(_,_)=>await CustomizeQwenFile(item));
            ToolTip.SetTip(chip,"LocalDesk finds relevant text on Send. Click to choose text manually. Stays attached for follow-ups in this chat.");
            AddDraftAttachment(chip,()=>qwenExcerpts.Remove(item));
            return;
        }
        var label=item.Description??(item.Whole?"whole file":$"lines {item.First}-{item.Last}");
        var button=Button($"{item.Name} · {label}{(item.Keep?" · kept":"")}",async(_,_)=>await ShowQwenExcerpt(item));
        AddDraftAttachment(button,()=>qwenExcerpts.Remove(item));

    }
    static TextBox QwenPreviewBox()=>new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,
        FontFamily=new FontFamily("Consolas"),MinHeight=260,MaxHeight=350};
    Task ShowQwenExcerpt(QwenExcerpt item)=>ShowQwenPreview(item.Preview);
    async Task ShowQwenPreview(string text)
    {
        var dialog=UtilityWindow("Qwen4 · approved excerpt",700,510);
        var view=QwenPreviewBox();view.Text=text;
        dialog.Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={
            EvidenceText("This is the exact read-only text included in the next Qwen4 request."),view,
            Button("Done",(_,_)=>dialog.Close())}};
        await dialog.ShowDialog(this);
    }
    async Task<QwenExcerpt?> ReviewQwenFile(string path,int remaining,int startLine=1,int lineCount=30,bool checkPreview=false)
    {
        var dialog=UtilityWindow("Qwen4 · review excerpt before attaching",740,600);
        var first=new NumericUpDown{Minimum=1,Maximum=QwenExcerptReader.MaxLine,Value=startLine};
        var count=new NumericUpDown{Minimum=1,Maximum=QwenExcerptReader.MaxCount,Value=lineCount};
        var view=QwenPreviewBox();
        var description=EvidenceText("Only the exact excerpt below is sent to the local model, once. No original path, other files or chat history. The source remains unchanged.");
        var result=EvidenceText("");
        var use=Button("Use this excerpt",null);use.IsEnabled=false;
        QwenExcerpt? picked=null;
        void Preview(){
            use.IsEnabled=false;picked=null;view.Text="";
            try{
                int start=(int)(first.Value??1), amount=(int)(count.Value??30);
                picked=QwenExcerptReader.Read(path,start,amount,remaining);view.Text=picked.Preview;use.IsEnabled=true;
                result.Text=$"Lines {picked.First}–{picked.Last} · {picked.Bytes:N0} of {remaining:N0} bytes available."+
                    (picked.Last-picked.First+1<amount?" Preview ends at the file end or the context limit.":"");
            }catch(Exception e){result.Text=e.Message;}
        }
        first.ValueChanged+=(_,_)=>{use.IsEnabled=false;picked=null;view.Text="";};
        count.ValueChanged+=(_,_)=>{use.IsEnabled=false;picked=null;view.Text="";};
        use.Click+=(_,_)=>{if(picked!=null&&view.Text==picked.Preview)dialog.Close(picked);};
        var controls=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={
            EvidenceText("First line"),first,EvidenceText("Line count"),count,Button("Preview lines",(_,_)=>Preview())}};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={
            description,controls,result,view,new StackPanel{Orientation=Orientation.Horizontal,Spacing=9,Children={use,Button("Cancel",(_,_)=>dialog.Close())}}}}};
        Preview();
        if(checkPreview){
            dialog.Opacity=0;dialog.ShowInTaskbar=false;dialog.ShowActivated=false;
            dialog.Opened+=(_,_)=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>{
                if(!use.IsEnabled||picked==null||view.Text!=picked.Preview){dialog.Close();return;}
                use.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            });
        }
        return await dialog.ShowDialog<QwenExcerpt?>(this);
    }
}
