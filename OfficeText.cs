using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using System.Text;
namespace LocalDesk;
internal static class OfficeText
{
    internal static bool Supports(string ext)=>ext is ".pptx" or ".epub" or ".odt" or ".odp";
    static XDocument Load(ZipArchive zip,string name,ref long remaining)
    {
        var entry=zip.GetEntry(name)??throw new IOException("Missing document part: "+name);
        if(entry.Length>8_000_000||entry.Length>remaining)throw new IOException("Office archive XML exceeds safe expansion limit.");
        remaining-=entry.Length;
        using var stream=entry.Open();
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8_000_000});
        return XDocument.Load(reader);
    }
    static string Resolve(string parent,string target)
    {
        if(string.IsNullOrWhiteSpace(target)||target.Contains('\\')||target.Contains(':')||target.StartsWith("//"))throw new IOException("External or malformed document relationship.");
        var parts=new List<string>();
        if(!target.StartsWith('/'))parts.AddRange(parent.Split('/').SkipLast(1));
        foreach(var part in Uri.UnescapeDataString(target.Split('#')[0]).Split('/')){
            if(part==""||part==".")continue;
            if(part==".."){if(parts.Count==0)throw new IOException("Invalid document part path.");parts.RemoveAt(parts.Count-1);}
            else if(part.Contains(':')||part.Contains('\\'))throw new IOException("Invalid part name.");
            else parts.Add(part);
        }
        return string.Join("/",parts);
    }
    internal static (string Text,bool Complete,string Note) Read(string path,int limit,CancellationToken ct)
    {
        using var zip=ZipFile.OpenRead(path);
        if(zip.Entries.Count>12000)throw new IOException("Archive has too many parts.");
        var b=new StringBuilder();bool complete=true;long budget=32_000_000;
        void Add(string s){ct.ThrowIfCancellationRequested();if(s.Length+1>limit-b.Length){complete=false;return;}b.AppendLine(s);}
        var ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext==".pptx"){
            XNamespace p="http://schemas.openxmlformats.org/presentationml/2006/main";
            XNamespace a="http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace r="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            var pres=Load(zip,"ppt/presentation.xml",ref budget);
            var rel=Load(zip,"ppt/_rels/presentation.xml.rels",ref budget);
            var mapping=rel.Descendants().Where(x=>x.Name.LocalName=="Relationship"&&(string?)x.Attribute("TargetMode")!="External").ToDictionary(x=>(string?)x.Attribute("Id")??"",x=>(string?)x.Attribute("Target")??"");
            var ids=pres.Descendants(p+"sldId").ToArray();
            if(ids.Length>300)complete=false;
            int slide=0;
            foreach(var id in ids.Take(300)){
                ct.ThrowIfCancellationRequested();
                if(!mapping.TryGetValue((string?)id.Attribute(r+"id")??"",out var target)){complete=false;continue;}
                var name=Resolve("ppt/presentation.xml",target);
                if(!name.StartsWith("ppt/slides/",StringComparison.Ordinal)){complete=false;continue;}
                var doc=Load(zip,name,ref budget);
                Add($"[Slide {++slide}]");
                foreach(var para in doc.Descendants(a+"p")){Add(string.Concat(para.Descendants(a+"t").Select(x=>x.Value)));if(!complete&&b.Length>limit-1000)break;}
                if(doc.Descendants().Any(x=>x.Name.LocalName is "pic" or "chart" or "graphicFrame" or "oleObj"))complete=false;
            }
            return(b.ToString().Trim(),complete,"Presentation slide text in declared slide order. Layout, speaker notes, charts and embedded media are not interpreted.");
        }
        if(ext==".epub"){
            var container=Load(zip,"META-INF/container.xml",ref budget);
            var opf=container.Descendants().FirstOrDefault(x=>x.Name.LocalName=="rootfile")?.Attribute("full-path")?.Value??throw new IOException("EPUB package not found.");
            var book=Load(zip,Resolve("",opf),ref budget);
            var map=book.Descendants().Where(x=>x.Name.LocalName=="item").ToDictionary(x=>(string?)x.Attribute("id")??"",x=>(string?)x.Attribute("href")??"");
            var spine=book.Descendants().Where(x=>x.Name.LocalName=="itemref").ToArray();
            if(spine.Length>300)complete=false;
            int section=0;
            foreach(var item in spine.Take(300)){
                ct.ThrowIfCancellationRequested();
                if(!map.TryGetValue((string?)item.Attribute("idref")??"",out var href)){complete=false;continue;}
                var name=Resolve(opf,href);
                var doc=Load(zip,name,ref budget);
                Add($"[Book section {++section}]");
                var body=doc.Descendants().FirstOrDefault(x=>x.Name.LocalName=="body");
                if(body==null){complete=false;continue;}
                foreach(var block in body.Descendants().Where(x=>x.Name.LocalName is "p" or "h1" or "h2" or "h3" or "h4" or "li" or "blockquote" or "td" or "th" or "pre")){
                    if(block.Ancestors().Any(x=>x.Name.LocalName is "script" or "style" or "p" or "li" or "blockquote" or "td" or "th" or "pre"))continue;
                    Add(block.Value);
                }
                if(body.Descendants().Any(x=>x.Name.LocalName is "img" or "svg" or "video" or "audio" or "math"))complete=false;
            }
            return(b.ToString().Trim(),complete,"EPUB text in package spine order; illustrations, audio, scripts and complex layout are not interpreted.");
        }
        var content=Load(zip,"content.xml",ref budget);
        XNamespace t="urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        foreach(var block in content.Descendants().Where(x=>x.Name==t+"p"||x.Name==t+"h")){Add(block.Value);if(b.Length>=limit-1)break;}
        if(content.Descendants().Any(x=>x.Name.LocalName is "image" or "object" or "object-ole" or "plugin"))complete=false;
        return(b.ToString().Trim(),complete,"OpenDocument text blocks in XML order; formatting, slide layout and embedded content are not interpreted.");
    }
    internal static void Check(string root)
    {
        string dir=Path.Combine(root,"office-text-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            void Write(string file,Dictionary<string,string> parts){using var z=ZipFile.Open(file,ZipArchiveMode.Create);foreach(var part in parts){using var w=new StreamWriter(z.CreateEntry(part.Key).Open());w.Write(part.Value);}}
            var ppt=Path.Combine(dir,"slides.pptx");
            Write(ppt,new(){
                ["ppt/presentation.xml"]="""<p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><p:sldIdLst><p:sldId r:id="r2"/><p:sldId r:id="r1"/></p:sldIdLst></p:presentation>""",
                ["ppt/_rels/presentation.xml.rels"]="""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Target="slides/slide1.xml"/><Relationship Id="r2" Target="slides/slide2.xml"/></Relationships>""",
                ["ppt/slides/slide1.xml"]="""<s xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:p><a:r><a:t>Second slide</a:t></a:r></a:p></s>""",
                ["ppt/slides/slide2.xml"]="""<s xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:p><a:r><a:t>First slide</a:t></a:r></a:p></s>"""});
            var epub=Path.Combine(dir,"book.epub");
            Write(epub,new(){["META-INF/container.xml"]="""<container><rootfiles><rootfile full-path="OPS/book.opf"/></rootfiles></container>""",["OPS/book.opf"]="""<package><manifest><item id="a" href="a.xhtml"/><item id="b" href="b.xhtml"/></manifest><spine><itemref idref="b"/><itemref idref="a"/></spine></package>""",["OPS/a.xhtml"]="<html><body><p>Second section</p></body></html>",["OPS/b.xhtml"]="<html><body><p>First section</p></body></html>"});
            var odt=Path.Combine(dir,"document.odt");
            Write(odt,new(){["content.xml"]="""<doc xmlns:t="urn:oasis:names:tc:opendocument:xmlns:text:1.0"><t:p>OpenDocument fixture</t:p></doc>"""});
            var a=UniversalDocuments.Read(ppt,CancellationToken.None);var b=UniversalDocuments.Read(epub,CancellationToken.None);var c=UniversalDocuments.Read(odt,CancellationToken.None);
            if(!a.Complete||a.Text.IndexOf("First slide",StringComparison.Ordinal)>=a.Text.IndexOf("Second slide",StringComparison.Ordinal)||!b.Complete||b.Text.IndexOf("First section",StringComparison.Ordinal)>=b.Text.IndexOf("Second section",StringComparison.Ordinal)||!c.Text.Contains("OpenDocument fixture"))throw new IOException("Office format reading fixture failed.");
            try{Resolve("","../../escape");throw new Exception("Path escape accepted.");}catch(IOException){}
        }finally{Directory.Delete(dir,true);}
    }
}
