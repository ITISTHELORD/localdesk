namespace LocalDesk;

internal static class EvidenceUpgradeChecks
{
    internal static void Run(){
        var inputs=new[]{new ProjectSymbolMap.Input("core.js","export function cooldownAfter() { return 45; }"),
            new ProjectSymbolMap.Input("scan.js","import { cooldownAfter } from './core.js';\nfunction scan() { return cooldownAfter(); }")};
        var map=ProjectSymbolMap.Render(inputs,"cooldown",CancellationToken.None);
        if(!map.Contains("core.js:1  cooldownAfter")||!map.Contains("possible calls scan.js:2")||!map.Contains("./core.js")||map.Length>3200)throw new IOException("Project map fixture failed.");
        string body="[Page 1]\n"+string.Concat(Enumerable.Repeat("Unrelated chapter background.\n",1400))+"[Page 9]\nBefore landing.\nEva receives the moonstone.\nAfter landing.";
        var passages=DocumentPassages.Retrieve(new("sample","sample",body,true,null),"sample","Who receives the moonstone?",CancellationToken.None);
        if(!passages.Any(p=>p.Entry.Contains("Page 9")&&p.Excerpt.Contains("Before landing.")&&p.Excerpt.Contains("After landing.")))throw new IOException("End-of-document retrieval failed.");
        var sheet=DocumentPassages.Retrieve(new("sheet","sheet","sheet1 row 12: 25 | Apples\nsheet1 row 13: 62 | Pears",true,null),"sheet","Pears",CancellationToken.None);
        if(!sheet[0].Entry.Contains("row 13")||!AnchorPacket.FromPassages(sheet).Text.Contains("62 | Pears"))throw new IOException("Spreadsheet location fixture failed.");
        var audit=new ChatMessage{Role="assistant",Successful=true,ReadOnlyAudit=true,Text="ZIP inventories; Project code map"};
        var draft=MainWindow.WorkflowSkill(audit);
        if(draft==null||draft.Enabled||!draft.Instructions.Contains("code map")||MainWindow.WorkflowSkill(new ChatMessage{Role="assistant",ReadOnlyAudit=true})!=null)throw new IOException("Workflow skill eligibility regression.");
        foreach(var test in PracticalCases.Create()){
            string expected=test.Prose
                ? "The library closed early today after a power outage, and we are sorry for the disruption. We plan to welcome you back tomorrow at our usual time. Thank you for your patience, and please stop by again soon."
                : test.Answer;
            string json=System.Text.Json.JsonSerializer.Serialize(new{answer=expected,source=test.Source});
            var good=PracticalCases.Grade(test,new(json,"stop"),2,3);
            var cut=PracticalCases.Grade(test,new(json,"length"),2,3);
            if(!good.Answer||!good.Citation||cut.Answer||cut.Citation)throw new IOException("Incomplete or valid comparison misgraded.");
        }
        string pages="[Page 1]\nBudget alpha\n[Page 2]\nBudget beta";
        var pdf=new NativeDocument("sample.pdf","sample.pdf",pages,true,null);
        var selected=DocumentPassages.Retrieve(pdf,pdf.Name,"Which budget appears on page 2?",CancellationToken.None);
        if(selected.Length!=1||selected[0].Excerpt!="Budget beta"||DocumentPassages.Retrieve(pdf,pdf.Name,"Budget on page 12?",CancellationToken.None).Length!=0)
            throw new IOException("Explicit page location regression.");
        var sheetData=new NativeDocument("data.xlsx","data.xlsx","sheet1 row 3: Apples\nsheet2 row 3: Pears\nsheet2 row 13: Beans",true,null);
        var exact=DocumentPassages.Retrieve(sheetData,sheetData.Name,"What is in sheet 2, row 3?",CancellationToken.None);
        if(exact.Length!=1||exact[0].Excerpt!="Pears")throw new IOException("Explicit worksheet row regression.");
        var docPath=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".docx");
        try{
            using(var zip=System.IO.Compression.ZipFile.Open(docPath,System.IO.Compression.ZipArchiveMode.Create)){
                using var writer=new StreamWriter(zip.CreateEntry("word/document.xml").Open());
                writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:tbl><w:tr><w:tc><w:p><w:r><w:t>Budget alpha</w:t></w:r></w:p></w:tc></w:tr><w:tr><w:tc><w:p><w:r><w:t>Budget beta</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>""");
            }
            var doc=UniversalDocuments.Read(docPath,CancellationToken.None,locations:true);
            var row=DocumentPassages.Retrieve(doc,doc.Name,"Budget in table 1, row 2?",CancellationToken.None);
            if(row.Length!=1||row[0].Excerpt!="Budget beta"||!row[0].Entry.Contains("Table 1 row 2"))throw new IOException("DOCX extraction and retrieval regression.");
        }finally{File.Delete(docPath);}
        var q=PracticalCases.Create()[0];
        var g=PracticalCases.Grade(q,new("""{"answer":"ShopTo","source":"WRONG"}""","stop"),1,null);
        if(!g.Answer||g.Citation)throw new IOException("Benchmark must score answer and citation independently.");
    }
}
