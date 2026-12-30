using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
namespace LocalDesk;
internal sealed record ReleaseFile(string Name,long Size,string Sha256);
internal sealed record ReleaseManifest(string Version,List<ReleaseFile> Files);
internal static class ReleaseMaintenance
{
    // Root application files only. Data, models, runtimes and browser profiles are never included.
    static bool Allowed(string name)=>!string.IsNullOrWhiteSpace(name)&&Path.GetFileName(name)==name&&!name.Contains(':')&&
        (name.Equals("LocalDesk.exe",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||
         name.EndsWith(".deps.json",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".runtimeconfig.json",StringComparison.OrdinalIgnoreCase)||
         name.EndsWith(".pdb",StringComparison.OrdinalIgnoreCase));
    static string Hash(string file){using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream));}
    internal static ReleaseManifest Create(string root,string version)
    {
        if(WorkspaceScope.HasReparsePoint(root))throw new IOException("Linked release folder.");
        var files=Directory.EnumerateFiles(root).Where(p=>Allowed(Path.GetFileName(p))).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase)
            .Select(p=>{if(WorkspaceScope.HasReparsePoint(p))throw new IOException("Linked application file.");return new ReleaseFile(Path.GetFileName(p),new FileInfo(p).Length,Hash(p));}).ToList();
        if(!files.Any(x=>x.Name.Equals("LocalDesk.exe",StringComparison.OrdinalIgnoreCase))||!files.Any(x=>x.Name.Equals("LocalDesk.dll",StringComparison.OrdinalIgnoreCase)))throw new IOException("Folder does not contain a LocalDesk application build.");
        return new(version,files);
    }
    internal static ReleaseManifest Validate(string root)
    {
        var path=Path.Combine(root,"localdesk-release.json");if(!File.Exists(path)||new FileInfo(path).Length>2_000_000)throw new IOException("A LocalDesk release manifest is required.");
        var m=JsonSerializer.Deserialize<ReleaseManifest>(File.ReadAllText(path))??throw new IOException("Invalid release manifest.");
        if(m.Files==null||m.Files.Count is <2 or >1000||m.Files.Any(f=>!Allowed(f.Name))||m.Files.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=m.Files.Count||
          !m.Files.Any(f=>f.Name.Equals("LocalDesk.exe",StringComparison.OrdinalIgnoreCase))||!m.Files.Any(f=>f.Name.Equals("LocalDesk.dll",StringComparison.OrdinalIgnoreCase)))throw new IOException("Unsafe or incomplete release manifest.");
        foreach(var f in m.Files){var file=Path.Combine(root,f.Name);if(!File.Exists(file)||WorkspaceScope.HasReparsePoint(file)||new FileInfo(file).Length!=f.Size||!string.Equals(Hash(file),f.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Release validation failed: "+f.Name);}
        return m;
    }
    internal static string Backup(string root,string backups,string version)
    {
        var manifest=Create(root,version);var target=Path.Combine(backups,"release-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")[..6]);Directory.CreateDirectory(target);
        foreach(var f in manifest.Files)File.Copy(Path.Combine(root,f.Name),Path.Combine(target,f.Name));
        File.WriteAllText(Path.Combine(target,"localdesk-release.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));Validate(target);return target;
    }
    internal static void Apply(string target,string source,string backupRoot)
    {
        if(Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase))throw new IOException("Choose a separate release folder.");
        var manifest=Validate(source);
        if(WorkspaceScope.HasReparsePoint(target)||WorkspaceScope.HasReparsePoint(source)||WorkspaceScope.HasReparsePoint(backupRoot))throw new IOException("Linked folders are not supported.");
        foreach(var f in manifest.Files){var dest=Path.Combine(target,f.Name);if(File.Exists(dest)&&WorkspaceScope.HasReparsePoint(dest))throw new IOException("Linked application file.");}
        var backup=Backup(target,backupRoot,"Before update");
        var added=new List<string>();
        try
        {
            foreach(var f in manifest.Files)
            {
                var dest=Path.Combine(target,f.Name);if(File.Exists(dest)&&WorkspaceScope.HasReparsePoint(dest))throw new IOException("Linked application file.");
                if(!File.Exists(dest))added.Add(dest);
                var temp=dest+".localdesk-update-"+Guid.NewGuid().ToString("N");
                try{File.Copy(Path.Combine(source,f.Name),temp);if(Hash(temp)!=f.Sha256.ToUpperInvariant())throw new IOException("Update checksum changed.");File.Move(temp,dest,true);}finally{File.Delete(temp);}
            }
        }
        catch
        {
            foreach(var f in Validate(backup).Files)File.Copy(Path.Combine(backup,f.Name),Path.Combine(target,f.Name),true);
            foreach(var path in added)File.Delete(path);throw;
        }
    }
    internal static void Worker(string target,string source,int parentId)
    {
        var root=Path.GetFullPath(target);var backupRoot=Path.Combine(root,"release-backups");
        var helper=Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if(!string.Equals(Path.GetDirectoryName(helper),backupRoot,StringComparison.OrdinalIgnoreCase))return;
        var report=Path.Combine(backupRoot,"last-update.txt");
        try{
            try{using var parent=System.Diagnostics.Process.GetProcessById(parentId);if(!parent.WaitForExit(60000))throw new IOException("LocalDesk did not exit; update cancelled.");}catch(ArgumentException){}
            foreach(var proc in System.Diagnostics.Process.GetProcessesByName("LocalDesk")){using(proc){if(proc.Id==Environment.ProcessId)continue;string? path=null;try{path=proc.MainModule?.FileName;}catch(System.ComponentModel.Win32Exception){}if(string.Equals(path,Path.Combine(root,"LocalDesk.exe"),StringComparison.OrdinalIgnoreCase))throw new IOException("Another instance of LocalDesk is still running.");}}
            Apply(root,source,backupRoot);File.WriteAllText(report,"Update succeeded. Previous application files are in the release-backups folder. "+DateTime.Now);
        }catch(Exception e){File.WriteAllText(report,"Update failed: "+e.Message);}
    }
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"release-check-"+Guid.NewGuid().ToString("N"));var app=Path.Combine(dir,"app");var source=Path.Combine(dir,"source");var backups=Path.Combine(dir,"backups");
        Directory.CreateDirectory(app);Directory.CreateDirectory(source);Directory.CreateDirectory(backups);Directory.CreateDirectory(Path.Combine(app,"data"));
        File.WriteAllText(Path.Combine(app,"LocalDesk.exe"),"old");File.WriteAllText(Path.Combine(app,"LocalDesk.dll"),"old dll");File.WriteAllText(Path.Combine(app,"data","chat.json"),"preserve");
        File.WriteAllText(Path.Combine(source,"LocalDesk.exe"),"new");File.WriteAllText(Path.Combine(source,"LocalDesk.dll"),"new dll");
        File.WriteAllText(Path.Combine(source,"localdesk-release.json"),JsonSerializer.Serialize(Create(source,"test")));
        Apply(app,source,backups);
        if(File.ReadAllText(Path.Combine(app,"LocalDesk.exe"))!="new"||File.ReadAllText(Path.Combine(app,"data","chat.json"))!="preserve")throw new Exception("Release update failed.");
        var old=Directory.EnumerateDirectories(backups).Single();Apply(app,old,backups);
        if(File.ReadAllText(Path.Combine(app,"LocalDesk.exe"))!="old")throw new Exception("Release rollback failed.");
        File.WriteAllText(Path.Combine(source,"LocalDesk.exe"),"tampered");
        try{Validate(source);throw new Exception("Tampered release accepted.");}catch(IOException){}
    }
}
public sealed partial class MainWindow
{
    async Task ShowReleaseMaintenance()
    {
        if(busy||sendingRequest||runningPlan)return;
        var dlg=UtilityWindow("Application update and recovery",790,540);
        var note=EvidenceText("Create a verified snapshot of application binaries, or inspect a trusted local release folder. No internet update feed is configured. A manifest verifies integrity, not publisher identity. Chat data and model runtimes are separate.");
        var root=AppContext.BaseDirectory;var backups=Path.Combine(root,"release-backups");
        var folder=new TextBox{PlaceholderText="Trusted local release or backup folder"};
        var backup=Button("Create verified application backup",null);var inspect=Button("Verify selected release",null);var browse=Button("Choose release folder",null);
        var stage=Button("Prepare update or rollback",null);stage.IsEnabled=false;string? approved=null;
        folder.TextChanged+=(_,_)=>{approved=null;stage.IsEnabled=false;};
        browse.Click+=async(_,_)=>{var selected=await dlg.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Choose trusted release folder",AllowMultiple=false});if(selected.FirstOrDefault()?.TryGetLocalPath() is {} path)folder.Text=path;};
        backup.Click+=async(_,_)=>{backup.IsEnabled=false;try{var path=await Task.Run(()=>ReleaseMaintenance.Backup(root,backups,"LocalDesk 2.0 Preview"));folder.Text=path;note.Text="Verified application snapshot created: "+path;}catch(Exception e){note.Text=e.Message;}finally{backup.IsEnabled=true;}};
        inspect.Click+=async(_,_)=>{inspect.IsEnabled=false;stage.IsEnabled=false;try{var path=Path.GetFullPath(folder.Text??"");var m=await Task.Run(()=>ReleaseMaintenance.Validate(path));if(Path.GetFullPath(folder.Text??"")!=path)return;approved=path;stage.IsEnabled=true;note.Text=$"Verified {m.Files.Count} files for {m.Version}. Confirm the release is from a trusted source before preparing it.";}catch(Exception e){note.Text=e.Message;}finally{inspect.IsEnabled=true;}};
        stage.Click+=async(_,_)=>{
            if(approved==null)return;stage.IsEnabled=false;
            try
            {
                var path=approved;var pending=Path.Combine(root,"release-backups","pending-"+Guid.NewGuid().ToString("N"));
                await Task.Run(()=>{var m=ReleaseMaintenance.Validate(path);Directory.CreateDirectory(pending);foreach(var f in m.Files)File.Copy(Path.Combine(path,f.Name),Path.Combine(pending,f.Name));File.Copy(Path.Combine(path,"localdesk-release.json"),Path.Combine(pending,"localdesk-release.json"));ReleaseMaintenance.Validate(pending);});
                note.Text="Verified release staged at: "+pending+"\nNo active files changed. Verify this staged folder again, then use Apply verified release and exit.";
                folder.Text=pending;
            }catch(Exception e){note.Text=e.Message;}
        };
        var apply=Button("Apply verified release and exit",null);apply.Click+=async(_,_)=>{
            if(approved==null){note.Text="Verify the trusted release folder first.";return;}
            var prompt=UtilityWindow("Confirm local release update",620,290);
            prompt.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={EvidenceText("Install the verified root binaries from "+approved+"? LocalDesk will close. A rollback snapshot will be created. Data and runtimes will not be replaced. Only proceed for a trusted release."),Button("Install and close",(_,_)=>prompt.Close(true)),Button("Cancel",(_,_)=>prompt.Close(false))}};
            if(!await prompt.ShowDialog<bool>(dlg))return;
            apply.IsEnabled=false;
            try{
                var source=approved;var helper=await Task.Run(()=>ReleaseMaintenance.Backup(root,backups,"Update worker"));await Task.Run(()=>ReleaseMaintenance.Validate(source));
                var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(helper,"LocalDesk.exe")){UseShellExecute=false,CreateNoWindow=true};
                foreach(var arg in new[]{"--release-worker",root,source,Environment.ProcessId.ToString()})start.ArgumentList.Add(arg);
                if(System.Diagnostics.Process.Start(start)==null)throw new IOException("Update worker could not start.");
                dlg.Close();Close();
            }catch(Exception e){note.Text=e.Message;apply.IsEnabled=true;}
        };
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,backup,folder,browse,inspect,stage,apply,Button("Close",(_,_)=>dlg.Close())}}};
        await dlg.ShowDialog(this);
    }
}
