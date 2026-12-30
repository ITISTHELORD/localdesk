using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LocalDesk;

internal sealed record ProjectHit(string Path,string Relative,int Line,string Excerpt,int Score)
{
    public override string ToString()=>$"{Relative}:{Line}\n{Excerpt}";
}

internal sealed partial class ProjectSearchIndex(string root,string? dataRoot=null)
{
    const int MaxFiles=4000;
    const long MaxBytes=48L*1024*1024;
    readonly Dictionary<string,IndexedSource> documents=new(StringComparer.OrdinalIgnoreCase);
    bool hydrated,cacheSaved;
    internal int ReusedFiles {get;private set;}
    internal string? CacheError {get;private set;}
    internal void Clear(){documents.Clear();hydrated=true;cacheSaved=false;if(dataRoot!=null)File.Delete(RepositoryCache.Location(dataRoot,root));}

    internal int FileCount=>documents.Count;
    internal ImpactReport Impact(string query,CancellationToken ct){Refresh(ct);return RepositoryImpact.Analyze(root,documents,query,ct);}
    internal List<SourceRelation> Relationships(string query,CancellationToken ct){Refresh(ct);return DependencyHints.Find(root,documents,query,ct);}
    internal IReadOnlyList<ProjectHit> Search(string query,CancellationToken ct)
    {
        Refresh(ct);
        var terms=Regex.Matches(query,"[\\p{L}\\p{N}_]{2,}").Select(m=>m.Value)
            .Where(term=>!StopWords.Contains(term)).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
        if(terms.Length==0)return [];
        var results=new List<ProjectHit>();
        var exact=new Regex(@"\b(?:"+string.Join("|",terms.Select(Regex.Escape))+@")\b",RegexOptions.IgnoreCase);
        var declaration=new Regex(@"\b(class|interface|record|struct|enum|def|function|fn)\s+\w+",RegexOptions.IgnoreCase);
        foreach(var document in documents)
        {
            ct.ThrowIfCancellationRequested();
            var relative=Path.GetRelativePath(root,document.Key);
            var fileMatch=terms.Any(term=>relative.Contains(term,StringComparison.OrdinalIgnoreCase));
            var hits=new List<ProjectHit>(4);
            for(int i=0;i<document.Value.Lines.Length;i++)
            {
                var line=document.Value.Lines[i];
                // Short lines cost more to marshal than to scan with .NET's vectorized search.
                int matches=0;
                foreach(string term in terms)
                    if(line.Contains(term,StringComparison.OrdinalIgnoreCase))matches++;
                if(matches==0)continue;
                int score=3*matches+(line.Contains(query,StringComparison.OrdinalIgnoreCase)?16:0);
                if(exact.IsMatch(line))score+=4;
                if(declaration.IsMatch(line))score+=5;
                if(fileMatch)score+=3;
                // Keep the first four best hits, preserving line order for equal scores.
                if(hits.Count==4 && score<=hits[3].Score)continue;
                int at=hits.Count;
                while(at>0 && hits[at-1].Score<score)at--;
                if(hits.Count==4)hits.RemoveAt(3);
                hits.Insert(at,new(document.Key,relative,i+1,line.Length>300?line[..300]+"…":line,score));
            }
            if(hits.Count==0&&fileMatch)hits.Add(new(document.Key,relative,1,"File name matches",2));
            results.AddRange(hits);
        }
        return results.OrderByDescending(item=>item.Score).ThenBy(item=>item.Relative,StringComparer.OrdinalIgnoreCase).ThenBy(item=>item.Line).Take(32).ToArray();
    }

    internal string SymbolMap(string task,CancellationToken ct){
        var input=documents.Select(d=>new ProjectSymbolMap.Input(Path.GetRelativePath(root,d.Key),string.Join("\n",d.Value.Lines)))
            .Where(s=>!s.Path.Split(Path.DirectorySeparatorChar).Any(BasaltNativeTools.Sensitive));
        return ProjectSymbolMap.Render(input,task,ct);
    }
    static readonly HashSet<string> StopWords=new(["the","and","for","with","this","that","can","please","from","file","add","make"],StringComparer.OrdinalIgnoreCase);

    private void Refresh(CancellationToken ct)
    {
        ReusedFiles=0;CacheError=null;
        if(!hydrated&&dataRoot!=null){hydrated=true;try{foreach(var pair in RepositoryCache.Read(RepositoryCache.Location(dataRoot,root),root))documents[pair.Key]=pair.Value;}catch(Exception e) when(e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException){CacheError=e.Message;}}
        var folders=new Queue<string>();
        folders.Enqueue(root);
        var kept=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int visited=0,entries=0;
        long bytes=0;
        while(folders.TryDequeue(out var folder)&&visited++<1500&&entries<24000&&kept.Count<MaxFiles)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if(WorkspaceScope.HasReparsePoint(folder))continue;
                // Directory enumeration already supplies attributes, size and timestamps.
                // Only unchanged, previously vetted entries can use this metadata shortcut.
                foreach(var info in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if(entries++>=24000||kept.Count>=MaxFiles)break;
                    ct.ThrowIfCancellationRequested();
                    var file=info.FullName;
                    if((info.Attributes & FileAttributes.ReparsePoint)!=0 || !RepositoryCache.AllowedName(file))continue;
                    var name=info.Name;
                    if(name.StartsWith('.')||name.Contains("secret",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".min.js",StringComparison.OrdinalIgnoreCase)||
                        name.EndsWith(".lock",StringComparison.OrdinalIgnoreCase)||name.Equals("package-lock.json",StringComparison.OrdinalIgnoreCase))continue;
                    try
                    {
                        if(info.Length>(info.Extension.Equals(".cs",StringComparison.OrdinalIgnoreCase)?512:384)*1024||bytes+info.Length>MaxBytes)continue;
                        if(!documents.TryGetValue(file,out var prior)||prior.Bytes!=info.Length||prior.Modified!=info.LastWriteTimeUtc)
                        {
                            // Always recheck the complete path immediately before a disk read.
                            if(!RepositoryCache.Allowed(file))continue;
                            cacheSaved=false;
                            documents[file]=new(info.Length,info.LastWriteTimeUtc,File.ReadAllLines(file));
                        }
                        else ReusedFiles++;
                        kept.Add(file);
                        bytes+=info.Length;
                    }
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
                }
                foreach(var child in Directory.EnumerateDirectories(folder).Take(300))
                    if(folders.Count<1500&&!WorkspaceScope.Excluded.Contains(Path.GetFileName(child))&&!new[]{"dist","build","coverage","release-backups","repository-index","data"}.Contains(Path.GetFileName(child),StringComparer.OrdinalIgnoreCase)&&!Path.GetFileName(child).StartsWith('.'))folders.Enqueue(child);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        foreach(var file in documents.Keys.Where(path=>!kept.Contains(path)).ToArray()){
            cacheSaved=false;
            documents.Remove(file);
        }
        if(dataRoot!=null)try{
            var path=RepositoryCache.Location(dataRoot,root);
            if(!cacheSaved || !File.Exists(path)){
                RepositoryCache.Save(path,root,documents,ct);
                cacheSaved=true;
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){
            cacheSaved=false;CacheError=e.Message;
        }
    }
}

public sealed partial class MainWindow
{
    ProjectSearchIndex? projectIndex;
    string? indexRoot;

    async Task ShowProjectSearch()
    {
        if(busy)return;
        CommitProject();
        if(!Directory.Exists(current.Project)||WorkspaceScope.IsBroad(current.Project,preferences.Folder))
        {status.Text="Choose a specific source folder in Project agent before indexing.";return;}
        var root=current.Project;
        if(!string.Equals(root,indexRoot,StringComparison.OrdinalIgnoreCase)){indexRoot=root;projectIndex=new(root,store.Root);}
        var index=projectIndex!;
        var dialog=UtilityWindow("Search project files",850,650);
        var layout=new Grid {Margin=new Thickness(20),RowDefinitions=new RowDefinitions("Auto,*,Auto")};
        var top=new StackPanel {Spacing=7};
        var query=new TextBox {PlaceholderText="Search source and notes",MaxLength=350};
        var search=Button("Search and refresh index",null);
        var info=EvidenceText(root+" · Local disk cache stores source text. Clear it below if needed.");
        var auto=new CheckBox{Content="Use indexed source hints and scoped memories in this project agent chat",IsChecked=current.UseRepositoryContext};
        auto.IsCheckedChanged+=(_,_)=>{current.UseRepositoryContext=auto.IsChecked==true;current.IndexRevision=1;Save();};
        top.Children.Add(query);top.Children.Add(search);top.Children.Add(auto);top.Children.Add(info);
        layout.Children.Add(top);
        var list=new ListBox {SelectionMode=SelectionMode.Multiple};
        Grid.SetRow(list,1);layout.Children.Add(list);
        using var lifetime=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>lifetime.Cancel();
        async Task Search()
        {
            var term=query.Text?.Trim();
            if(!search.IsEnabled||string.IsNullOrWhiteSpace(term))return;
            search.IsEnabled=false;
            info.Text="Updating the local file index…";
            try
            {
                var results=await Task.Run(()=>{lock(index)return index.Search(term,lifetime.Token);},lifetime.Token);
                list.ItemsSource=results;
                info.Text=$"{index.FileCount:N0} text files indexed · {index.ReusedFiles:N0} reused · {results.Count:N0} matches"+(index.CacheError==null?"":" · cache unavailable");
            }
            catch(OperationCanceledException) { }
            catch(Exception e){info.Text="Search failed: "+e.Message;}
            finally {search.IsEnabled=true;}
        }
        search.Click+=async(_,_)=>await Search();
        query.KeyDown+=async(_,e)=>{if(e.Key==Avalonia.Input.Key.Enter){e.Handled=true;await Search();}};
        var actions=new WrapPanel {Orientation=Orientation.Horizontal};
        actions.Children.Add(Button("Find symbol references",async(_,_)=>{if(!search.IsEnabled||string.IsNullOrWhiteSpace(query.Text))return;search.IsEnabled=false;try{var q=query.Text;var rows=await Task.Run(()=>{lock(index)return index.Relationships(q,lifetime.Token);},lifetime.Token);var window=UtilityWindow("Possible code dependencies",850,610);window.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={EvidenceText("Heuristic cross-file symbol references; not compiler-resolved dependencies. Verify before editing."),new ListBox{ItemsSource=rows,Height=420},Button("Close",(_,_)=>window.Close())}}};await window.ShowDialog(dialog);}catch(Exception e){info.Text=e.Message;}finally{search.IsEnabled=true;}}));
        actions.Children.Add(Button("Analyse change impact",async(_,_)=>{
            if(!search.IsEnabled||string.IsNullOrWhiteSpace(query.Text))return;
            search.IsEnabled=false;try{
                string term=query.Text.Trim();
                var result=await Task.Run(()=>{lock(index)return index.Impact(term,lifetime.Token);},lifetime.Token);
                var window=UtilityWindow("Repository change impact",850,650);
                string Header=$"{result.Files} C# files; {result.Edges} possible edges; roots: {string.Join(", ",result.Roots)}"+(result.Limited?" (bounded/truncated scan)":"");
                var text=string.Join("\n",new[]{Header,"Potential consumers and tests:"}.Concat(result.Consumers.Select(r=>r.ToString())).Concat(new[]{"Dependencies:"}).Concat(result.Dependencies.Select(r=>r.ToString())));
                window.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={EvidenceText("Syntax-based C# type references, up to four levels. Not a complete compiler call graph; ambiguous symbols omitted."),EvidenceText(Header),EvidenceText("Potential affected files (test names highlighted)"),new ListBox{ItemsSource=result.Consumers,Height=210},EvidenceText("Dependencies"),new ListBox{ItemsSource=result.Dependencies,Height=180},Button("Add impact evidence to draft",(_,_)=>{input.Text=(input.Text??"")+"\n\nRepository impact hints (verify before editing):\n"+text[..Math.Min(text.Length,12000)];window.Close();dialog.Close();}),Button("Close",(_,_)=>window.Close())}}};
                await window.ShowDialog(dialog);
            }catch(Exception e){info.Text=e.Message;}finally{search.IsEnabled=true;}
        }));
        actions.Children.Add(Button("Clear repository index",(_,_)=>{if(!search.IsEnabled)return;try{lock(index)index.Clear();list.ItemsSource=null;info.Text="Repository cache cleared.";}catch(Exception e){info.Text=e.Message;}}));
        actions.Children.Add(Button("Preview selected file",async(_,_)=>{if(list.SelectedItem is ProjectHit hit)await PreviewFile(hit.Path,dialog,name:hit.Relative+":"+hit.Line,firstLine:hit.Line);}));
        actions.Children.Add(Button("Save selected to research notebook",(_,_)=>{
            try{
                var selected=list.SelectedItems?.OfType<ProjectHit>().Take(12).ToArray()??[];
                if(selected.Length==0){info.Text="Select source excerpts first.";return;}
                int count=SaveNotebookSources(selected.Select(h=>ResearchNotebook.Create(NotebookScope(),h.Relative,h.Path+":"+h.Line,query.Text??"",h.Excerpt)));
                info.Text=$"Saved {count} new source excerpt(s). Review them in the research notebook.";
            }catch(Exception e){info.Text=e.Message;}
        }));
        actions.Children.Add(Button("Add citations to draft",(_,_)=>
        {
            var citations=list.SelectedItems?.OfType<ProjectHit>().Take(12).Select(hit=>$"{hit.Relative}:{hit.Line} · {hit.Excerpt}").ToArray()??[];
            if(citations.Length>0)input.Text=(input.Text??"").TrimEnd()+"\n\nProject excerpts (reference data):\n"+string.Join("\n",citations);
            dialog.Close();
        }));
        Grid.SetRow(actions,2);layout.Children.Add(actions);
        dialog.Content=layout;
        await dialog.ShowDialog(this);
    }
}
