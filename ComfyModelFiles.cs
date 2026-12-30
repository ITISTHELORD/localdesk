using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Security.Cryptography;

namespace LocalDesk;
internal static class ComfyModelFiles
{
    internal static readonly string[] Categories=["checkpoints","diffusion_models","loras","vae","clip","text_encoders","controlnet","upscale_models"];
    internal static string Target(string root,string category,string filename)
    {
        if(!Categories.Contains(category)||Path.GetFileName(filename)!=filename||!filename.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(filename)))throw new IOException("Choose a supported category and a .safetensors model file.");
        var folder=Path.Combine(root,category);
        if(!Directory.Exists(folder)||WorkspaceScope.HasReparsePoint(folder))throw new IOException("Choose an existing, non-linked ComfyUI model directory.");
        return Path.Combine(folder,filename);
    }
    internal static async Task Import(string root,string category,string source,IProgress<double> progress,CancellationToken ct)
    {
        var file=new FileInfo(source);
        if(!file.Exists||file.Length<16)throw new IOException("Model file missing or incomplete.");
        var target=Target(root,category,file.Name);
        if(File.Exists(target))throw new IOException("A model with that name already exists. Nothing overwritten.");
        if(new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace<file.Length+100*1024*1024)throw new IOException("Insufficient disk space.");
        var temp=target+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            using var input=File.OpenRead(source);
            var header=new byte[8];await input.ReadExactlyAsync(header,ct);
            long jsonLength=System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(header);
            if(jsonLength<=2||jsonLength>16*1024*1024||jsonLength>file.Length-8)throw new IOException("Invalid safetensors header.");
            var metadata=new byte[(int)jsonLength];await input.ReadExactlyAsync(metadata,ct);
            using(var doc=System.Text.Json.JsonDocument.Parse(metadata))if(doc.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object)throw new IOException("Invalid safetensors metadata.");
            input.Position=0;
            using var sourceHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,true))
            {
                var buffer=new byte[1024*1024];long done=0;int n;
                while((n=await input.ReadAsync(buffer,ct))>0){sourceHash.AppendData(buffer,0,n);await output.WriteAsync(buffer.AsMemory(0,n),ct);done+=n;progress.Report(90d*done/file.Length);}
                if(done!=file.Length)throw new IOException("Source size changed during import.");
                await output.FlushAsync(ct);output.Flush(true);
            }
            await using var verify=File.OpenRead(temp);var hash=await SHA256.HashDataAsync(verify,ct);
            if(!hash.SequenceEqual(sourceHash.GetHashAndReset()))throw new IOException("Copied model checksum mismatch.");
            verify.Close();ct.ThrowIfCancellationRequested();File.Move(temp,target);progress.Report(100);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static async Task Check(string root,CancellationToken ct)
    {
        var folder=Path.Combine(root,"comfy-model-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(folder,"checkpoints"));
        var source=Path.Combine(folder,"sample.safetensors");var header=System.Text.Encoding.UTF8.GetBytes("""{"test":{"dtype":"U8","shape":[1],"data_offsets":[0,1]}}""");
        using(var stream=File.Create(source)){stream.Write(BitConverter.GetBytes((long)header.Length));stream.Write(header);stream.WriteByte(42);}
        await Import(folder,"checkpoints",source,new Progress<double>(),ct);
        if(!File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"checkpoints","sample.safetensors"))))throw new Exception("Model copy failed.");
        try{await Import(folder,"checkpoints",source,new Progress<double>(),ct);throw new Exception("Overwrote model");}catch(IOException){}
    }
}
public sealed partial class MainWindow
{
    async Task ManageComfyModels()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("ComfyUI model library",760,630);
        var root=new TextBox{Text=preferences.ComfyModelsFolder??Path.Combine(KreaTurbo.Root, "models")};
        var category=new ComboBox{ItemsSource=ComfyModelFiles.Categories,SelectedIndex=0};
        var list=new ListBox{Height=240};var note=EvidenceText("Inventory and import local safetensors models. Files are copied, checked and never overwritten. Choose the correct model category for your workflow.");
        var progress=new ProgressBar{Minimum=0,Maximum=100};var refresh=Button("Refresh model inventory",null);var import=Button("Import local model",null);var stop=Button("Cancel import",null);stop.IsEnabled=false;
        CancellationTokenSource? active=null;
        void Refresh()
        {
            try
            {
                var path=root.Text?.Trim()??"";var type=category.SelectedItem as string??"checkpoints";
                var dir=Path.Combine(path,type);
                if(!Directory.Exists(dir))throw new IOException("Model directory not found.");
                var entries=Directory.EnumerateFiles(dir).Where(f=>new FileInfo(f).Length>1000).Select(f=>new FileInfo(f)).OrderBy(f=>f.Name).Take(1000).ToArray();
                list.ItemsSource=entries.Select(f=>$"{f.Name} · {f.Length/1073741824d:F2} GiB").ToArray();
                note.Text=$"{entries.Length} model files in {type}. Free disk: {new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace/1073741824d:F1} GiB.";
                preferences.ComfyModelsFolder=path;preferences.Save(store.Root);
            }
            catch(Exception e){note.Text=e.Message;}
        }
        refresh.Click+=(_,_)=>Refresh();category.SelectionChanged+=(_,_)=>Refresh();
        stop.Click+=(_,_)=>active?.Cancel();
        import.Click+=async(_,_)=>{
            var files=await dlg.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose trusted safetensors model",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("SafeTensors"){Patterns=["*.safetensors"]}]});
            if(files.FirstOrDefault()?.TryGetLocalPath() is not {} path)return;
            using var ct=new CancellationTokenSource();active=ct;import.IsEnabled=refresh.IsEnabled=category.IsEnabled=root.IsEnabled=false;stop.IsEnabled=true;progress.Value=0;
            try{note.Text="Copying and verifying model…";await ComfyModelFiles.Import(root.Text?.Trim()??"",category.SelectedItem as string??"checkpoints",path,new Progress<double>(p=>progress.Value=p),ct.Token);Refresh();note.Text+=" Import verified. Refresh checkpoints in ComfyUI generation.";}
            catch(OperationCanceledException){note.Text="Import cancelled; original file preserved.";}
            catch(Exception e){note.Text=e.Message;}
            finally{active=null;import.IsEnabled=refresh.IsEnabled=category.IsEnabled=root.IsEnabled=true;stop.IsEnabled=false;}
        };
        dlg.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=10,Children={note,root,category,refresh,list,progress,import,stop,Button("Close",(_,_)=>dlg.Close())}}};
        Refresh();await dlg.ShowDialog(this);
    }
}
