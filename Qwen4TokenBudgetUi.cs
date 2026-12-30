using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LocalDesk;

public sealed partial class MainWindow
{
    Button? qwen4BudgetButton;
    async Task<BasaltDraft> MeasureBasaltDraft(string question,IReadOnlyCollection<QwenExcerpt> items,CancellationToken cancel)
    {
        if(!Qwen4Fast||nativeServer?.Qwen4Basalt!=true)throw new IOException("Select Basalt Fast first.");
        bool files=items.Count>0;
        var payload=files?QwenExcerptReader.Request(question,items,true,QwenPreviewBytes):question;
        return await ollama.PrepareQwen4Basalt(nativeServer.Origin,current,payload,files,QwenSessionContext,cancel);
    }

    async Task ShowBasaltDraftBudget()
    {
        if(busy||sendingRequest)return;
        var draft=input.Text?.Trim()??"";
        var files=qwenExcerpts.ToArray();
        if(draft.Length==0&&files.Length==0){status.Text="Type a draft or attach a text file to measure its token budget.";return;}
        var dialog=UtilityWindow(QwenBalanced?"Qwen4 Adaptive draft budget":"Basalt Fast draft budget",760,560);
        var statusLine=EvidenceText("Counting locally. No generation request is sent.");
        var preview=QwenPreviewBox();
        preview.Text=files.Length==0?draft:draft+"\n\n"+string.Join("\n\n",files.Select(f=>f.Preview));
        dialog.Content=new ScrollViewer{Content=new StackPanel{Spacing=10,Margin=new Thickness(20),Children={
            statusLine,preview,Button("Done",(_,_)=>dialog.Close())}}};
        using var cts=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>cts.Cancel();
        dialog.Opened+=async(_,_)=>{
            try{
                BasaltDraft result;
                if(files.Any(f=>f.Source!=null)){
                    if(draft.Length==0){statusLine.Text="Type your question first so LocalDesk can find relevant text.";return;}
                    statusLine.Text="Finding relevant text…";
                    var prepared=await PrepareAttachedFiles(draft,files,cts.Token);
                    if(cts.IsCancellationRequested)return;
                    result=prepared.Draft!;
                    preview.Text=QwenExcerptReader.Request(draft,prepared.Files,true,QwenPreviewBytes);
                }else result=await MeasureBasaltDraft(draft,files,cts.Token);
                if(!cts.IsCancellationRequested)statusLine.Text=(result.Fits?"Fits. ":"Too large. ")+result.Summary;
            }catch(Exception e){if(!cts.IsCancellationRequested)statusLine.Text=e.Message;}
        };
        await dialog.ShowDialog(this);
    }

    async Task<QwenExcerpt?> ReviewQwenFastFile(string path,int remaining,bool checkPreview=false,bool keepInCheck=false)
    {
        var dialog=UtilityWindow("Qwen4 · Review file",820,690);
        var first=new NumericUpDown{Minimum=1,Maximum=Math.Max(UniversalDocuments.MaxFileChars,QwenPreviewBytes),Value=1};
        var count=new NumericUpDown{Minimum=1,Maximum=QwenExcerptReader.MaxCount,Value=30};
        var view=QwenPreviewBox();
        var query=new TextBox{Text=input.Text?.Trim()??"",PlaceholderText="Question or search terms"};
        var note=EvidenceText("Review the text Qwen4 will receive.");
        var measured=EvidenceText("");
        var use=Button("Attach selection",null);use.IsEnabled=false;
        var keep=new CheckBox{Content="Keep this selection for follow-up questions",IsChecked=checkPreview&&keepInCheck};
        var whole=Button("Whole text",null);var find=Button("Find relevant passages",null);var lines=Button("Preview lines",null);
        QwenExcerpt? picked=null;QwenFileText? source=null;
        using var lifetime=new CancellationTokenSource();
        var ct=lifetime.Token;
        int revision=0;
        async Task Preview(string mode){
            if(source==null||ct.IsCancellationRequested)return;
            int request=++revision;
            void InvalidateResult(){picked=null;use.IsEnabled=false;view.Text="";}
            InvalidateResult();measured.Text="Checking the selection with the local tokenizer…";
            try{
                var question=query.Text?.Trim()??"";
                if(question.Length==0)question="Summarize the selected text.";
                int start=(int)(first.Value??1),amount=(int)(count.Value??30);
                IReadOnlyList<QwenExcerpt> options;
                if(mode=="find")options=await Task.Run(()=>source.Passages(question,remaining,ct),ct);
                else{
                    try{options=[mode=="lines"?source.Lines(start,amount,remaining):source.Whole(remaining)];}
                    catch(IOException) when(mode=="auto"){options=await Task.Run(()=>source.Passages(question,remaining,ct),ct);}
                }
                bool summarizeFallback=mode=="auto"&&options.Count==1&&options[0].Whole;
                while(true){
                    foreach(var item in options){
                        if(ct.IsCancellationRequested||request!=revision)return;
                        if(QwenProjectDraft){
                            view.Text=item.Preview;measured.Text=$"{item.Bytes:N0} bytes selected · read-only reference";
                            picked=item;use.IsEnabled=true;return;
                        }
                        var tested=await MeasureBasaltDraft(question,qwenExcerpts.Where(f=>f.Source==null).Append(item).ToArray(),ct);
                        if(ct.IsCancellationRequested||request!=revision)return;
                        view.Text=item.Preview;
                        measured.Text=$"{item.Description} · {tested.Summary}";
                        if(tested.Fits){picked=item;use.IsEnabled=true;return;}
                    }
                    if(!summarizeFallback)break;
                    summarizeFallback=false;
                    options=await Task.Run(()=>source.Passages(question,remaining,ct),ct);
                }
                measured.Text+=" Try fewer lines, shorter search terms, or remove another attachment.";
            }catch(Exception e){if(!ct.IsCancellationRequested&&request==revision)measured.Text=e.Message;}
        }
        void Changed(){revision++;picked=null;use.IsEnabled=false;view.Text="";measured.Text="Preview the new selection to attach it.";}
        first.ValueChanged+=(_,_)=>Changed();count.ValueChanged+=(_,_)=>Changed();query.TextChanged+=(_,_)=>Changed();
        whole.Click+=async(_,_)=>await Preview("whole");lines.Click+=async(_,_)=>await Preview("lines");
        find.Click+=async(_,_)=>await Preview("find");
        use.Click+=(_,_)=>{
            if(picked!=null&&view.Text==picked.Preview){
                if(string.IsNullOrWhiteSpace(input.Text)&&!string.IsNullOrWhiteSpace(query.Text))input.Text=query.Text.Trim();
                dialog.Close(picked with{Keep=keep.IsChecked==true});
            }
        };
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(18),Spacing=8,Children={
            new TextBlock{Text=Path.GetFileName(path),FontSize=18,TextWrapping=Avalonia.Media.TextWrapping.Wrap},note,query,
            new WrapPanel{ItemSpacing=6,LineSpacing=4,Children={find,whole}},
            new WrapPanel{ItemSpacing=6,LineSpacing=4,Children={EvidenceText("First line"),first,EvidenceText("Line count"),count,lines}},
            measured,view,keep,new WrapPanel{ItemSpacing=6,Children={use,Button("Cancel",(_,_)=>dialog.Close())}}}}};
        if(checkPreview){dialog.Opacity=0;dialog.ShowInTaskbar=false;dialog.ShowActivated=false;}
        dialog.Opened+=async(_,_)=>{
            try{
                int previewBytes=QwenPreviewBytes;
                source=await Task.Run(()=>QwenFileText.Open(path,ct,previewBytes),ct);
                if(ct.IsCancellationRequested)return;
                note.Text=source.Note??"Select whole text, a line range, or passages matched to your question.";
                if(!source.Complete)note.Text+=" Extracted text is partial.";
                await Preview("auto");
            }catch(Exception e){if(!ct.IsCancellationRequested)measured.Text=e.Message;}
            if(checkPreview&&!ct.IsCancellationRequested){
                if(!use.IsEnabled||picked==null){dialog.Close();return;}
                use.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            }
        };
        return await dialog.ShowDialog<QwenExcerpt?>(this);
    }
}
