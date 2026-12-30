using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace LocalDesk;
public sealed record StoryChapter(string Path,string Hash,string Notes,string Style);
internal static class WritingQuality
{
    internal static int Words(string text)=>Regex.Count(text,@"[\p{L}\p{N}]+(?:['’\-][\p{L}\p{N}]+)*");
    internal static bool AdjustLength(string goal)=>Regex.IsMatch(goal,@"\b(?:shorten|condense|abridge|expand|lengthen|summari[sz]e|(?:more|less) words|word count|shorter|longer)\b",RegexOptions.IgnoreCase);
    static readonly (string UK,string US)[] Spellings=[("labour","labor"),("labourer","laborer"),("labourers","laborers"),("amongst","among"),("colour","color"),("colours","colors"),("favour","favor"),("favourite","favorite"),("honour","honor"),("behaviour","behavior"),("centre","center"),("centres","centers"),("metre","meter"),("millimetre","millimeter"),("millimetres","millimeters"),("travelling","traveling"),("travelled","traveled"),("realised","realized"),("realise","realize"),("realising","realizing"),("socialised","socialized"),("sanitised","sanitized"),("authorised","authorized"),("unauthorised","unauthorized"),("recognised","recognized"),("organised","organized"),("defence","defense"),("grey","gray")];
    static int Occurs(string text,string word)=>Regex.Matches(text,@"\b"+Regex.Escape(word)+@"\b",RegexOptions.IgnoreCase).Count;
    internal static string Style(string source)
    {
        int uk=Spellings.Where(p=>p.UK!="amongst").Sum(p=>Occurs(source,p.UK)),us=Spellings.Where(p=>p.UK!="amongst").Sum(p=>Occurs(source,p.US));
        string spelling=uk>us?"British/Irish English":us>uk?"US English":"Follow source spelling; no strong regional signal";
        var sample=Spellings.Where(p=>Occurs(source,p.UK)>0).Select(p=>p.UK).Take(12);
        return spelling+"; observed spellings: "+string.Join(", ",sample)+". Preserve narrative voice, idiom, dialogue register, paragraph rhythm and point of view. Correct accidental tense shifts without changing the dominant narrative tense.";
    }
    internal static string FixSpelling(string source,string draft,string goal)
    {
        if(Regex.IsMatch(goal,@"\b(?:American|US English|Americanise|Americanize|British|Irish|UK English|spelling)\b",RegexOptions.IgnoreCase))return draft;
        // Only normalise variants actually evidenced in this source; do not replace proper nouns blindly.
        foreach(var p in Spellings.Where(p=>p.UK!="amongst"&&Occurs(source,p.UK)>0&&Occurs(source,p.US)==0)){
            draft=Regex.Replace(draft,@"\b"+Regex.Escape(p.US)+@"\b",m=>m.Value==m.Value.ToUpperInvariant()?p.UK.ToUpperInvariant():char.IsUpper(m.Value[0])?char.ToUpperInvariant(p.UK[0])+p.UK[1..]:p.UK,RegexOptions.IgnoreCase);
        }
        return draft;
    }
    internal static string LengthFeedback(string source,string draft,string goal)
    {
        if(AdjustLength(goal))return "";
        int a=Words(source),b=Words(draft);
        return a>=80&&(b<a*.9||b>a*1.12)?$"Length drift: original {a} words, draft {b}. Preserve all substantive details; target {a} words (within 10%). Do not pad or abridge.":"";
    }
    internal static bool ClearReview(string review)=>Regex.IsMatch(review.Trim(),@"^(?:PASS|No material issue found)[.!]?$",RegexOptions.IgnoreCase);
    internal static void Remember(Conversation chat,NativeDocument doc,string notes)
    {
        if(!doc.Complete||string.IsNullOrWhiteSpace(notes))return;
        var path=Path.GetFullPath(doc.Path);
        chat.StoryBible[path]=new(path,PersistentVectors.Hash(doc.Text),notes[..Math.Min(12000,notes.Length)],Style(doc.Text));
        while(chat.StoryBible.Count>100||chat.StoryBible.Values.Sum(x=>x.Notes.Length)>500000)chat.StoryBible.Remove(chat.StoryBible.Keys.First());
    }
    internal static string Bible(Conversation chat,IEnumerable<NativeDocument> docs,int limit)
    {
        var rows=docs.Where(d=>d.Complete).Select(doc=>chat.StoryBible.Values.FirstOrDefault(x=>string.Equals(x.Path,Path.GetFullPath(doc.Path),StringComparison.OrdinalIgnoreCase)&&x.Hash==PersistentVectors.Hash(doc.Text))).OfType<StoryChapter>().ToArray();
        if(rows.Length==0)return "";
        var sb=new StringBuilder();int share=Math.Max(0,limit/rows.Length);
        foreach(var row in rows){
            string heading=Path.GetFileName(row.Path)+"\n";
            string notes=row.Notes;
            int available=share-heading.Length-3;
            if(available<50)continue;
            if(notes.Length>available)notes=notes[..available].TrimEnd()+"…";
            sb.Append(heading).Append(notes).Append("\n\n");
        }
        return sb.ToString();
    }
    internal static string Export(string root,string sourceName,string text)
    {
        string folder=Path.Combine(root,"writing-exports");
        Directory.CreateDirectory(folder);
        string name=Path.GetFileNameWithoutExtension(sourceName);
        if(string.IsNullOrWhiteSpace(name))name="Chapter";
        foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
        string path=Path.Combine(folder,name+" - Rewritten - "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".docx");
        string temp=path+".tmp";
        XNamespace w="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create)){
                void Add(string entry,string data){using var writer=new StreamWriter(zip.CreateEntry(entry).Open(),new UTF8Encoding(false));writer.Write(data);}
                Add("[Content_Types].xml","<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                Add("_rels/.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                var body=new XElement(w+"body");
                foreach(var line in text.Replace("\r\n","\n").Split('\n')){
                    if(string.IsNullOrWhiteSpace(line))continue;
                    body.Add(new XElement(w+"p",new XElement(w+"pPr",new XElement(w+"spacing",new XAttribute(w+"after","160"))),new XElement(w+"r",new XElement(w+"rPr",new XElement(w+"rFonts",new XAttribute(w+"ascii","Cambria"),new XAttribute(w+"hAnsi","Cambria")),new XElement(w+"sz",new XAttribute(w+"val","24"))),new XElement(w+"t",new XAttribute(XNamespace.Xml+"space","preserve"),line))));
                }
                body.Add(new XElement(w+"sectPr",new XElement(w+"pgSz",new XAttribute(w+"w","11906"),new XAttribute(w+"h","16838")),new XElement(w+"pgMar",new XAttribute(w+"top","1440"),new XAttribute(w+"bottom","1440"),new XAttribute(w+"left","1440"),new XAttribute(w+"right","1440"))));
                Add("word/document.xml",new XDocument(new XElement(w+"document",new XAttribute(XNamespace.Xmlns+"w",w),body)).ToString(SaveOptions.DisableFormatting));
            }
            File.Move(temp,path);return path;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static void Check(string root)
    {
        string src="The labourer travelled to the centre. "+string.Join(" ",Enumerable.Repeat("word",100));
        if(!Style(src).Contains("British")||FixSpelling(src,"The laborer traveled to the center.","Rewrite chapter")!="The labourer travelled to the centre."||
           FixSpelling(src,"laborer","Use American spelling")!="laborer"||LengthFeedback(src,"Too short.","Rewrite chapter")==""||LengthFeedback(src,"Short.","Shorten chapter")!=""||!ClearReview("PASS")||ClearReview("PASS but omitted a detail"))throw new Exception("Writing quality fixture failed.");
        var doc=new NativeDocument(Path.Combine(root,"fixture.docx"),"fixture.docx",src,true,null);
        var chat=new Conversation();Remember(chat,doc,"Evidence notes");
        if(!Bible(chat,[doc],5000).Contains("Evidence notes")||Bible(chat,[doc with{Text=src+" changed"}],5000)!="")throw new Exception("Story bible invalidation failed.");
        var file=Export(root,"fixture.docx","First paragraph.\n\nSecond & final.");
        try{var loaded=UniversalDocuments.Read(file,CancellationToken.None);if(!loaded.Complete||!loaded.Text.Contains("Second & final."))throw new Exception("DOCX export round trip failed.");}
        finally{File.Delete(file);}
    }
}
