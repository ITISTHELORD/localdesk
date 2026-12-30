using System.IO.Compression;
using System.Xml.Linq;

namespace LocalDesk;

internal static class ExtraDocuments
{
    internal static readonly string[] TextExtensions = [".txt",".md",".csv",".tsv",".json",".jsonl",".xml",".log",".ini",".yaml",".yml",".cs",".js",".ts",".py",".ps1",".html",".css",".sql"];
    internal static IEnumerable<DocumentExcerpt> Read(string path,string relative,CancellationToken ct)
    {
        using var zip=ZipFile.OpenRead(path);
        if(Path.GetExtension(path).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))
        {
            XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            string[] strings=[];
            if(zip.GetEntry("xl/sharedStrings.xml") is {Length: <= 8_000_000} ss)
            {
                using var s=ss.Open();
                strings=XDocument.Load(s).Descendants(ns+"si").Take(100000)
                    .Select(x=>string.Concat(x.Descendants(ns+"t").Select(t=>t.Value))).ToArray();
            }
            foreach(var entry in zip.Entries.Where(x=>x.FullName.StartsWith("xl/worksheets/sheet",StringComparison.Ordinal)&&x.FullName.EndsWith(".xml",StringComparison.Ordinal)).Take(25))
            {
                ct.ThrowIfCancellationRequested();
                if(entry.Length>8_000_000)continue;
                using var stream=entry.Open();
                var sheet=XDocument.Load(stream);
                foreach(var row in sheet.Descendants(ns+"row").Take(4000))
                {
                    ct.ThrowIfCancellationRequested();
                    var cells=row.Elements(ns+"c").Take(100).Select(c=>{
                        var val=c.Element(ns+"v")?.Value??string.Concat(c.Descendants(ns+"t").Select(t=>t.Value));
                        if((string?)c.Attribute("t")=="s"&&int.TryParse(val,out var i)&&i>=0&&i<strings.Length)val=strings[i];
                        return ((string?)c.Attribute("r")??"cell")+": "+val;
                    });
                    var text=string.Join(" | ",cells);
                    if(text.Length>0)yield return new(relative,Path.GetFileNameWithoutExtension(entry.Name)+" row "+((string?)row.Attribute("r")??"?"),text[..Math.Min(1000,text.Length)]);
                }
            }
        }
        else
        {
            int entries=0; long bytes=0;
            foreach(var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if(entries++>=300 || bytes>=8_000_000)yield break;
                if(entry.Name.Length==0)continue;
                yield return new(relative,"archive entry",entry.FullName+" ("+entry.Length+" bytes)");
                if(!TextExtensions.Contains(Path.GetExtension(entry.Name),StringComparer.OrdinalIgnoreCase)||entry.Length>512_000||bytes+entry.Length>8_000_000)continue;
                bytes+=entry.Length;
                using var reader=new StreamReader(entry.Open());
                int line=0; var group=new List<string>();
                while(line<2000&&reader.ReadLine() is { } value)
                {
                    ct.ThrowIfCancellationRequested();
                    line++; group.Add(value[..Math.Min(value.Length,500)]);
                    if(group.Count==10)
                    {
                        var text=string.Join("\n",group); yield return new(relative,entry.FullName+" lines "+(line-9)+"–"+line,text[..Math.Min(1000,text.Length)]); group.Clear();
                    }
                }
                if(group.Count>0){var text=string.Join("\n",group);yield return new(relative,entry.FullName+" lines "+(line-group.Count+1)+"–"+line,text[..Math.Min(1000,text.Length)]);}
            }
        }
    }
    internal static void Check(string root,CancellationToken ct)
    {
        var dir=Path.Combine(root,"extra-documents-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var archive=Path.Combine(dir,"sample.zip");
        using(var z=ZipFile.Open(archive,ZipArchiveMode.Create))
        using(var w=new StreamWriter(z.CreateEntry("nested/note.txt").Open()))w.Write("archiveterm");
        var xlsx=Path.Combine(dir,"sample.xlsx");
        using(var z=ZipFile.Open(xlsx,ZipArchiveMode.Create))
        using(var w=new StreamWriter(z.CreateEntry("xl/worksheets/sheet1.xml").Open()))
            w.Write("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="2"><c r="A2" t="inlineStr"><is><t>spreadsheetterm</t></is></c><c r="B2"><v>42</v></c></row></sheetData></worksheet>""");
        File.WriteAllText(Path.Combine(dir,"data.csv"),"csvterm,42");
        var index=new DocumentIndex();
        if(index.Search(dir,"archiveterm",ct).Excerpts.Single().Location!="nested/note.txt lines 1–1" ||
           !index.Search(dir,"spreadsheetterm",ct).Excerpts.Single().Text.Contains("B2: 42") ||
           index.Search(dir,"csvterm",ct).Excerpts.Count!=1)throw new Exception("Expanded document search failed.");
    }
}
