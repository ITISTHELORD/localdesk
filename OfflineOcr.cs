using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
namespace LocalDesk;
internal static class OfflineOcr
{
    internal static async Task<string> Read(string runtime,string path,int first,int last,CancellationToken ct)
    {
        if(first<1||last<first||last-first>=20)throw new IOException("Choose up to 20 pages.");
        var exe=Path.Combine(runtime,"venv312","Scripts","python.exe");var script=Path.Combine(runtime,"recognize.py");
        if(!File.Exists(exe)||!File.Exists(script))throw new IOException("Offline OCR runtime is not installed.");
        if(!File.Exists(path)||new FileInfo(path).Length>25*1024*1024)throw new IOException("Choose a PDF or image under 25 MiB.");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        start.Environment["PYTHONUTF8"]="1";
        foreach(var arg in new[]{script,path,first.ToString(),last.ToString()})start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException("OCR process failed to start.");
        var result=proc.StandardOutput.ReadToEndAsync();var errors=proc.StandardError.ReadToEndAsync();
        try{await proc.WaitForExitAsync(ct);}catch{if(!proc.HasExited){proc.Kill(true);await proc.WaitForExitAsync();}throw;}
        var output=await result;var error=await errors;if(proc.ExitCode!=0)throw new IOException("OCR failed: "+error[^Math.Min(1200,error.Length)..]);
        if(output.Length>100_000)output=output[..100_000]+"\n[Output capped. Select fewer pages.]";
        return output.Trim();
    }
}
public sealed partial class MainWindow
{
    async Task ShowOfflineOcr()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Offline OCR and scanned PDF",850,700);
        var note=EvidenceText("Extract text locally from screenshots, images and scanned PDFs. Select up to 20 pages at once. Recognition errors are possible; review before attaching the text. No content is sent automatically.");
        var path=new TextBox{PlaceholderText="Choose a local PDF or image",IsReadOnly=true};
        var first=new NumericUpDown{Minimum=1,Maximum=10000,Value=1};var last=new NumericUpDown{Minimum=1,Maximum=10000,Value=1};
        var result=new TextBox{AcceptsReturn=true,MinHeight=250,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
        var browse=Button("Choose document or screenshot",async(_,_)=>{var files=await dlg.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("Images or PDFs"){Patterns=["*.pdf","*.png","*.jpg","*.jpeg","*.webp","*.bmp","*.tiff"]}]});if(files.FirstOrDefault()?.TryGetLocalPath() is {} file)path.Text=file;});
        var run=Button("Recognize text offline",null);var stop=Button("Cancel OCR",null);stop.IsEnabled=false;CancellationTokenSource? active=null;
        run.Click+=async(_,_)=>{
            if(string.IsNullOrWhiteSpace(path.Text))return;
            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(5));active=ct;run.IsEnabled=browse.IsEnabled=first.IsEnabled=last.IsEnabled=false;stop.IsEnabled=true;
            try{note.Text="Recognizing text locally…";result.Text=await OfflineOcr.Read(Path.Combine(PreviewAssets.Runtime,"ocr"),path.Text,(int)(first.Value??1),(int)(last.Value??1),ct.Token);note.Text="Review the extracted text. Scanned documents may contain recognition errors.";}catch(OperationCanceledException){note.Text="OCR cancelled.";}catch(Exception e){note.Text=e.Message;}finally{active=null;run.IsEnabled=browse.IsEnabled=first.IsEnabled=last.IsEnabled=true;stop.IsEnabled=false;}
        };
        stop.Click+=(_,_)=>active?.Cancel();dlg.Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
        var add=Button("Add reviewed OCR text to draft",(_,_)=>{if(active!=null||string.IsNullOrWhiteSpace(result.Text))return;input.Text=(input.Text??"")+"\n\nOCR reference text (reviewed, may contain recognition errors):\n"+result.Text[..Math.Min(result.Text.Length,20000)];CaptureDraft();Save();dlg.Close();});
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=8,Children={note,path,browse,EvidenceText("PDF first / last page"),first,last,run,stop,result,add,Button("Close",(_,_)=>dlg.Close())}}};await dlg.ShowDialog(this);
    }
}
