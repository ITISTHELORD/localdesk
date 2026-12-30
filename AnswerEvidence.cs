using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace LocalDesk;

internal sealed record AnswerSourceCheck(string Status,string Detail,SourcePassage? Passage=null,string? Path=null);

internal static class AnswerEvidence
{
    internal static AnswerSourceCheck Resolve(EvidenceReference reference,IEnumerable<string> paths,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(reference.Id)||string.IsNullOrWhiteSpace(reference.File)||string.IsNullOrWhiteSpace(reference.SourceHash))
            return new("Unverified","The saved reference lacks a complete source identity.");
        var candidates=paths.Take(UniversalDocuments.MaxFiles).Where(path=>!string.IsNullOrWhiteSpace(path)
            &&Path.GetFileName(path).Equals(reference.File,StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        if(candidates.Length==0)return new("Unverified","This answer did not retain an original path for this citation.");
        bool readable=false,unverifiable=false,changed=false;
        foreach(var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try{
                if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)
                    ||(OperatingSystem.IsWindows()&&new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
                    ||!UniversalDocuments.ReadablePath(path)||WorkspaceScope.HasReparsePoint(path)
                    ||File.GetAttributes(path).HasFlag(FileAttributes.Offline))continue;
                var file=new FileInfo(path);
                long length=file.Length;var last=file.LastWriteTimeUtc;var created=file.CreationTimeUtc;
                var doc=UniversalDocuments.Read(path,ct);
                if(!doc.Complete){unverifiable=true;continue;}
                file.Refresh();readable=true;
                if(length!=file.Length||last!=file.LastWriteTimeUtc||created!=file.CreationTimeUtc
                    ||WorkspaceScope.HasReparsePoint(path)||PersistentVectors.Hash(doc.Text)!=reference.SourceHash){changed=true;continue;}
                var resolved=new EvidenceIndex([doc]).Find(reference.Id);
                if(resolved?.Reference==reference)
                    return new("Verified passage","LocalDesk re-read the original and matched the saved text hash and passage ID. This verifies the excerpt, not the model's interpretation.",resolved,path);
                unverifiable=true;
            }catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            { }
        }
        if(changed&&!unverifiable)return new("Stale","The original no longer matches the text saved with this answer. Ask again for current citations.");
        if(readable||unverifiable)return new("Unverified","The saved passage ID and location could not be matched reliably.");
        return new("Unavailable","The original is missing, outside safe local access, or unreadable.");
    }
}

public sealed partial class MainWindow
{
    void AddAnswerEvidence(StackPanel body,ChatMessage message)
    {
        if(message.Role!="assistant")return;
        if(message.DocumentEvidence.Count==0&&message.DocumentSources.Count==0&&message.ArchiveCoverage.Count==0&&message.ArchiveEvidence.Count==0)return;
        body.Children.Add(AnswerEvidencePanel(message,this));
    }

    Expander AnswerEvidencePanel(ChatMessage message,Window owner)
    {
        var panel=new StackPanel{Spacing=5};
        if(!string.IsNullOrWhiteSpace(message.EvidenceNote))panel.Children.Add(EvidenceText(message.EvidenceNote));
        if(message.DocumentSources.Count>0)
            panel.Children.Add(EvidenceText($"{message.DocumentSources.Count} saved document source paths; this is the input scope, not a count of fully read files."));
        if(message.DocumentEvidence.Count==0&&message.DocumentSources.Count>0)
            panel.Children.Add(EvidenceText("No exact passage citations were saved for this answer."));
        if(message.DocumentEvidence.Count>0)
            panel.Children.Add(EvidenceText("Saved model citations. Open a passage to recheck its local original before relying on it."));
        foreach(var reference in message.DocumentEvidence.Take(24))
        {
            var label=$"[{reference.Id}] {reference.File} | {reference.Location}";
            panel.Children.Add(Button(label,async(_,_)=>await OpenAnswerCitation(message,reference,owner)));
        }
        if(message.DocumentEvidence.Count>24)panel.Children.Add(EvidenceText("Showing the first 24 saved citations."));
        foreach(var coverage in message.ArchiveCoverage.Take(12)){
            panel.Children.Add(EvidenceText($"{coverage.Name}: {coverage.NamesInspected}/{coverage.Files} entries inspected, {coverage.TextComplete}/{coverage.TextRead} text reads complete, {coverage.ReadFailures} read failures. "+(coverage.InventoryComplete?"Inventory complete.":"Inventory incomplete.")));
        }
        if(message.ArchiveEvidence.Count>0){
            panel.Children.Add(EvidenceText("Saved archive excerpts from the original run; not independently rechecked here."));
            foreach(var evidence in message.ArchiveEvidence.Take(10))
                panel.Children.Add(new Expander{Header=$"[{evidence.Id}] {evidence.Archive} | {evidence.Entry}"+(evidence.Complete?"":" (partial)"),
                    Content=new SelectableTextBlock{Text=evidence.Excerpt,TextWrapping=TextWrapping.Wrap}});
        }
        return new Expander{Header="Answer evidence and coverage",Content=panel};
    }
    async Task OpenAnswerCitation(ChatMessage message,EvidenceReference reference,Window owner)
    {
        if(!owner.IsVisible)return;
        var title=reference.File+" | "+reference.Location;
        var label=$"[{reference.Id}] {title}";
        bool mayDock=ReferenceEquals(owner,this);
        if(mayDock)ShowPremiumDock("Checking citation",EvidenceText("Re-reading the local original…"),title);
        int request=BeginPremiumDockRequest();
        string chatId=current.Id;
        AnswerSourceCheck proof;
        using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try{
            var paths=message.DocumentSources.ToArray();
            proof=await Task.Run(()=>AnswerEvidence.Resolve(reference,paths,lifetime.Token),lifetime.Token);
        }
        catch(OperationCanceledException){proof=new("Unverified","Re-reading the original timed out.");}
        catch(Exception){proof=new("Unavailable","The original could not be re-read safely.");}
        if(!owner.IsVisible||current.Id!=chatId||!IsPremiumDockRequestCurrent(request))return;

        var view=new StackPanel{Spacing=8,Children={EvidenceText(label),EvidenceText(proof.Detail)}};
        if(proof.Passage!=null&&proof.Path!=null){
            view.Children.Add(new SelectableTextBlock{Text=proof.Passage.Text,TextWrapping=TextWrapping.Wrap});
            var actions=new WrapPanel();
            actions.Children.Add(Button("Copy exact excerpt",async(_,_)=>
            {
                try{if(Clipboard is {} clipboard)await clipboard.SetTextAsync(proof.Passage.Text);}catch(Exception e){status.Text="Could not copy excerpt: "+e.Message;}
            }));
            actions.Children.Add(Button("Show file in Explorer",(_,_)=>{
                if(File.Exists(proof.Path)&&!WorkspaceScope.HasReparsePoint(proof.Path))RevealFile(proof.Path);
            }));
            view.Children.Add(actions);
        }
        var resultTitle="Answer citation | "+proof.Status;
        if(mayDock&&CanShowPremiumDock){
            view.Children.Add(Button("Recheck original",async(_,_)=>await OpenAnswerCitation(message,reference,owner)));
            if(ShowPremiumDock(resultTitle,view,title))return;
        }

        // Preserve the established accessible dialog on smaller or unmounted workspaces.
        var dialog=UtilityWindow(resultTitle,810,540);
        view.Margin=new Thickness(16);
        view.Children.Add(Button("Close",(_,_)=>dialog.Close()));
        dialog.Content=new ScrollViewer{Content=view};
        await dialog.ShowDialog(owner);
    }
}

