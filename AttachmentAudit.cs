using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class AttachmentAudit{
    internal static bool Manifest(FileAttachment f)=>!f.IsFolder&&f.IsText&&Regex.IsMatch(f.Name,@"^manifest(?:\[\d+\])?\.json$",RegexOptions.IgnoreCase);
    internal static bool Supported(FileAttachment f)=>f.IsFolder||Manifest(f);
    internal static bool CanReview(string prompt,IReadOnlyList<FileAttachment> files,int images)=>images==0&&files.Count==1&&Supported(files[0])&&(ProjectAudit.IsAudit(prompt)||string.IsNullOrWhiteSpace(prompt)||Regex.IsMatch(prompt,@"^\s*(?:please\s+)?(?:review|audit|inspect|assess|analyse|analyze)\s+(?:the\s+)?(?:attached\s+)?(?:folder|manifest|files?)\s*[.!?]?\s*$",RegexOptions.IgnoreCase));
    internal static string Run(FileAttachment f,string fallback,CancellationToken ct,string task="Review this project"){
        ct.ThrowIfCancellationRequested();
        if(f.IsFolder)return ProjectAudit.Run(f.SourcePath,fallback,ct,task);
        if(!Manifest(f)||!File.Exists(f.StoredPath)||WorkspaceScope.HasReparsePoint(f.StoredPath)||new FileInfo(f.StoredPath).Length>1024*1024)throw new IOException("Saved manifest snapshot unavailable; reattach the manifest.");
        var text=File.ReadAllText(f.StoredPath);
        using var doc=JsonDocument.Parse(text);var m=doc.RootElement;
        if(m.ValueKind!=JsonValueKind.Object||!m.TryGetProperty("manifest_version",out var mv)||!mv.TryGetInt32(out int version))throw new IOException("Attachment is not a valid extension manifest.");
        string name=RunReport.Excerpt(f.Name.Replace("`","'"),100);
        string Ref(string field){int offset=text.IndexOf("\""+field+"\"",StringComparison.Ordinal);return "`"+name+":"+(1+text.Take(Math.Max(0,offset)).Count(c=>c=='\n'))+"`";}
        var b=new StringBuilder("## Manifest-only review\n\nOnly the attached manifest snapshot was inspected. JavaScript, runtime behaviour, retailer compatibility, tests and actual memory usage cannot be established from this file. No files changed or tests run.\n");
        bool firefox=m.TryGetProperty("browser_specific_settings",out var bs)&&bs.ValueKind==JsonValueKind.Object&&bs.TryGetProperty("gecko",out var gecko)&&gecko.ValueKind==JsonValueKind.Object;
        if(firefox){
            b.AppendLine("\n- **P1 - Firefox compatibility:** Gecko is explicitly declared. Manifest V"+version+" alone does not establish a need for migration. Do not prescribe Chrome service workers or Google's update endpoint for this Firefox target. Check Mozilla's background manifest documentation before a migration. Evidence: "+Ref("browser_specific_settings")+".");
            if(bs.GetProperty("gecko").TryGetProperty("data_collection_permissions",out _))b.AppendLine("- **P2 - Privacy:** Data collection declarations are already present. Check actual collection and disclosure against the source rather than assume they are absent. Evidence: "+Ref("data_collection_permissions")+".");
        }else b.AppendLine("\n- **P1 - Target browser:** Manifest V"+version+" is declared; target browser requirements need confirmation before migration. Evidence: "+Ref("manifest_version")+".");
        if(m.TryGetProperty("optional_permissions",out var optional)&&optional.ValueKind==JsonValueKind.Array&&optional.EnumerateArray().Any(x=>x.ValueKind==JsonValueKind.String&&x.GetString() is "https://*/*" or "<all_urls>"))
            b.AppendLine("- **P1 - Optional permissions:** Broad optional host access is declared, not necessarily granted. Inspect the permission request flow and custom site requirements before narrowing it; removal could break intended functionality. Evidence: "+Ref("optional_permissions")+".");
        if(m.TryGetProperty("background",out var bg)&&bg.ValueKind==JsonValueKind.Object&&bg.TryGetProperty("persistent",out var persist)&&persist.ValueKind==JsonValueKind.True)
            b.AppendLine("- **P2 - Background lifecycle:** Persistent background scripts are configured. Profile idle resource use and verify alarms, long-running scans and recovery before changing the lifecycle. The manifest does not prove excessive resource use. Evidence: "+Ref("background")+".");
        if(m.TryGetProperty("content_security_policy",out _))b.AppendLine("- **P2 - Content security:** A CSP is present. Retain restrictive defaults unless a verified functional requirement justifies a narrowly scoped change. Evidence: "+Ref("content_security_policy")+".");
        if(m.TryGetProperty("icons",out var icons)&&icons.ValueKind==JsonValueKind.Object&&icons.EnumerateObject().Count()==1)b.AppendLine("- **P3 - Icon coverage:** Only one icon size is declared; consider additional appropriate sizes and check actual assets. Evidence: "+Ref("icons")+".");
        b.AppendLine("\nAttach the full extension folder for source-backed checks of existing features, tests and compatibility. These recommendations are conditional, not a comprehensive extension audit.");
        return b.ToString();
    }
    internal static void Check(string root){
        string dir=Path.Combine(root,"attachment-audit-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            var path=Path.Combine(dir,"manifest[1].json");
            File.WriteAllText(path,"""{"manifest_version":2,"browser_specific_settings":{"gecko":{"data_collection_permissions":{"required":["websiteContent"]}}},"optional_permissions":["https://*/*"],"background":{"persistent":true},"content_security_policy":"script-src 'self'; object-src 'none'","icons":{"96":"icon.png"}}""");
            var f=new FileAttachment{Name="manifest[1].json",SourcePath=path,StoredPath=path,IsText=true};
            var folder=AttachedFiles.ImportFolder(dir,root);
            const string q="What improvements would you make to this extension?";
            if(!CanReview(q,[f],0)||!CanReview(q,[folder],0)||CanReview("Implement improvements",[folder],0)||CanReview(q,[f,folder],0)||CanReview(q,[f],1))throw new IOException("Attachment audit routing fixture.");
            var report=Run(f,root,CancellationToken.None);
            if(!report.Contains("Manifest-only")||!report.Contains("Firefox compatibility")||!report.Contains("Data collection declarations are already present")||!report.Contains("Broad optional host access")||!report.Contains("A CSP is present")||!report.Contains("Only one icon size"))throw new IOException("Manifest review fixture.");
            if(!Run(folder,root,CancellationToken.None).Contains("Read-only project audit")||Directory.GetFiles(dir).Length!=1)throw new IOException("Folder audit fixture.");
            if(!JsonSerializer.Deserialize<FileAttachment>(JsonSerializer.Serialize(folder))!.IsFolder)throw new IOException("Folder serialization fixture.");
        }finally{Directory.Delete(dir,true);}
    }
}
