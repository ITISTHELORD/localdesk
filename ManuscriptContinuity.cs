using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LocalDesk;

internal sealed record ManuscriptSide(string File,int Passages,int Matches,bool Partial,string Status,LibrarySource[] Excerpts);

internal static class ManuscriptContinuity
{
    internal static (ManuscriptSide Earlier,ManuscriptSide Later) Compare(EvidenceLibrary db,string folder,string earlier,string later,string earlierTerm,string laterTerm,CancellationToken ct)
    {
        if(earlier.Equals(later,StringComparison.OrdinalIgnoreCase))throw new IOException("Choose two different chapters or source files.");
        if(string.IsNullOrWhiteSpace(laterTerm))laterTerm=earlierTerm;
        return (Find(db,folder,earlier,Matcher(earlierTerm),ct),Find(db,folder,later,Matcher(laterTerm),ct));
    }
    static Regex Matcher(string term)
    {
        term=term.Trim();
        if(term.Length is <2 or >120||!term.Any(char.IsLetterOrDigit))
            throw new IOException("Enter a name or exact phrase between 2 and 120 characters.");
        return new Regex(@"(?<![\p{L}\p{N}_])"+Regex.Escape(term)+@"(?![\p{L}\p{N}_])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    }
    static ManuscriptSide Find(EvidenceLibrary db,string folder,string file,Regex match,CancellationToken ct)
    {
        try{
            var source=db.ReadIndexedFile(folder,file,ct,out bool partial);
            int matches=0;var excerpts=new List<LibrarySource>();
            foreach(var passage in source){
                ct.ThrowIfCancellationRequested();
                if(!match.IsMatch(passage.Text))continue;
                matches++;if(excerpts.Count<8)excerpts.Add(passage);
            }
            return new(file,source.Length,matches,partial,
                partial?"Partial extraction; missing text may contain more matches.":"Review is limited to this chapter’s extracted passages.",excerpts.ToArray());
        }catch(OperationCanceledException){throw;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {return new(file,0,0,true,"Unavailable or stale: the original could not be re-read safely.",[]);}
    }
}

public sealed partial class MainWindow
{
    Task ShowManuscriptContinuity()=>ShowManuscriptContinuityCore(this,null);
    async Task ShowManuscriptContinuityCore(Window owner,string? selectedFolder)
    {
        if(busy||sendingRequest)return;
        var db=new EvidenceLibrary(store.Root,preferences.Folder);
        var dialog=UtilityWindow("Manuscript continuity",1040,760);
        var heading=EvidenceText("Compare two indexed chapters side by side. Use the same name or phrase in both, or enter a different expected spelling on the right. Passages are re-read from originals; no model is called and originals are never edited.");
        var folder=new ComboBox{Name="ContinuityFolder",PlaceholderText="Choose an indexed manuscript folder",HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch};
        var left=new ComboBox{Name="EarlierChapter",PlaceholderText="Earlier chapter",HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch};
        var right=new ComboBox{Name="LaterChapter",PlaceholderText="Later chapter",HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch};
        var term=new TextBox{Name="EarlierTerm",PlaceholderText="Name or exact phrase (e.g. Lir)",MaxLength=120};
        var laterTerm=new TextBox{Name="LaterTerm",PlaceholderText="Optional alternate phrase for later chapter",MaxLength=120};
        var cols=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};
        var lp=new StackPanel{Spacing=5,Children={left,term}};
        var rp=new StackPanel{Spacing=5,Children={right,laterTerm}};Grid.SetColumn(rp,1);cols.Children.Add(lp);cols.Children.Add(rp);
        var compare=Button("Compare cited passages",null);
        var note=EvidenceText("");
        var output=new Grid{Name="ContinuityResults",ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};
        var panel=new StackPanel{Margin=new Thickness(16),Spacing=8,Children={heading,folder,cols,compare,note,output}};
        dialog.Content=new ScrollViewer{Content=panel};
        using var lifetime=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        bool working=false;
        void Enable(){folder.IsEnabled=left.IsEnabled=right.IsEnabled=term.IsEnabled=laterTerm.IsEnabled=!working;
            compare.IsEnabled=!working&&left.SelectedItem!=null&&right.SelectedItem!=null;}
        async Task LoadChapters(){
            output.Children.Clear();
            if(folder.SelectedItem is not string path)return;
            working=true;Enable();note.Text="Loading the selected folder’s indexed chapter list…";
            try{
                var files=await Task.Run(()=>db.IndexedFiles(path),lifetime.Token);
                if(lifetime.IsCancellationRequested)return;
                files=files.OrderBy(UniversalDocuments.ChapterOrder).ThenBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
                left.ItemsSource=right.ItemsSource=files;left.SelectedIndex=files.Length>0?0:-1;right.SelectedIndex=files.Length>1?1:-1;
                note.Text=files.Length<2?"This scope has fewer than two readable indexed files. Refresh it in Show Sources.":$"{files.Length} readable indexed files. Only the two selected files will be compared.";
            }catch(OperationCanceledException){}
            catch(Exception e){note.Text=e.Message;}
            finally{working=false;if(!lifetime.IsCancellationRequested)Enable();}
        }
        folder.SelectionChanged+=async(_,_)=>await LoadChapters();
        compare.Click+=async(_,_)=>
        {
            if(working||folder.SelectedItem is not string f||left.SelectedItem is not string a||right.SelectedItem is not string b)return;
            var query=term.Text??"";var alt=laterTerm.Text??"";
            working=true;Enable();output.Children.Clear();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try{
                note.Text="Reading the two original chapters…";
                var sides=await Task.Run(()=>ManuscriptContinuity.Compare(db,f,a,b,query,alt,timeout.Token),timeout.Token);
                if(timeout.IsCancellationRequested)return;
                void Side(ManuscriptSide row,string title,int col){
                    var card=new StackPanel{Spacing=5};
                    card.Children.Add(EvidenceText(title+" | "+row.File));
                    card.Children.Add(EvidenceText(row.Status));
                    card.Children.Add(EvidenceText($"{row.Matches} matching passages of {row.Passages} extracted"+(row.Matches>row.Excerpts.Length?$" (first {row.Excerpts.Length} shown).":".")));
                    foreach(var excerpt in row.Excerpts)card.Children.Add(SourceRow(db,excerpt,dialog));
                    Grid.SetColumn(card,col);output.Children.Add(card);
                }
                Side(sides.Earlier,"Earlier",0);Side(sides.Later,"Later",1);
                note.Text="These are exact-text matches, not a continuity verdict. A missing result does not establish a contradiction.";
            }catch(OperationCanceledException){if(!lifetime.IsCancellationRequested)note.Text="The comparison timed out.";}
            catch(Exception e){if(!lifetime.IsCancellationRequested)note.Text=e.Message;}
            finally{working=false;if(!lifetime.IsCancellationRequested)Enable();}
        };
        try{
            var paths=db.Folders();folder.ItemsSource=paths;
            if(paths.Length==0)note.Text="No folders indexed. Add your manuscript folder in Ctrl+K → Show Sources first.";
            else folder.SelectedItem=selectedFolder!=null&&paths.Contains(selectedFolder)?selectedFolder:paths[0];
        }catch(Exception e){note.Text=e.Message;}
        Enable();await dialog.ShowDialog(owner);
    }
}

