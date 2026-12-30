using System.IO.Compression;
using System.Text;
namespace LocalDesk;

// A dropped file stays local to the current composer. Use the question as it is
// at Send, and discard the extracted text when this request has been prepared.
internal sealed record QwenSource(string Path,long Size,DateTime Stamp)
{
    internal static QwenExcerpt Attach(string source,bool documents){
        bool archive=QwenZip.Supports(source);
        string path=archive?QwenZip.ValidateSource(source):QwenExcerptReader.ValidatePath(source,documents).Path;
        var info=new FileInfo(path);
        if(!archive&&(!UniversalDocuments.ReadablePath(path)||(!documents&&info.Length>QwenExcerptReader.FileLimit)))
            throw new IOException(documents?"Choose a visible file of up to 25 MiB.":"Choose a text file of up to 512 KiB.");
        if(info.Length==0)throw new IOException(info.Name+" is empty.");
        return new QwenExcerpt(info.Name,0,0,"",Keep:true){Source=new(path,info.Length,info.LastWriteTimeUtc)};
    }
    internal Func<int,QwenExcerpt> Search(string query,int bytes,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        var info=new FileInfo(Path);
        if(!info.Exists||info.Length!=Size||info.LastWriteTimeUtc!=Stamp||WorkspaceScope.HasReparsePoint(Path))
            throw new IOException(info.Name+" changed or moved. Remove it and attach it again.");
        using var guard=new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(guard.Length!=Size||File.GetLastWriteTimeUtc(Path)!=Stamp)throw new IOException("Please reattach "+info.Name+".");
        return QwenZip.Supports(Path)?new QwenZip(Path,cancel).Search(query,cancel):
            QwenFileText.Open(Path,cancel,bytes).Automatic(query,cancel);
    }
}

internal sealed partial class QwenZip
{
    internal const int MaxSearchFiles=8192,MaxSearchBytes=128*1024*1024;

    // Prefer exact names, then topic matches in paths and file text. Keep only a
    // handful of candidates in memory. A solid 7z is traversed once for all hits.
    internal Func<int,QwenExcerpt> Search(string query,CancellationToken cancel){
        string[] terms=Terms(query).Where(t=>t is not ("what" or "which" or "these" or "those" or "both" or "compare" or "look" or "into" or "that" or "their" or "how" or "where" or "why" or "would" or "could" or "does" or "tell" or "inside" or "exact" or "only" or "about" or "attached" or "different" or "source")).ToArray();
        int NameRank(Entry e){
            var file=Path.GetFileName(e.Name).ToLowerInvariant();
            int score=query.Contains(file,StringComparison.OrdinalIgnoreCase)?10000:0;
            score+=terms.Sum(t=>file.Contains(t)?100:e.Name.Contains(t,StringComparison.OrdinalIgnoreCase)?15:0);
            score+=file.StartsWith("readme")?30:file is "program.cs" or "main.rs" or "main.py" or "index.ts" or "package.json" or "cargo.toml"?22:
                file.EndsWith(".csproj")||file.EndsWith(".sln")?18:Path.GetExtension(file) is ".json" or ".xml" or ".csv"?0:9;
            return score-Math.Min(7,e.Name.Count(c=>c=='/'));
        }
        var entries=new List<Entry>();long remaining=MaxSearchBytes;
        foreach(var e in Entries.OrderByDescending(NameRank)){
            if(entries.Count==MaxSearchFiles)break;
            if(e.Size>remaining)continue;
            entries.Add(e);remaining-=e.Size;
        }
        var top=new List<(int Score,Text Doc)>();
        int searched=0;
        void Consider(Entry entry,Stream stream){
            cancel.ThrowIfCancellationRequested();
            Text doc;
            try{doc=Decode(stream,entry,cancel);}
            catch(Exception e)when(e is IOException or InvalidDataException or DecoderFallbackException){return;}
            searched++;
            int score=NameRank(entry);
            if(terms.Length!=0){
                string text=string.Join('\n',doc.Lines);
                foreach(var t in terms){
                    int first=text.IndexOf(t,StringComparison.OrdinalIgnoreCase);
                    if(first<0)continue;
                    score+=t.Length>=5?45:24;
                    if(text.IndexOf(t,first+t.Length,StringComparison.OrdinalIgnoreCase)>=0)score+=6;
                }
            }
            int index=top.FindIndex(x=>x.Score<score);
            if(index<0)index=top.Count;
            if(index>=5)return;
            top.Insert(index,(score,doc));
            if(top.Count>5)top.RemoveAt(5);
        }
        using var guard=Open();
        if(IsSeven(path)){
            SevenArchive.Scan(path,entries.ToArray(),(e,bytes)=>{
                using var input=new MemoryStream(bytes!,false);Consider(e,input);
            },cancel);
        }else{
            using var archive=new ZipArchive(guard,ZipArchiveMode.Read);
            foreach(var e in entries){
                cancel.ThrowIfCancellationRequested();
                var member=archive.Entries[e.Index];
                if(member.FullName.Replace('\\','/')!=e.Name||member.Length!=e.Size)throw new IOException("Archive changed. Attach it again.");
                try{using var input=member.Open();Consider(e,input);}
                catch(InvalidDataException){}
            }
        }
        if(top.Count==0)throw new IOException("No readable source or text found in "+Name+". Click its name to choose a file.");
        return bytes=>{
            // Retain names and line ranges even when only part of a file fits.
            int chars=bytes-80;
            int useful=top[0].Score>=40?top.Count(x=>x.Score>=40):top.Count;
            int take=Math.Min(useful,Math.Max(1,chars/1150));
            while(chars>190){
                cancel.ThrowIfCancellationRequested();
                var docs=top.Take(take).Select(x=>x.Doc).ToArray();
                if((chars-Name.Length-115-docs.Sum(d=>d.Name.Length+64))/take<90){
                    if(take==1)break;
                    take--;continue;
                }
                var item=Preview(docs,string.Join(" ",terms),chars);
                string coverage=$"Source sample from {docs.Length} of {Entries.Length} eligible files.\n";
                item=item with{Preview=coverage+item.Preview,Description=$"{searched} searched, {docs.Length} supplied"};
                if(item.Bytes<=bytes)return item;
                chars=Math.Min(chars-30,(int)(chars*(double)bytes/item.Bytes));
                take=Math.Min(take,Math.Max(1,chars/1150));
            }
            throw new IOException("Too little space for "+Name+". Shorten the request or select a smaller file.");
        };
    }
}

public sealed partial class MainWindow
{
    static string AttachmentSummary(QwenExcerpt[] files)=>"Attached files · "+string.Join(" · ",files.Select(f=>f.Name+" ("+(f.Description??"selected text")+")"));

    // One source budget per attachment so a large first archive cannot crowd
    // out the second. Preserve explicitly chosen text verbatim on every retry.
    async Task<(QwenExcerpt[] Files,BasaltDraft? Draft)> PrepareAttachedFiles(string question,QwenExcerpt[] items,CancellationToken token){
        int count=items.Count(i=>i.Source!=null);
        bool fast=Qwen4Fast;
        int limit=SelectionBytes;
        int available=limit-items.Sum(i=>i.Bytes)-(fast?Encoding.UTF8.GetByteCount(question)+128:0);
        int room=Math.Min(available,fast?QwenSessionContext*3:limit);
        if(room<count*320)throw new IOException("Shorten the question or remove a file to make room.");
        var query=QwenProjectDraft?ProjectContext.SearchQuery(current,question):question;
        var searches=await Task.Run(()=>items.Select(i=>i.Source?.Search(query,limit,token)).ToArray(),token);
        for(int pass=0;pass<8&&room>=count*320;pass++){
            token.ThrowIfCancellationRequested();
            int each=room/count;
            var files=await Task.Run(()=>items.Select((item,index)=>searches[index]?.Invoke(each)??item).ToArray(),token);
            if(!fast)return (files,null);
            var measured=await MeasureBasaltDraft(question,files,token);
            if(measured.Fits)return (files,measured);
            room=(int)(room*Math.Clamp(0.9*measured.Limit/Math.Max(measured.Input,1),0.35,0.82));
        }
        throw new IOException("The question and files exceed the model's context. Try a shorter prompt or fewer files.");
    }
}
