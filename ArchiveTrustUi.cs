using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
public sealed partial class MainWindow
{
    async Task ShowArchiveTrust()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Native archive trust",760,560);
        var body=new StackPanel{Margin=new Thickness(22),Spacing=10};
        body.Children.Add(EvidenceText("Authorize only files you trust. LocalDesk verifies the exact SHA-256 contents before decoding. Modified archives require approval again. Native parsers are not sandboxed. Nothing is executed from the ZIP; Blender auto-execution is disabled."));
        var list=new StackPanel{Spacing=8};
        var note=EvidenceText("");
        async Task Refresh()
        {
            list.Children.Clear();
            var paths=pendingFiles.Concat(ArchiveInvestigation.References(current)).Where(f=>LargeArchives.IsZip(f.SourcePath)).Select(f=>Path.GetFullPath(f.SourcePath)).Concat(preferences.TrustedArchives.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
            if(paths.Length==0)list.Children.Add(EvidenceText("Attach ZIP files to your draft, or open a conversation with ZIP attachments, then return here."));
            foreach(var path in paths){
                var row=new StackPanel{Spacing=4};
                row.Children.Add(EvidenceText(path));
                var label=preferences.TrustedArchives.ContainsKey(path)?"Revoke authorization":"Authorize exact file";
                var b=Button(label,async(_,_)=>{
                    if(busy||sendingRequest)return;
                    dlg.IsEnabled=false;
                    try{
                        if(preferences.TrustedArchives.ContainsKey(path)){preferences.TrustedArchives.Remove(path);note.Text="Authorization removed.";}
                        else{
                            if(!File.Exists(path)||LargeArchives.SizeOf(path)>LargeArchives.MaxArchive)throw new IOException("File unavailable or exceeds ZIP size limit.");
                            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(2));note.Text="Checking file fingerprint…";
                            preferences.TrustedArchives[path]=await ArchiveTrust.Hash(path,ct.Token);
                            preferences.ArchiveNativeDecode=true;
                            note.Text="Exact archive version authorized. Native decoding enabled for authorized files only.";
                        }
                        preferences.Save(store.Root);await Refresh();
                    }catch(Exception e){note.Text=e.Message;}
                    finally{dlg.IsEnabled=true;}
                });
                row.Children.Add(b);list.Children.Add(row);
            }
            await Task.CompletedTask;
        }
        body.Children.Add(list);body.Children.Add(note);
        body.Children.Add(Button("Close",(_,_)=>dlg.Close()));dlg.Content=new ScrollViewer{Content=body};await Refresh();await dlg.ShowDialog(this);
    }
}
