using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalDesk;

// Keep one in-memory snapshot so searching, previewing and sending all use the same text.
internal sealed class QwenFileText(NativeDocument document,bool native)
{
    internal string? Note => document.Note;
    internal bool Complete => document.Complete;
    internal static QwenFileText Open(string source,CancellationToken cancel,int previewBytes=QwenExcerptReader.FastMaxPayload)
    {
        var (path,name)=QwenExcerptReader.ValidatePath(source,documents:true);
        bool native=UniversalDocuments.NativeFormat(path);
        if(!UniversalDocuments.ReadablePath(path))throw new IOException("Choose a visible local file up to 25 MiB.");
        int extractLimit=Math.Max(UniversalDocuments.MaxFileChars,previewBytes);
        NativeDocument doc;
        if(native){
            doc=UniversalDocuments.Read(path,cancel,extractLimit,locations:true);
            if(Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(Regex.Replace(doc.Text,@"\[Page \d+\]|\[No text extracted; page may be blank or scanned\]","")))
                throw new IOException("This PDF has no selectable text. Attach an OCR or text copy.");
        }else{
            using var reader=new StreamReader(path,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
            var buffer=new char[extractLimit+1];
            int count=reader.ReadBlock(buffer,0,buffer.Length);
            cancel.ThrowIfCancellationRequested();
            bool complete=count<=extractLimit;
            doc=new(path,name,new string(buffer,0,Math.Min(count,extractLimit)),complete,
                complete?null:$"Search covers the first {extractLimit:N0} characters.");
        }
        if(string.IsNullOrWhiteSpace(doc.Text))throw new IOException("There is no readable text in this file.");
        return new(doc,native);
    }

    QwenExcerpt Capture(string body,string label,int first,int last,bool whole,int remaining)
    {
        if(body.Any(c=>char.IsControl(c)&&c is not ('\t' or '\n' or '\r')||char.GetUnicodeCategory(c)==UnicodeCategory.Format))
            throw new IOException("This selection contains binary or hidden control characters. Select a different passage.");
        string preview=$"File: {document.Name} ({label})\n\n"+body;
        if(Encoding.UTF8.GetByteCount(preview)>remaining)throw new IOException("This selection exceeds the preview budget. Try fewer lines or relevant passages.");
        return new(document.Name,first,last,preview,whole,label);
    }
    internal QwenExcerpt Whole(int remaining)
    {
        if(!Complete)throw new IOException("Only part of this document could be extracted. Review passages or select lines.");
        return Capture(document.Text,native?"extracted document text":"whole file",1,1+document.Text.Count(c=>c=='\n'),true,remaining);
    }
    internal Func<int,QwenExcerpt> Automatic(string question,CancellationToken cancel)
    {
        var full=Complete?Capture(document.Text,native?"extracted document text":"whole file",1,1+document.Text.Count(c=>c=='\n'),true,int.MaxValue):null;
        ArchiveEvidence[]? hits=null;
        return bytes=>{
            if(full!=null&&full.Bytes<=bytes)return full;
            hits??=DocumentPassages.Retrieve(document,document.Name,question,cancel);
            if(hits.Length==0)throw new IOException("No matching text in "+document.Name+". Try a different question.");
            var body=new StringBuilder();
            int left=bytes-Encoding.UTF8.GetByteCount(document.Name)-52;
            foreach(var hit in hits){
                cancel.ThrowIfCancellationRequested();
                string label=$"[{hit.Entry}]\n";
                int room=left-Encoding.UTF8.GetByteCount(label)-6;
                if(room<48)break;
                var part=hit.Excerpt;
                if(Encoding.UTF8.GetByteCount(part)>room){
                    Encoding.UTF8.GetEncoder().Convert(part.AsSpan(),new byte[room],true,out int n,out _,out _);
                    part=part[..n]+"…";
                }
                body.Append(label).Append(part).Append("\n\n");
                left-=Encoding.UTF8.GetByteCount(label)+Encoding.UTF8.GetByteCount(part)+2;
            }
            if(body.Length==0)throw new IOException("There's too little room for "+document.Name+". Shorten the question or use fewer files.");
            return Capture(body.ToString().TrimEnd(),"relevant passages, partial",0,0,false,bytes);
        };
    }
    internal QwenExcerpt Lines(int start,int count,int remaining)
    {
        if(start<1||count is <1 or >QwenExcerptReader.MaxCount)throw new IOException("Choose a valid line range.");
        using var r=new StringReader(document.Text);
        var b=new StringBuilder();int line=0,last=start-1;
        while(line<start+count-1&&r.ReadLine() is {} row){
            line++;if(line<start)continue;
            b.Append(line).Append(": ").AppendLine(row);last=line;
        }
        if(last<start)throw new IOException("The selected range starts beyond the extracted text.");
        return Capture(b.ToString(),$"{(native?"extracted lines":"lines")} {start}–{last}",start,last,false,remaining);
    }
    internal IReadOnlyList<QwenExcerpt> Passages(string query,int remaining,CancellationToken cancel)
    {
        var ranked=DocumentPassages.Retrieve(document,document.Name,query,cancel);
        var options=new List<QwenExcerpt>();var b=new StringBuilder();
        foreach(var hit in ranked){
            var entry=$"[{hit.Entry}]\n{hit.Excerpt}\n\n";
            if(Encoding.UTF8.GetByteCount(entry)+Encoding.UTF8.GetByteCount(b.ToString())+Encoding.UTF8.GetByteCount(document.Name)+85>remaining)continue;
            b.Append(entry);
            options.Add(Capture(b.ToString().TrimEnd(),"selected passages",0,0,false,remaining));
        }
        if(options.Count==0)throw new IOException("No passages fit that selection. Try another location or a short line range.");
        options.Reverse();return options;
    }
}
