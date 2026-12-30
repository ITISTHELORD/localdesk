using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LocalDesk;

internal static class EvidenceLibraryChecks
{
    internal static void Run(string root,CancellationToken ct)
    {
        var isolated=Path.Combine(root,"evidence-library-"+Guid.NewGuid().ToString("N"));
        var data=Directory.CreateDirectory(Path.Combine(isolated,"data")).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(isolated,"chapters")).FullName;
        var outside=Directory.CreateDirectory(Path.Combine(isolated,"outside")).FullName;
        string Ch(int n)=>Path.Combine(folder,$"Chapter {n}.txt");
        void Require(bool ok,string message){if(!ok)throw new IOException("Evidence Library: "+message);}
        try{
            for(int i=1;i<=6;i++)File.WriteAllText(Ch(i),i==1?"\n\n\"Lir,\" she said, naming the ship.":i==3?"They went back to the Lir.":$"Chapter {i} follows another journey.");
            File.WriteAllText(Path.Combine(outside,"Unselected.txt"),"Lir outside-only unapproved");
            File.WriteAllText(Path.Combine(folder,"unsupported.png"),"not readable text");
            var docx=Path.Combine(folder,"cargo.docx");
            using(var zip=ZipFile.Open(docx,ZipArchiveMode.Create))
            using(var writer=new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:tbl><w:tr><w:tc><w:p><w:r><w:t>CargoManifest 42</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>""");
            var library=new EvidenceLibrary(data,isolated);
            Require(library.Folders().Length==0&&library.Find(folder,"Lir",ct).Length==0,"default enrollment was not empty");
            bool denied=false;try{library.Refresh(outside,ct);}catch(IOException){denied=true;}
            Require(denied,"unapproved sibling was indexed");
            library.Add(folder);
            var first=library.Refresh(folder,ct);
            Require(first.Changed==7&&first.Unsupported==1&&first.Skipped==0,"unexpected initial coverage "+first.Summary);
            var reopened=new EvidenceLibrary(data,isolated);
            var hit=reopened.Find(folder,"Where is Lir named?",ct);
            Require(hit.Length==2&&hit.Any(h=>h.Relative=="Chapter 3.txt")&&hit.Any(h=>h.Relative=="Chapter 1.txt"&&h.Line==3),"persistent multi-chapter retrieval failed");
            Require(reopened.Find(outside,"unapproved",ct).Length==0&&reopened.Find(folder,"\" * () OR ",ct).Length==0,"scope or FTS escaping failed");
            Require(reopened.VerifySource(hit.First(h=>h.Relative=="Chapter 1.txt"),ct)==Ch(1),"location did not resolve");
            var table=reopened.Find(folder,"CargoManifest",ct).Single();
            Require(table.Location.Contains("Table 1 row 1",StringComparison.Ordinal),"DOCX table provenance missing: "+table.Location);
            File.WriteAllText(Ch(1),"A completely different passage.");File.Delete(Ch(3));
            denied=false;try{reopened.VerifySource(hit.First(h=>h.Relative=="Chapter 1.txt"),ct);}catch(IOException){denied=true;}
            Require(denied,"stale citation reopened after source changed");
            var update=reopened.Refresh(folder,ct);
            Require(update.Changed==1&&update.Unchanged==5&&update.Removed==1&&reopened.Find(folder,"Lir",ct).Length==0,"incremental refresh failed: "+update.Summary);
            Require(reopened.Refresh(folder,ct,true).Changed==6,"explicit rebuild did not revisit files");
            reopened.Remove(folder);
            Require(reopened.Folders().Length==0&&reopened.Find(folder,"CargoManifest",ct).Length==0&&File.Exists(docx)&&File.Exists(Ch(1)),
                "unindex changed original data or kept stale citations");
        }finally{Directory.Delete(isolated,true);}
        File.WriteAllText(Path.Combine(root,"evidence-library-result.txt"),
            "PASS: explicit enrollment, persisted search, six-chapter references, exact text line, DOCX table row, scoping, stale source denial, incremental refresh/rebuild, and unindex keeping originals.");
    }
}

public sealed partial class MainWindow
{
    async Task CheckEvidenceLibraryWindow(Task palette,Button launch)
    {
        var fixture=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(store.Root)!,"source-check-"+Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(fixture,"Sources.txt"),"\nLir is the name of the ship.");
        var library=new EvidenceLibrary(store.Root,preferences.Folder);library.Add(fixture);
        async Task Wait(Func<bool> ok,string context){
            for(int i=0;i<80;i++){
                await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                if(ok())return;
                await Task.Delay(50);
            }
            throw new IOException("Evidence Library UI: "+context);
        }
        try{
            launch.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Wait(()=>OwnedWindows.Any(w=>w.Title=="Show Sources | Evidence Library"),"palette did not open the actual window");
            var sourceWindow=OwnedWindows.Single(w=>w.Title=="Show Sources | Evidence Library");
            var panel=(StackPanel)((ScrollViewer)sourceWindow.Content!).Content!;
            panel.Children.OfType<TextBox>().Single().Text="Lir";
            panel.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b=>Equals(b.Content,"Find sources")).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            var matches=panel.Children.OfType<StackPanel>().Single();
            await Wait(()=>matches.Children.OfType<Expander>().Any(),"no offline search result");
            var hit=matches.Children.OfType<Expander>().Single();
            if(hit.Header is not string title||!title.Contains("Sources.txt | line 2"))throw new IOException("Evidence Library UI displayed the wrong citation.");
            ((StackPanel)hit.Content!).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Wait(()=>sourceWindow.OwnedWindows.Any(w=>w.Title=="Cited passage"),"source dialog did not reopen the original passage");
            var citation=sourceWindow.OwnedWindows.Single(w=>w.Title=="Cited passage");
            var view=(StackPanel)((ScrollViewer)citation.Content!).Content!;
            if(view.Children.OfType<SelectableTextBlock>().All(t=>t.Text!="Lir is the name of the ship."))throw new IOException("Evidence Library UI did not read the cited text.");
            citation.Close();sourceWindow.Close();await palette;
        }finally{library.Remove(fixture);Directory.Delete(fixture,true);}
    }
}

