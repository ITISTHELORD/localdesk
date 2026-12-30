using System.Text;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record NativeSpecialistRequest(string Kind,string[] Files);
internal static class NativeSpecialists
{
    internal static bool Audio(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".mp3" or ".m4a" or ".aac" or ".wma" or ".aiff";
    internal static NativeSpecialistRequest? Select(string prompt,IEnumerable<FileAttachment> files,IEnumerable<string> images)
    {
        if(EditRunOutcome.ExpectsChanges(prompt)||Regex.IsMatch(prompt,@"\b(?:delete|remove|modify|rewrite|edit|install|execute|download|publish|implement|fix|summari[sz]e|analy[sz]e|translate|compare|explain|interpret|describe|identify)\b",RegexOptions.IgnoreCase))return null;
        var attached=files.Select(f=>f.SourcePath).ToArray();var pictures=images.ToArray();
        if(attached.Length==0&&pictures.Length is >0 and <=10&&Regex.IsMatch(prompt,@"\b(?:ocr|extract (?:the )?text|read (?:the )?text|transcribe (?:the )?(?:image|screenshot))\b",RegexOptions.IgnoreCase))
            return new("Offline image OCR",pictures);
        if(pictures.Length==0&&attached.Length is >0 and <=5&&attached.All(Audio)&&Regex.IsMatch(prompt,@"\b(?:transcribe|transcription|speech to text|what (?:is|was) (?:being )?said)\b",RegexOptions.IgnoreCase))
            return new("Offline audio transcription",attached);
        return null;
    }
    internal static async Task<string> Run(NativeSpecialistRequest request,string runtime,CancellationToken ct)
    {
        var result=new StringBuilder();var remaining=100000;
        foreach(var path in request.Files){
            ct.ThrowIfCancellationRequested();
            if(!UniversalDocuments.ReadablePath(path))throw new IOException("Missing, inaccessible or oversized input: "+Path.GetFileName(path));
            string text;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(request.Kind=="Offline image OCR"?TimeSpan.FromMinutes(2):TimeSpan.FromMinutes(15));
            try{
                if(request.Kind=="Offline image OCR"){
                    text=UniversalDocuments.OcrBody(await OfflineOcr.Read(Path.Combine(runtime,"ocr"),path,1,1,timeout.Token))??throw new IOException("OCR returned no complete readable text.");
                }else{
                    var folder=Path.Combine(runtime,"whisper");
                    var exe=Directory.Exists(folder)?Directory.EnumerateFiles(folder,"whisper-cli.exe",SearchOption.AllDirectories).FirstOrDefault():null;
                    var model=Path.Combine(folder,"ggml-base.en.bin");
                    if(exe==null||!File.Exists(model))throw new IOException("Offline Whisper runtime or English model missing.");
                    var temp=Path.Combine(Path.GetTempPath(),"LocalDesk-specialist-"+Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(temp);
                    try{
                        var wav=Path.Combine(temp,"audio.wav");
                        await Task.Run(()=>WhisperLocal.ConvertAudio(path,wav),timeout.Token);
                        text=await WhisperLocal.Transcribe(exe,model,wav,Path.Combine(temp,"transcript"),timeout.Token);
                        if(string.IsNullOrWhiteSpace(text))throw new IOException("No speech recognized.");
                    }finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
                }
            }catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException("The specialist reached its safety timeout.");}
            if(text.Length>remaining)throw new IOException("Specialist output exceeds the safe display budget. Select fewer or shorter files.");
            remaining-=text.Length;
            result.Append("**").Append(Path.GetFileName(path)).Append("**\n\n").Append(text).Append("\n\n");
        }
        return result.Append("Recognized locally. Review the text for recognition errors. Original files were not modified.").ToString();
    }
    internal static void Check()
    {
        var audio=new FileAttachment{SourcePath="sample.wav"};
        if(Select("Transcribe this audio",[audio],[])?.Kind!="Offline audio transcription"||
           Select("Extract the text",[],["sample.png"])?.Kind!="Offline image OCR"||
           Select("Edit this image and extract the text",[],["sample.png"])!=null||
           Select("Summarize this audio",[audio],[])!=null||
           Select("Describe the screenshot",[],["sample.png"])!=null||
           Select("Extract the text and explain it",[],["sample.png"])!=null)
            throw new Exception("Native specialist routing failed.");
    }
}
