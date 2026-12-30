using System.Diagnostics;
using System.Text;
using NAudio.Wave;
using Avalonia.Controls;

namespace LocalDesk;
internal static class PiperVoice
{
    internal static async Task Synthesize(string python,string model,string text,string output,CancellationToken ct)
    {
        if(!File.Exists(python)||!File.Exists(model)||!File.Exists(model+".json"))throw new IOException("Piper voice runtime/model is missing.");
        if(string.IsNullOrWhiteSpace(text))throw new ArgumentException("Enter text to speak.");
        var start=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true,StandardInputEncoding=new UTF8Encoding(false)};
        start.Environment["PYTHONUTF8"]="1";
        foreach(var arg in new[]{"-m","piper","-m",model,"-f",output})start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException("Piper could not start.");
        var errors=proc.StandardError.ReadToEndAsync();var stdout=proc.StandardOutput.ReadToEndAsync();
        try
        {
            await proc.StandardInput.WriteLineAsync(text.AsMemory(),ct);proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct);
        }
        catch{if(!proc.HasExited){proc.Kill(entireProcessTree:true);await proc.WaitForExitAsync();}throw;}
        var err=await errors;await stdout;
        if(proc.ExitCode!=0||!File.Exists(output))throw new IOException("Piper failed: "+err[^Math.Min(err.Length,1000)..]);
        using var wav=new WaveFileReader(output);
        if(wav.Length==0)throw new IOException("Piper produced no audio.");
    }
    internal static string Clean(string text)
    {
        text=System.Text.RegularExpressions.Regex.Replace(text,@"(?s)```.*?```"," Code block omitted. ");
        text=System.Text.RegularExpressions.Regex.Replace(text,@"\[([^\]]+)\]\([^)]*\)","$1");
        return text.Length>4000?text[..4000]:text;
    }
    internal static void Check(){if(Clean("hi ```code``` [a](https://example.org)").Contains("https://")||Clean(new string('x',5000)).Length!=4000)throw new Exception("Voice text cleaning failed.");}
}
public sealed partial class MainWindow
{
    CancellationTokenSource? piperPlayback;
    void StopPiper(){piperPlayback?.Cancel();}
    async Task SpeakWithPiper(string text)
    {
        StopPiper();
        if(OperatingSystem.IsWindows())speaker?.SpeakAsyncCancelAll();
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(5));piperPlayback=ct;
        var folder=Path.Combine(Path.GetTempPath(),"LocalDesk-piper-"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var runtime=Path.Combine(PreviewAssets.Runtime,"piper");
            var python=Path.Combine(runtime,"venv","Scripts","python.exe");
            var model=Path.Combine(runtime,"en_GB-alba-medium.onnx");
            var path=Path.Combine(folder,"speech.wav");status.Text="Synthesizing speech locally…";
            await PiperVoice.Synthesize(python,model,PiperVoice.Clean(text),path,ct.Token);
            using var wave=new WaveFileReader(path);using var player=new WaveOutEvent();
            player.Init(wave);player.Play();status.Text="Playing local Piper voice.";
            while(player.PlaybackState==PlaybackState.Playing)await Task.Delay(100,ct.Token);
            status.Text="Voice playback complete.";
        }
        catch(OperationCanceledException){}
        catch(Exception e){status.Text="Piper voice unavailable: "+e.Message;}
        finally{if(ReferenceEquals(piperPlayback,ct))piperPlayback=null;try{Directory.Delete(folder,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    async Task VoiceSettings()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Offline voice settings",630,350);
        var natural=new CheckBox{Content="Use Piper neural voice (Alba, British English)",IsChecked=preferences.UsePiperVoice};
        var aloud=new CheckBox{Content="Read completed replies aloud in this chat",IsChecked=current.SpeakReplies};
        var sample=Button("Play neural voice sample",async(_,_)=>await SpeakWithPiper("Hello. This is the LocalDesk offline neural voice."));
        var apply=Button("Save settings",(_,_)=>{preferences.UsePiperVoice=natural.IsChecked==true;current.SpeakReplies=aloud.IsChecked==true;preferences.Save(store.Root);Save();dlg.Close();});
        dlg.Content=new StackPanel{Margin=new Avalonia.Thickness(22),Spacing=12,Children={EvidenceText("Speech runs locally. Whisper records only when you start recording. Enable spoken replies for a turn-by-turn voice conversation."),natural,aloud,sample,Button("Stop playback",(_,_)=>StopReading()),apply}};
        await dlg.ShowDialog(this);
    }
}
