using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace LocalDesk;
internal static class WhisperLocal
{
    internal static async Task<string> Transcribe(string exe,string model,string audio,string output,CancellationToken ct)
    {
        if(!File.Exists(exe)||!File.Exists(model)||!File.Exists(audio))throw new IOException("Whisper runtime, model or audio is missing.");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var arg in new[]{"-m",model,"-f",audio,"-l","en","-nt","-otxt","-of",output,"-t","6"})start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Could not start Whisper.");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct); }
        catch(OperationCanceledException){if(!process.HasExited)process.Kill(entireProcessTree:true);await process.WaitForExitAsync();throw;}
        var errors=await stderr;await stdout;
        if(process.ExitCode!=0||!File.Exists(output+".txt"))throw new IOException("Whisper failed: "+errors[^Math.Min(1200,errors.Length)..]);
        return (await File.ReadAllTextAsync(output+".txt",ct)).Trim();
    }
    internal static void ConvertAudio(string input,string output)
    {
        using var reader=new AudioFileReader(input);
        if(reader.TotalTime>TimeSpan.FromMinutes(30))throw new IOException("Choose audio no longer than 30 minutes.");
        ISampleProvider provider=reader;
        if(provider.WaveFormat.Channels==2)provider=new StereoToMonoSampleProvider(provider){LeftVolume=0.5f,RightVolume=0.5f};
        if(provider.WaveFormat.Channels!=1)throw new IOException("Only mono and stereo audio are supported.");
        if(provider.WaveFormat.SampleRate!=16000)provider=new WdlResamplingSampleProvider(provider,16000);
        WaveFileWriter.CreateWaveFile16(output,provider);
    }
    internal static void Check(string root)
    {
        var path=Path.Combine(root,"voice-"+Guid.NewGuid().ToString("N")+".wav");var converted=path+".wav";
        using(var writer=new WaveFileWriter(path,new WaveFormat(22050,16,2)))writer.Write(new byte[8820],0,8820);
        ConvertAudio(path,converted);
        using(var reader=new WaveFileReader(converted))
            if(reader.WaveFormat.SampleRate!=16000||reader.WaveFormat.Channels!=1||reader.WaveFormat.BitsPerSample!=16)throw new Exception("Whisper audio conversion failed.");
        File.Delete(path);File.Delete(converted);
    }
}

public sealed partial class MainWindow
{
    async Task ShowWhisper()
    {
        if(busy||sendingRequest||dictation!=null)return;
        var runtime=Path.Combine(PreviewAssets.Runtime,"whisper");
        var exe=Directory.Exists(runtime)?Directory.EnumerateFiles(runtime,"whisper-cli.exe",SearchOption.AllDirectories).FirstOrDefault():null;
        var model=Directory.Exists(runtime)?Directory.EnumerateFiles(runtime,"ggml-base.en.bin",SearchOption.AllDirectories).FirstOrDefault():null;
        if(exe==null||model==null){status.Text="Whisper runtime/model missing from runtime/whisper.";return;}
        var dialog=UtilityWindow("Offline Whisper transcription",720,510);
        var note=EvidenceText("English speech recognition runs entirely on this PC. Record up to two minutes or select an audio file. Review the transcript before adding it to your draft.");
        var result=new TextBox{AcceptsReturn=true,MinHeight=180,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
        var record=Button("Start microphone recording",null);var stop=Button("Stop and transcribe",null);var browse=Button("Transcribe audio file",null);
        bool sendAfter=false;
        var send=Button("Send reviewed transcript",null);
        var add=Button("Add transcript to draft",null);var close=Button("Close",(_,_)=>dialog.Close());
        stop.IsEnabled=false;add.IsEnabled=send.IsEnabled=false;
        var folder=Path.Combine(Path.GetTempPath(),"LocalDesk-voice-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        using var lifetime=new CancellationTokenSource();
        WaveInEvent? mic=null;WaveFileWriter? writer=null;bool processing=false;bool closing=false;
        long lastVoice=0;int speechSeen=0;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};var clock=new Stopwatch();
        void Buttons(){record.IsEnabled=browse.IsEnabled=!processing&&mic==null;stop.IsEnabled=mic!=null&&!processing;add.IsEnabled=send.IsEnabled=!processing&&mic==null&&!string.IsNullOrWhiteSpace(result.Text);}
        async Task Run(string path)
        {
            processing=true;Buttons();note.Text="Transcribing locally…";
            try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromMinutes(15));result.Text=await WhisperLocal.Transcribe(exe,model,path,Path.Combine(folder,"transcript"),timeout.Token);note.Text=string.IsNullOrWhiteSpace(result.Text)?"No speech detected.":"Review the transcript before adding it to the draft.";}
            catch(OperationCanceledException){note.Text="Transcription stopped.";}
            catch(Exception e){note.Text=e.Message;}
            finally{processing=false;Buttons();if(closing)dialog.Close();}
        }
        void BeginRecording(){
            try
            {
                var audio=Path.Combine(folder,"recorded.wav");mic=new WaveInEvent{WaveFormat=new WaveFormat(16000,16,1),BufferMilliseconds=100};
                writer=new WaveFileWriter(audio,mic.WaveFormat);var owned=mic;
                owned.DataAvailable+=(_,e)=>{writer?.Write(e.Buffer,0,e.BytesRecorded);if(voiceConversationActive&&e.BytesRecorded>=2){double energy=0;for(int i=0;i+1<e.BytesRecorded;i+=2){var v=(short)(e.Buffer[i]|e.Buffer[i+1]<<8);energy+=(double)v*v;}if(Math.Sqrt(energy/(e.BytesRecorded/2))>550){Interlocked.Exchange(ref lastVoice,clock.ElapsedMilliseconds);Interlocked.Exchange(ref speechSeen,1);}}};
                owned.RecordingStopped+=(_,e)=>Dispatcher.UIThread.Post(async()=>{
                    timer.Stop();writer?.Dispose();writer=null;owned.Dispose();mic=null;Buttons();
                    if(closing){dialog.Close();return;}
                    if(e.Exception!=null){note.Text=e.Exception.Message;return;}
                    await Run(audio);
                });
                Interlocked.Exchange(ref speechSeen,0);Interlocked.Exchange(ref lastVoice,0);clock.Restart();owned.StartRecording();timer.Start();note.Text="Recording microphone…";Buttons();
            }
            catch(Exception e){mic?.Dispose();mic=null;writer?.Dispose();writer=null;note.Text=e.Message;Buttons();}
        }
        record.Click+=(_,_)=>BeginRecording();
        if(voiceConversationActive)dialog.Opened+=(_,_)=>BeginRecording();
        stop.Click+=(_,_)=>{stop.IsEnabled=false;mic?.StopRecording();};
        timer.Tick+=(_,_)=>{note.Text=$"Recording microphone · {clock.Elapsed:mm\\:ss} / 02:00";if(clock.Elapsed>=TimeSpan.FromMinutes(2)||(voiceConversationActive&&(Volatile.Read(ref speechSeen)==1?clock.ElapsedMilliseconds-Interlocked.Read(ref lastVoice)>1800:clock.ElapsedMilliseconds>15000))){timer.Stop();mic?.StopRecording();}};
        browse.Click+=async(_,_)=>{
            var files=await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose audio",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("Audio"){Patterns=["*.wav","*.mp3","*.m4a","*.aac"]}]});
            if(files.FirstOrDefault()?.TryGetLocalPath() is not {} path)return;
            processing=true;Buttons();
            try{var converted=Path.Combine(folder,"converted.wav");await Task.Run(()=>WhisperLocal.ConvertAudio(path,converted),lifetime.Token);await Run(converted);}
            catch(Exception e){note.Text=e.Message;processing=false;Buttons();if(closing)dialog.Close();}
        };
        void AddTranscript(){input.Text=string.Join(" ",new[]{input.Text?.TrimEnd(),result.Text?.Trim()}.Where(s=>!string.IsNullOrEmpty(s)));input.CaretIndex=input.Text.Length;CaptureDraft();dialog.Close();}
        add.Click+=(_,_)=>AddTranscript();
        send.Click+=(_,_)=>{sendAfter=true;AddTranscript();};
        result.TextChanged+=(_,_)=>Buttons();
        dialog.Closing+=(_,e)=>{
            if(mic!=null||processing){e.Cancel=true;closing=true;lifetime.Cancel();if(mic!=null){timer.Stop();mic.StopRecording();}}
        };
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=10,Children={note,record,stop,browse,result,add,send,close}}};
        try{await dialog.ShowDialog(this);}
        finally{timer.Stop();lifetime.Cancel();mic?.Dispose();writer?.Dispose();try{Directory.Delete(folder,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
        if(sendAfter&&!string.IsNullOrWhiteSpace(input.Text)){var chat=current;int count=chat.Messages.Count;await Send();if(voiceConversationActive&&ReferenceEquals(chat,current)&&chat.Messages.Count>count&&chat.Messages.LastOrDefault() is {Role:"assistant",Successful:true})voiceConversationContinue=true;}
    }
}
