using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using System.Runtime.Versioning;

namespace LocalDesk;
internal static class DeskCapture
{
    [SupportedOSPlatform("windows")]
    internal static void Capture(PixelRect bounds,string path)
    {
        if(bounds.Width<=0||bounds.Height<=0||bounds.Width>12000||bounds.Height>12000)throw new IOException("Invalid display dimensions.");
        using var bitmap=new System.Drawing.Bitmap(bounds.Width,bounds.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using(var graphics=System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.X,bounds.Y,0,0,new System.Drawing.Size(bounds.Width,bounds.Height),System.Drawing.CopyPixelOperation.SourceCopy);
        bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Png);
    }
}
public sealed partial class MainWindow
{
    async Task ShowDesktopCapture()
    {
        if(!OperatingSystem.IsWindows()||!CanEditDraft||sendingRequest)return;
        if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true){status.Text="Screen analysis requires a local Ollama vision model.";return;}
        var dialog=UtilityWindow("Capture screen for local AI",780,620);
        var displays=Screens.All.ToArray();
        var choices=new ComboBox{ItemsSource=displays.Select((s,i)=>$"Display {i+1} · {s.Bounds.Width} × {s.Bounds.Height}"+(s.IsPrimary?" · primary":"")).ToList(),SelectedIndex=0};
        var note=EvidenceText("Choose a display and capture it. LocalDesk minimizes for three seconds so you can switch to the desired window. Review the image before attaching. Nothing is sent automatically.");
        var preview=new Image{MaxHeight=350,Stretch=Avalonia.Media.Stretch.Uniform};
        var capture=Button("Capture selected display",null);var attach=Button("Attach reviewed screenshot",null);attach.IsEnabled=false;
        var folder=Path.Combine(Path.GetTempPath(),"LocalDesk-capture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"desktop.png");Bitmap? image=null;bool capturing=false;
        capture.Click+=async(_,_)=>{
            if(choices.SelectedIndex<0||choices.SelectedIndex>=displays.Length)return;
            capture.IsEnabled=attach.IsEnabled=false;capturing=true;preview.Source=null;image?.Dispose();image=null;
            var old=WindowState;var dlg=dialog.WindowState;
            try
            {
                dialog.WindowState=WindowState.Minimized;WindowState=WindowState.Minimized;
                await Task.Delay(3000);if(!OperatingSystem.IsWindows())return;DeskCapture.Capture(displays[choices.SelectedIndex].Bounds,path);
                image=new Bitmap(path);preview.Source=image;note.Text="Review the capture. Attach only if the visible content is appropriate for this conversation.";attach.IsEnabled=true;
            }
            catch(Exception e){note.Text="Capture failed: "+e.Message;}
            finally{WindowState=old;dialog.WindowState=dlg;dialog.Activate();capturing=false;capture.IsEnabled=true;}
        };
        attach.Click+=(_,_)=>{if(File.Exists(path)){ImportFiles([path]);dialog.Close();}};
        dialog.Closing+=(_,e)=>{if(capturing)e.Cancel=true;};
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=10,Children={note,choices,capture,preview,attach,Button("Cancel",(_,_)=>dialog.Close())}}};
        try{await dialog.ShowDialog(this);}
        finally{preview.Source=null;image?.Dispose();try{Directory.Delete(folder,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
