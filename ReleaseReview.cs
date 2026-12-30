using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace LocalDesk;

internal static class ReleaseReview
{
    static SortedDictionary<string,string> Snapshot(string root,CancellationToken ct){
        if(!Directory.Exists(root)||WorkspaceScope.IsBroad(root,"")||WorkspaceScope.HasReparsePoint(root))throw new IOException("Choose a specific non-linked kit folder.");
        var files=new SortedDictionary<string,string>(StringComparer.Ordinal);
        long total=0;int visited=0;
        void Add(string name,Stream stream,long size){
            if(size>64L*1024*1024||size<0||(total+=size)>512L*1024*1024||files.Count>=5000)throw new IOException("Kit exceeds comparison limits.");
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buf=new byte[65536];int n;long read=0;
            while((n=stream.Read(buf))>0){ct.ThrowIfCancellationRequested();if((read+=n)>size)throw new IOException("Entry size changed.");hash.AppendData(buf,0,n);}
            if(read!=size||!files.TryAdd(name,Convert.ToHexString(hash.GetHashAndReset())))throw new IOException("Changed or ambiguous kit entry: "+name);
        }
        var dirs=new Stack<string>();dirs.Push(root);
        while(dirs.TryPop(out var dir))foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
            ct.ThrowIfCancellationRequested();if(++visited>6000)throw new IOException("Kit inventory limit exceeded.");
            if(WorkspaceScope.HasReparsePoint(path)||BasaltNativeTools.Sensitive(Path.GetFileName(path)))continue;
            if(Directory.Exists(path)){dirs.Push(path);continue;}
            string rel=Path.GetRelativePath(root,path).Replace('\\','/');
            if(!rel.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){
                using var f=File.OpenRead(path);Add(rel,f,f.Length);continue;
            }
            if(new FileInfo(path).Length>256L*1024*1024)throw new IOException("ZIP exceeds comparison limit.");
            string group=Regex.Replace(rel,@"(?i)[-_]v?\d+\.\d+(?:\.\d+)*(?=\.zip$)","");
            using var z=ZipFile.OpenRead(path);
            if(z.Entries.Count>5000)throw new IOException("ZIP entry limit exceeded.");
            foreach(var entry in z.Entries){
                string id=entry.FullName.Replace('\\','/');
                if(entry.Name.Length==0||id.Split('/').Any(s=>s.Length==0||s is "." or ".."||BasaltNativeTools.Sensitive(s))||id.Contains(':'))continue;
                using var f=entry.Open();Add(group+"!"+id,f,entry.Length);
            }
        }
        return files;
    }
    static string[] Findings(string root,CancellationToken ct)=>ProjectAudit.Run(root,"",ct).Split('\n').Where(s=>s.StartsWith("- **P")&&s.Contains("** ")).Select(s=>s.Split(" Evidence:")[0].Trim()).Distinct().ToArray();
    internal static string Compare(string older,string newer,CancellationToken ct){
        if(Path.GetFullPath(older).TrimEnd('\\').Equals(Path.GetFullPath(newer).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))throw new IOException("Choose two different kits.");
        var a=Snapshot(older,ct);var b=Snapshot(newer,ct);
        var report=new StringBuilder($"Earlier: {Path.GetFileName(older)}\nLater: {Path.GetFileName(newer)}\nCompared {a.Count} and {b.Count} eligible files and ZIP members by SHA-256. Version suffixes on ZIP names are ignored. Hidden, sensitive and linked entries are skipped.\n");
        void Section(string title,IEnumerable<string> rows){var list=rows.ToArray();report.AppendLine($"\n{title} ({list.Length})");foreach(string row in list.Take(150))report.AppendLine(row);if(list.Length>150)report.AppendLine($"… {list.Length-150} more");}
        var changed=a.Keys.Intersect(b.Keys).Where(k=>a[k]!=b[k]).ToArray();
        Section("Changed",changed);Section("Added",b.Keys.Except(a.Keys));Section("Removed",a.Keys.Except(b.Keys));
        var oldFacts=Findings(older,ct);var newFacts=Findings(newer,ct);
        Section("Still flagged",oldFacts.Intersect(newFacts));Section("Newly flagged",newFacts.Except(oldFacts));Section("Earlier finding no longer detected — verify resolution",oldFacts.Except(newFacts));
        report.AppendLine("\nVerification: rerun affected tests and check changed runtime paths. Historical reports and disappearing text alone cannot establish that an issue was fixed.");
        return report.ToString();
    }
    internal static string History(string root,CancellationToken ct){
        if(!Directory.Exists(Path.Combine(root,".git"))&&!File.Exists(Path.Combine(root,".git")))return "";
        string git=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Git","cmd","git.exe");
        if(!File.Exists(git))return "\n### Git history\nGit for Windows unavailable.";
        try{
            var psi=new ProcessStartInfo(git){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"--no-pager","-c","log.showSignature=false","log","--no-ext-diff","--no-textconv","--no-renames","--no-merges","-60","--pretty=format:%x1e%s","--name-only","--","."})psi.ArgumentList.Add(arg);
            using var p=Process.Start(psi)!;using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(5000);
            using var stop=limit.Token.Register(()=>{try{p.Kill(true);}catch(InvalidOperationException){}});
            var counts=new Dictionary<string,(int Touch,int Fix)>();bool fix=false;int chars=0,commits=0;
            var err=p.StandardError.BaseStream.CopyToAsync(Stream.Null,limit.Token);
            while(p.StandardOutput.ReadLine() is {} line){
                if((chars+=line.Length+1)>2000000){p.Kill(true);return "\n### Git history\nHistory output exceeded the review limit.";}
                if(line.StartsWith('\u001e')){commits++;fix=Regex.IsMatch(line[1..],@"\b(fix(?:es|ed)?|bug|regression|hotfix|repair)\b",RegexOptions.IgnoreCase);continue;}
                if(string.IsNullOrWhiteSpace(line)||line.Split('/').Any(BasaltNativeTools.Sensitive))continue;
                var prev=counts.GetValueOrDefault(line);counts[line]=(prev.Touch+1,prev.Fix+(fix?1:0));
            }
            p.WaitForExit();ct.ThrowIfCancellationRequested();
            if(p.ExitCode!=0||limit.IsCancellationRequested)return "\n### Git history\nHistory unavailable or time limit reached.";
            err.GetAwaiter().GetResult();
            var top=counts.Where(x=>x.Value.Touch>=2).OrderByDescending(x=>x.Value.Fix).ThenByDescending(x=>x.Value.Touch).ThenBy(x=>x.Key,StringComparer.Ordinal).Take(8);
            return $"\n### Git history\n{commits} recent non-merge commits reviewed. Repeated changes are inspection leads. Fix counts use commit subject keywords.\n"+string.Join("\n",top.Select(x=>$"- {x.Key}: {x.Value.Touch} commits, {x.Value.Fix} fix-labelled"))+"\n";
        }catch(Exception e) when(!ct.IsCancellationRequested&&(e is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)){return "\n### Git history\nLocal history could not be read.";}
    }
}

public sealed partial class MainWindow
{
    async Task CompareSubmissionKits(){
        if(busy||sendingRequest)return;
        async Task<string?> Pick(string title)=>(await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title=title,AllowMultiple=false})).FirstOrDefault()?.TryGetLocalPath();
        var old=await Pick("Select the earlier submission kit");if(old==null)return;
        var next=await Pick("Select the later submission kit");if(next==null)return;
        var dlg=UtilityWindow("Submission kit comparison",900,720);
        var output=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=Avalonia.Media.TextWrapping.Wrap,Text="Comparing kits…"};
        using var cancel=new CancellationTokenSource();dlg.Closed+=(_,_)=>cancel.Cancel();
        dlg.Content=new ScrollViewer{Content=output};
        async Task Load(){try{output.Text=await Task.Run(()=>ReleaseReview.Compare(old,next,cancel.Token),cancel.Token);}catch(Exception e){output.Text=e.Message;}}
        var loading=Load();await dlg.ShowDialog(this);await loading;
    }
}
