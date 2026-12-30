using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
namespace LocalDesk;
public sealed partial class MainWindow
{
    bool QwenProjectDraft=>beforeQwen==null&&current.Mode=="agent"&&current.QwenProject;
    int SelectionBytes=>QwenProjectDraft?10000:Qwen4Fast?QwenPreviewBytes:QwenExcerptReader.Budget;

    Task ImportPickedFiles(IEnumerable<string> paths){
        var batch=paths.ToArray();
        if(batch.Length==0)return Task.CompletedTask;
        if(beforeQwen!=null)AttachQwenFiles(batch);
        else if(QwenProjectDraft&&batch.Any(p=>QwenZip.Supports(p)||UniversalDocuments.Supported(p)||AttachedFiles.HasTextExtension(p))){
            if(pendingFiles.Count!=0||pendingImages.Count!=0)status.Text="Remove other attachments before adding Qwen4 files.";
            else AttachQwenFiles(batch);
        }else if(qwenExcerpts.Count!=0){
            status.Text="Remove the Qwen4 files before switching attachment types.";
        }else if(batch.Any(QwenZip.IsSeven))status.Text="Choose Qwen4 to preview files inside a 7-Zip archive.";
        else ImportFiles(batch);
        return Task.CompletedTask;
    }

    async Task<QwenExcerpt?> ReviewQwenZip(string path,int remaining,bool automaticTest=false){
        var owner=current;var session=beforeQwen;
        string format=QwenZip.IsSeven(path)?"7-Zip":"ZIP";
        var dialog=UtilityWindow("Qwen4 · Review "+format,1000,712);
        dialog.MinWidth=720;dialog.MinHeight=510;dialog.CanResize=true;
        using var lifetime=new CancellationTokenSource();
        var ct=lifetime.Token;
        var title=new TextBlock{Text=Path.GetFileName(path),FontSize=19,FontWeight=FontWeight.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        var info=EvidenceText("Reading "+format+" directory…");
        var search=new TextBox{PlaceholderText="Filter by file or folder name"};
        var query=new TextBox{Text=input.Text?.Trim()??"",PlaceholderText="Question or keywords for suggested excerpts"};
        var list=new StackPanel{Spacing=2};
        var scroll=new ScrollViewer{Content=list,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var selected=EvidenceText("Choose files to include.");
        var preview=QwenPreviewBox();preview.MinHeight=95;preview.MaxHeight=double.PositiveInfinity;
        preview.FontSize=12;preview.PlaceholderText="Your selection will appear here.";
        var note=EvidenceText("Nothing is sent until you review the selection and send a message.");
        var attach=Button("Attach selection",null,"#26514B");attach.IsEnabled=false;
        var keep=new CheckBox{Content="Keep for follow-ups in this chat",IsChecked=true};
        var auto=Button("Suggest files",null);var clear=Button("Clear",null);
        var fit=Button("Fit to question",null);
        var range=Button("Use lines",null);
        var start=new NumericUpDown{Minimum=1,Maximum=400000,Value=1,Width=95};
        var length=new NumericUpDown{Minimum=1,Maximum=300,Value=60,Width=85};
        var cancel=Button("Cancel",(_,_)=>dialog.Close());
        var root=new Grid{Margin=new Thickness(18),RowDefinitions=new("Auto,Auto,*,Auto,Auto"),RowSpacing=10};
        void Place(Grid g,Control c,int r,int col=0){Grid.SetRow(c,r);Grid.SetColumn(c,col);g.Children.Add(c);}
        Place(root,title,0);Place(root,info,1);
        var body=new Grid{ColumnDefinitions=new("2*,3*"),ColumnSpacing=16};Place(root,body,2);
        var left=new Grid{RowDefinitions=new("Auto,Auto,*,Auto,Auto"),RowSpacing=7};Place(body,left,0);
        Place(left,search,0);
        Place(left,new WrapPanel{ItemSpacing=6,Children={auto,clear}},1);
        Place(left,scroll,2);
        const int pageSize=100;
        var previous=Button("Previous",null);var nextPage=Button("Next",null);
        var counter=EvidenceText("");int offset=0;
        var pager=new WrapPanel{ItemSpacing=6,Children={previous,counter,nextPage},IsVisible=false};
        Place(left,pager,3);Place(left,selected,4);
        var right=new Grid{RowDefinitions=new("Auto,Auto,*,Auto"),RowSpacing=7};Place(body,right,0,1);
        Place(right,query,0);
        Place(right,new WrapPanel{ItemSpacing=6,LineSpacing=4,Children={fit,EvidenceText("Start"),start,EvidenceText("Count"),length,range}},1);
        Place(right,preview,2);Place(right,keep,3);
        Place(root,note,3);Place(root,new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,ItemSpacing=8,Children={cancel,attach}},4);
        dialog.Content=root;
        QwenZip? archive=null;QwenExcerpt? picked=null;
        List<QwenZip.Entry> choices=[];
        CancellationTokenSource? work=null;int revision=0;bool manual=false;
        void Enable(bool value){clear.IsEnabled=auto.IsEnabled=fit.IsEnabled=search.IsEnabled=value;range.IsEnabled=value&&choices.Count==1;}
        Enable(false);
        void Count(){
            range.IsEnabled=archive!=null&&choices.Count==1;
            selected.Text=$"{choices.Count} of {QwenZip.MaxChoices} selected · select one for line ranges";
        }
        async Task Review(bool byLine,bool delay=false){
            manual=byLine;
            int request=++revision;work?.Cancel();
            picked=null;attach.IsEnabled=false;preview.Text="";Count();
            if(archive==null||ct.IsCancellationRequested)return;
            if(choices.Count==0){note.Text="Select one or more files on the left.";return;}
            using var next=CancellationTokenSource.CreateLinkedTokenSource(ct);work=next;
            var token=next.Token;
            var entries=choices.ToArray();
            string question=query.Text?.Trim()??"";
            if(question.Length==0)question="Summarize this selection.";
            int from=byLine?(int)(start.Value??1):0,amount=(int)(length.Value??60);
            note.Text="Reading selected entries and checking space…";
            try{
                if(delay)await Task.Delay(280,token);
                var docs=await Task.Run(()=>archive.Read(entries,token),token);
                int budget=Math.Min(remaining-240,QwenProjectDraft?7600:Qwen4Fast?QwenSessionContext*3:1800);
                string last="Choose fewer files or a smaller line range.";
                for(int attempt=0;attempt<10&&budget>180;attempt++){
                    token.ThrowIfCancellationRequested();
                    var item=await Task.Run(()=>archive.Preview(docs,question,budget,from,amount),token);
                    token.ThrowIfCancellationRequested();
                    if(revision!=request)return;
                    preview.Text=item.Preview;
                    if(item.Bytes>remaining-96){budget=budget*2/3;continue;}
                    string summary;
                    if(Qwen4Fast){
                        var d=await MeasureBasaltDraft(question,qwenExcerpts.Where(f=>f.Source==null).Append(item).ToArray(),token);
                        token.ThrowIfCancellationRequested();if(revision!=request)return;
                        if(!d.Fits){last=d.Summary+" Choose fewer files or a shorter question.";budget=budget*2/3;continue;}
                        summary=d.Summary;
                    }else summary=$"{item.Bytes:N0} bytes selected · read-only reference";
                    picked=item;note.Text=item.Description+"   ·   "+summary;attach.IsEnabled=true;return;
                }
                note.Text=last;
            }catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception e){if(!token.IsCancellationRequested&&request==revision)note.Text=e.Message;}
            finally{if(work==next)work=null;}
        }
        static int Priority(QwenZip.Entry e)=>Path.GetExtension(e.Name).ToLowerInvariant() switch{
            ".csproj" or ".sln" or ".toml"=>0,
            ".cs" or ".py" or ".rs" or ".cpp" or ".h" or ".ts" or ".tsx" or ".js" or ".java" or ".swift"=>1,
            ".json" or ".xml" or ".csv"=>3,_=>2
        };
        void Fill(int startOffset=0){
            if(archive==null)return;
            list.Children.Clear();var filter=search.Text?.Trim()??"";
            var entries=archive.Entries.Where(x=>x.Name.Contains(filter,StringComparison.OrdinalIgnoreCase))
                .OrderBy(Priority).ToArray();
            offset=Math.Clamp(startOffset,0,Math.Max(0,entries.Length-1)/pageSize*pageSize);
            pager.IsVisible=entries.Length>pageSize;
            previous.IsEnabled=offset>0;nextPage.IsEnabled=offset+pageSize<entries.Length;
            counter.Text=$"{offset+1:N0}–{Math.Min(offset+pageSize,entries.Length):N0} of {entries.Length:N0}";
            foreach(var entry in entries.Skip(offset).Take(pageSize)){
                var label=new TextBlock{Text=entry.Name,TextWrapping=TextWrapping.Wrap,FontSize=12};
                var box=new CheckBox{Content=label,IsChecked=choices.Contains(entry),HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
                ToolTip.SetTip(box,entry.ToString());
                box.Click+=async(_,_)=>
                {
                    if(box.IsChecked==true){
                        if(choices.Count>=QwenZip.MaxChoices){box.IsChecked=false;note.Text="Deselect a file first. Up to 12 entries fit in one selection.";return;}
                        choices.Add(entry);
                    }else choices.Remove(entry);
                    await Review(false,true);
                };
                list.Children.Add(box);
            }
            if(entries.Length==0)list.Children.Add(EvidenceText("No matching file paths."));
            scroll.ScrollToHome();
        }
        void Suggest(){
            if(archive==null)return;
            choices=archive.Suggest(query.Text??"",!Qwen4Fast&&!QwenProjectDraft?1:3).ToList();
            search.Text="";Fill();
        }
        previous.Click+=(_,_)=>Fill(offset-pageSize);
        nextPage.Click+=(_,_)=>Fill(offset+pageSize);
        search.TextChanged+=(_,_)=>Fill();
        query.TextChanged+=async(_,_)=>{if(archive!=null)await Review(false,true);};
        auto.Click+=async(_,_)=>{Suggest();await Review(false);};
        clear.Click+=async(_,_)=>{choices.Clear();Fill();await Review(false);};
        fit.Click+=async(_,_)=>await Review(false);
        range.Click+=async(_,_)=>await Review(true);
        void Changed(){if(manual){manual=false;work?.Cancel();revision++;picked=null;attach.IsEnabled=false;note.Text="Click Use lines to update the preview.";}}
        start.ValueChanged+=(_,_)=>Changed();length.ValueChanged+=(_,_)=>Changed();
        attach.Click+=(_,_)=>
        {
            if(picked==null||picked.Preview!=preview.Text||owner!=current||beforeQwen!=session)return;
            if(string.IsNullOrWhiteSpace(input.Text)&&!string.IsNullOrWhiteSpace(query.Text))input.Text=query.Text.Trim();
            dialog.Close(picked with{Keep=keep.IsChecked==true});
        };
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        if(automaticTest){dialog.Opacity=0;dialog.ShowInTaskbar=false;dialog.ShowActivated=false;}
        dialog.Opened+=async(_,_)=>
        {
            try{
                archive=await Task.Run(()=>new QwenZip(path,ct),ct);
                if(ct.IsCancellationRequested)return;
                info.Text=$"{archive.Entries.Length:N0} text and source files · {archive.Skipped:N0} skipped · Read-only preview. Only the text shown goes to Qwen4.";
                Enable(true);
                if(automaticTest||!QwenZip.IsSeven(path))Suggest();else Fill();
                await Review(false);
            }catch(Exception e){if(!ct.IsCancellationRequested){info.Text="Unable to preview this archive.";note.Text=e.Message;}}
            if(automaticTest&&!ct.IsCancellationRequested){
                if(attach.IsEnabled&&picked!=null)attach.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                else{status.Text=note.Text;dialog.Close();}
            }
        };
        return await dialog.ShowDialog<QwenExcerpt?>(this);
    }
}
