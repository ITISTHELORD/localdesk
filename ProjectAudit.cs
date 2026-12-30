using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ProjectAudit
{
    internal const string FeatureReviewExample="What features or fixes would you add to this app?";
    static bool Match(string q,string pattern)=>Regex.IsMatch(q,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool IsNamedHostReview(string q)=>Match(q,@"^\s*what\b[^.!?\r\n]{0,150}\b(?:add|improve|fix|change)\b[^.!?\r\n]{0,70}\b(?:LocalDesk|this app we are on)\b")
        && IsAudit(q);
    internal static bool IsAudit(string q){
        // An explicitly read-only review never grants shell or edit access.
        if(Match(q,@"^\s*(?:please\s+)?(?:audit|review|inspect|assess|analyse|analyze)\b")&&
            Match(q,@"\bread[-\s]+only\b|\b(?:do not|don['\u2019]t)\s+(?:run\s+(?:shell\s+)?commands?|change\s+(?:any\s+)?files?)\b"))return true;
        // Mixed edit requests stay on the normal reviewed agent path.
        if(EditRunOutcome.ExpectsChanges(q)||Regex.IsMatch(q,@"\b(?:and|then|also|please)\s+(?:implement|fix|edit|modify|change|update|delete|apply|build|install|run|execute|deploy|publish|rewrite|extract)\b",RegexOptions.IgnoreCase))return false;
        if(Regex.IsMatch(q,@"^\s*(?:implement|fix|edit|modify|change|update|delete|apply|build|install|run|execute|deploy|publish|rewrite|extract)\b",RegexOptions.IgnoreCase))return false;
        if(Match(q,@"^\s*what\s+(?:(?:features|fixes|improvements|changes|recommendations)(?:\s*(?:,|\bor\b|\band\b)\s*(?:features|fixes|improvements|changes|recommendations))*)\s+(?:would|could|should)\s+(?:you|we|I)\s+(?:add|suggest|make|prioriti[sz]e)\b"))return true;
        if(Match(q,@"^\s*what do you think would be some useful things to add to (?:this app(?: we are on)?|LocalDesk)\b"))return true;
        return Regex.IsMatch(q,@"^\s*(?:what\s+(?:improvements|changes|recommendations)\s+(?:would|could|should)|(?:please\s+)?(?:audit\b|(?:review|inspect|assess|analyse|analyze)\s+(?:this|the|my)\s+(?:project|extension|repository|codebase)\b)|(?:please\s+)?(?:suggest|recommend|identify)\s+(?:improvements|issues|changes|bugs))",RegexOptions.IgnoreCase);
    }
    const int MaxFiles=ProjectEvidence.FileLimit,MaxDepth=12,MaxRead=256*1024,MaxSources=512,MaxArchives=4;
    const int MaxSourceChars=16*1024*1024;
    sealed record Source(string Path,string? Entry,string Text,string Hash){
        internal string Label(string root)=>System.IO.Path.GetRelativePath(root,Path)+(Entry==null?"":"!"+Entry);
    }
    sealed record Fact(string Title,string Detail,Source Source,string Needle,int Priority);
    static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static bool Allowed(string name){
        var ext=Path.GetExtension(name).ToLowerInvariant();
        return ext is ".rs" or ".slint" or ".js" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".cs" or ".py" or ".html" or ".css" or ".md" or ".csproj" or ".sln" or ".toml" or ".txt" ||
            Path.GetFileName(name).ToLowerInvariant() is "manifest.json" or "package.json";
    }
    static bool Private(string name)=>Regex.IsMatch(name,@"(?:^|[/\\])(?:\.git|\.env[^/\\]*|secrets?|credentials?|private|node_modules|obj|bin|\.venv)(?:[/\\]|$)|(?:password|credential|secret|token|key)\.[^/\\]+$",RegexOptions.IgnoreCase);
    static bool EntrySafe(string name)=>!name.Contains(':')&&!name.StartsWith('/')&&!name.StartsWith('\\')&&!name.Split('/','\\').Any(s=>s=="..")&&!Private(name);
    static string? ReadText(Stream stream,long size){
        if(size<0||size>MaxRead)return null;
        using var r=new StreamReader(stream,Encoding.UTF8,true,4096,true);
        var chars=new char[(int)size+1];int n=r.ReadBlock(chars,0,chars.Length);
        return n>size?null:new string(chars,0,n);
    }
    static Source? Read(string path,string? entry){
        if(WorkspaceScope.HasReparsePoint(path))return null;
        if(entry==null){
            using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var text=ReadText(f,f.Length);return text==null?null:new(path,null,text,Hash(text));
        }
        if(!EntrySafe(entry))return null;
        using var z=ZipFile.OpenRead(path);
        if(z.Entries.Count>20000)return null;
        var matches=z.Entries.Where(e=>e.FullName==entry).Take(2).ToArray();
        if(matches.Length!=1)return null;
        using var stream=matches[0].Open();var content=ReadText(stream,matches[0].Length);
        return content==null?null:new(path,entry,content,Hash(content));
    }
    static int Rank(string name){
        string n=Path.GetFileName(name).ToLowerInvariant();
        return n switch{"localdesk.csproj"=>101,"backend.cs" or "modelstatuspanel.cs" or "editpreviewundo.cs" or "promptlibraryui.cs"=>84,"manifest.json"=>100,"core.js"=>95,"background.js"=>94,"dashboard.js"=>93,"advanced.js"=>92,"test-results.txt"=>91,"review-report.md"=>90,"release-notes.md"=>89,"package.json"=>88,"readme.md"=>87,_=>name.Contains("test",StringComparison.OrdinalIgnoreCase)?50:10};
    }
    static string Safe(string s)=>RunReport.Excerpt(s.Replace("`","'").Replace("[","(").Replace("]",")").Replace("<","(").Replace("> ",") "),180);
    internal static string Run(string root,string fallback,CancellationToken ct,string task="Review this project",bool mapOnly=false){
        if(!Directory.Exists(root)||WorkspaceScope.IsBroad(root,fallback)||WorkspaceScope.HasReparsePoint(root))throw new IOException("Choose a specific non-linked project folder.");
        var candidates=new List<string>();var q=new Queue<(string Path,int Depth)>();q.Enqueue((root,0));int seen=0,folders=0;bool limited=false;
        while(q.TryDequeue(out var dir)&&folders++<ProjectEvidence.FolderLimit&&seen<MaxFiles){
            ct.ThrowIfCancellationRequested();
            try{
                if(WorkspaceScope.HasReparsePoint(dir.Path))continue;
                foreach(var f in Directory.EnumerateFiles(dir.Path)){
                    if(++seen>MaxFiles){limited=true;break;}
                    if((!mapOnly||!Path.GetRelativePath(root,f).Split(Path.DirectorySeparatorChar).Any(BasaltNativeTools.Sensitive))&&!Private(Path.GetRelativePath(root,f))&&!WorkspaceScope.HasReparsePoint(f)&&(Allowed(f)||LargeArchives.IsZip(f)))candidates.Add(f);
                }
                foreach(var d in Directory.EnumerateDirectories(dir.Path)){
                    if(dir.Depth>=MaxDepth||q.Count+folders>=ProjectEvidence.FolderLimit){limited=true;break;}
                    if(!WorkspaceScope.Excluded.Contains(Path.GetFileName(d))&&!Private(Path.GetRelativePath(root,d)))q.Enqueue((d,dir.Depth+1));
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){limited=true;}
        }
        if(q.Count!=0||seen>=MaxFiles)limited=true;
        var sources=new List<Source>();var archives=new List<(string Path,string[] Tests,int Count)>();
        foreach(var path in candidates.Where(p=>!mapOnly&&LargeArchives.IsZip(p)).OrderByDescending(p=>Path.GetFileName(p).Contains("source",StringComparison.OrdinalIgnoreCase)).Take(MaxArchives)){
            ct.ThrowIfCancellationRequested();
            try{
                if(new FileInfo(path).Length>256L*1024*1024){limited=true;continue;}
                using var z=ZipFile.OpenRead(path);
                if(z.Entries.Count>20000){limited=true;continue;}
                var entries=z.Entries.Where(e=>e.Name.Length>0&&EntrySafe(e.FullName)).ToArray();
                var testNames=entries.Where(e=>Regex.IsMatch(e.FullName,@"(?:^|/)(?:tests?|specs?)/|\.(?:test|spec)\.",RegexOptions.IgnoreCase)&&Path.GetExtension(e.Name).ToLowerInvariant() is ".js" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".cs" or ".py").Select(e=>e.FullName).Distinct().Take(100).ToArray();
                archives.Add((path,testNames,entries.Length));
                // Read a bounded set directly from the archive. Never extract.
                foreach(var e in entries.Where(e=>Allowed(e.Name)&&e.Length<=MaxRead).OrderByDescending(e=>Rank(e.FullName)).Take(20)){
                    ct.ThrowIfCancellationRequested();if(sources.Count>=MaxSources)break;
                    if(entries.Count(x=>x.FullName==e.FullName)!=1)continue;
                    using var st=e.Open();var text=ReadText(st,e.Length);
                    if(text!=null)sources.Add(new(path,e.FullName,text,Hash(text)));
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){limited=true;}
        }
        int used=sources.Sum(x=>x.Text.Length);
        foreach(var path in candidates.Where(p=>!LargeArchives.IsZip(p)).OrderByDescending(Rank)){
            if(used>=MaxSourceChars||sources.Count>=MaxSources){limited=true;break;}
            ct.ThrowIfCancellationRequested();try{var s=Read(path,null);if(s!=null){used+=s.Text.Length;sources.Add(s);}}catch(Exception e) when(e is IOException or UnauthorizedAccessException){limited=true;}
        }
        var indexed=sources.Where(s=>!s.Label(root).Split('/','\\','!').Any(BasaltNativeTools.Sensitive))
            .Select(s=>new ProjectSymbolMap.Input(s.Label(root),s.Text));
        var distinctModules=indexed.GroupBy(s=>(s.Path.Split('!').Last().Replace('\\','/'),s.Text)).Select(g=>g.First());
        string map=mapOnly?ProjectSymbolMap.Render(distinctModules,task,ct):"";
        if(mapOnly)return map;
        var facts=new List<Fact>();
        void Find(string title,string detail,string needle,int priority,string? filename=null){
            var s=sources.FirstOrDefault(x=>(filename==null||Path.GetFileName(x.Entry??x.Path).Equals(filename,StringComparison.OrdinalIgnoreCase))&&x.Text.Contains(needle,StringComparison.OrdinalIgnoreCase));
            if(s!=null)facts.Add(new(title,detail,s,needle,priority));
        }
        // Positive evidence only. Absence from a bounded scan is not proof of absence.
        foreach(var manifest in sources.Where(s=>Path.GetFileName(s.Entry??s.Path)=="manifest.json").Take(4)){
            try{
                using var j=JsonDocument.Parse(manifest.Text);
                if(j.RootElement.TryGetProperty("manifest_version",out var mv)&&mv.TryGetInt32(out int version)){
                    bool firefox=j.RootElement.TryGetProperty("browser_specific_settings",out var b)&&b.TryGetProperty("gecko",out _)||j.RootElement.TryGetProperty("applications",out var a)&&a.TryGetProperty("gecko",out _);
                    string target=firefox?"Firefox target declared. ":"Browser target not established. ";
                    facts.Add(new("Compatibility review",target+$"Manifest V{version} is present. Verify target-browser documentation and runtime compatibility before proposing migration; MV2 alone is not evidence that a Firefox extension is broken. MDN documents Firefox background scripts rather than extension service workers for MV3; check https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/manifest.json/background before migration (reference checked 2026-12-01).",manifest,"manifest_version",1));
                    if(firefox&&version==3&&j.RootElement.TryGetProperty("background",out var bg)&&bg.ValueKind==JsonValueKind.Object&&bg.TryGetProperty("service_worker",out _)&&!bg.TryGetProperty("scripts",out _)&&!bg.TryGetProperty("page",out _))
                        facts.Add(new("Firefox background compatibility","This manifest declares a service worker without scripts or a page. Check Firefox support using the MDN reference; test background startup before release.",manifest,"service_worker",1));
                    if(j.RootElement.TryGetProperty("content_security_policy",out _))facts.Add(new("Existing CSP","A CSP is configured. Review its coverage and unsafe DOM sinks; do not claim CSP is absent.",manifest,"content_security_policy",2));
                    break;
                }
            }catch(JsonException){limited=true;}
        }
        if(sources.Any(s=>Path.GetFileName(s.Entry??s.Path).Equals("LocalDesk.csproj",StringComparison.OrdinalIgnoreCase)&&s.Text.Contains("<AssemblyName>LocalDesk</AssemblyName>",StringComparison.Ordinal))){
            Find("Existing LocalDesk desktop workspace","The project declares LocalDesk and references Avalonia; suggestions should concern this desktop project, not a generic service directory.","Include=\"Avalonia\"",1,"LocalDesk.csproj");
            Find("Existing model status panel","Improve or validate the existing status panel before proposing a second dashboard.","ModelStatusSnapshot",1,"ModelStatusPanel.cs");
            Find("Existing edit preview and undo","Review the existing selective patch and undo flow before proposing undo from scratch.","void UndoEntry(",1,"EditPreviewUndo.cs");
            Find("Check for stalled Ollama connections","The client has no global timeout. It passes cancellation tokens, so this is not proof of a hang. Test a stalled connection probe separately from a slow but healthy streaming reply before changing timeout behavior.","Timeout.InfiniteTimeSpan",2,"Backend.cs");
        }
        Find("Existing adaptive rate-limit handling","Cooldown logic exists. Prioritise observed scan reliability, Retry-After handling and recovery regressions rather than adding a second throttler.","cooldownAfter",1,"core.js");
        Find("Existing backup import","An import action exists. Verify round-trip preservation, migrations and rollback instead of recommending import from scratch.","case 'import'",1,"background.js");
        Find("Existing backup export","Dashboard export exists. Test round-trip fidelity and failure handling.","$('#export').onclick",2,"dashboard.js");
        Find("Existing custom retailer support","Custom-store validation is present. Test rule compatibility and exact-product identity before adding another configuration mechanism.","function customStore",2,"core.js");
        Find("Existing automated-test report","A saved PASS report exists; it is historical evidence, not proof this audit ran tests. Confirm the current source archive and rerun checks only on explicit request.","PASS",1,"test-results.txt");
        Find("Existing release verification","A prior review records lint results. Prioritise live browser and real retailer validation where the report says they were not verified.","No live retailer scan",1,"REVIEW-REPORT.md");
        Find("Existing dependency manifest","Review dependency versions, update policy and reproducible builds against the declared manifest; do not infer missing dependencies.","dependencies",2,"package.json");
        foreach(var note in sources.Where(s=>Path.GetFileName(s.Entry??s.Path).Equals("RELEASE-NOTES.md",StringComparison.OrdinalIgnoreCase))){
            var missing=Regex.Match(note.Text,@"\b(\d{1,5}) of (\d{1,5}) ([\w -]{2,36}) listings returned missing-page results",RegexOptions.IgnoreCase);
            if(missing.Success&&int.TryParse(missing.Groups[1].Value,out int count)&&int.TryParse(missing.Groups[2].Value,out int total)&&total>=5&&count<=total&&count*2>=total){
                facts.Add(new("Check the concentrated missing-page results",
                    $"The release notes report {count} of {total} {missing.Groups[3].Value} listings returned missing pages. Compare a confirmed missing page, a verification page and an available listing. Check their classifications and scheduled retry dates before changing scan frequency.",note,missing.Value,1));
            }
        }
        Find("Validate the Firefox UI and retailer timing","Run the same representative listing set on two scan profiles. Compare final outcomes, retry counts and elapsed time. The release report explicitly leaves this validation open.","Live Firefox UI and live retailer timing are not verified",2,"REVIEW-REPORT.md");
        Find("Validate the Firefox UI and retailer timing","Run the same representative listing set on two scan profiles. Compare final outcomes, retry counts and elapsed time. The release report explicitly leaves this validation open.","No live retailer scan, browser UI",2,"REVIEW-REPORT.md");
        // Separate verification pass reads the exact file/entry again. A changed source invalidates the finding.
        var verified=new List<Fact>();var checkedSources=new Dictionary<(string,string?),Source?>();
        foreach(var f in facts.OrderBy(x=>x.Priority)){
            ct.ThrowIfCancellationRequested();
            var key=(f.Source.Path,f.Source.Entry);
            if(!checkedSources.TryGetValue(key,out var reread)){
                try{reread=Read(key.Path,key.Entry);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){reread=null;}
                checkedSources[key]=reread;
            }
            if(reread?.Hash==f.Source.Hash&&reread.Text.Contains(f.Needle,StringComparison.OrdinalIgnoreCase))verified.Add(f);else limited=true;
        }
        map=ProjectSymbolMap.Render(distinctModules,task+" "+string.Join(" ",verified.Select(f=>f.Needle)),ct);
        var report=new StringBuilder("## Read-only project audit\n\n");
        report.AppendLine($"Inspected {sources.Count} bounded text sources and {archives.Count} ZIP inventories. No shell commands, project code or tests executed; no project files written or extracted. Recommendations are static source-backed checks, not an exhaustive model review.");
        report.AppendLine("\n### Prioritised findings");
        var testRows=new List<string>();
        var inventory=new List<string>();
        foreach(var f in verified.OrderBy(f=>f.Source.Entry!=null).DistinctBy(f=>(f.Title,f.Detail,f.Needle)).OrderBy(f=>f.Priority)){
            var index=f.Source.Text.IndexOf(f.Needle,StringComparison.OrdinalIgnoreCase);
            int line=1+f.Source.Text.Take(index).Count(c=>c=='\n');
            string evidence=$" Evidence: `{Safe(f.Source.Label(root))}:{line}` (`{Safe(f.Needle)}`).";
            if(f.Title.StartsWith("Existing ")||f.Title=="Compatibility review")
                inventory.Add($"- **{f.Title}** {f.Detail}"+evidence);
            else report.AppendLine($"- **P{f.Priority} {f.Title}** {f.Detail}"+evidence);
        }
        foreach(var a in archives.Where(a=>a.Tests.Length>0)){
            ct.ThrowIfCancellationRequested();
            // Reopen the central directory to independently verify the listed test path.
            try{
                if(WorkspaceScope.HasReparsePoint(a.Path)){limited=true;continue;}
                using var z=ZipFile.OpenRead(a.Path);
                if(z.Entries.Count<=20000&&z.GetEntry(a.Tests[0])!=null)testRows.Add($"- **Source archive contains test files:** `{Safe(Path.GetFileName(a.Path))}!{Safe(a.Tests[0])}` was independently confirmed. Inspect and run existing tests before proposing a new suite; inventory is bounded.");
                else limited=true;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){limited=true;}
        }
        if(verified.All(f=>f.Title.StartsWith("Existing ")||f.Title=="Compatibility review"))
            report.AppendLine("No specific defect or release gap was confirmed in the inspected sources.");
        report.AppendLine("\n### Existing features and historical checks");
        foreach(var row in inventory.Concat(testRows))report.AppendLine(row);
        if(map.Length>0)report.AppendLine("\n### Project code map\nLocations and possible call sites in the inspected sources.\n"+map);
        if(verified.Count==0&&archives.All(a=>a.Tests.Length==0))report.AppendLine("- No supported positive feature checks were confirmed. Do not infer missing features; request a targeted source review.");
        report.AppendLine("\n### Source inventory (selected)");
        foreach(var a in archives)report.AppendLine($"- `{Safe(Path.GetFileName(a.Path))}`: {a.Count} safe file entries; {a.Tests.Length} test-path matches (capped at 100).");
        foreach(var s in sources.Where(s=>s.Entry==null).OrderByDescending(s=>Rank(s.Path)).Take(12))report.AppendLine("- `"+Safe(s.Label(root))+"`");
        report.AppendLine("\n### Remaining");
        report.AppendLine("Validate runtime behaviour and current browser requirements before implementation. This scan does not establish that unobserved features are absent. "+(limited||seen>=MaxFiles||q.Count>0?"Some inputs were skipped or limits reached.":"Coverage is selective by design."));
        return report.ToString().Trim();
    }
    internal static void Check(string root){
        if(!IsAudit("What improvements would you make to this extension?")||!IsAudit("Review this project")||IsAudit("Review and fix this project")||IsAudit("Implement improvements"))throw new IOException("Audit intent regression.");
        if(!IsAudit(FeatureReviewExample)||!IsAudit("What fixes and improvements could we add to this app?")||!IsAudit("Review this project read-only. Don't run shell commands or change files.")||
            !IsNamedHostReview("What do you think would be some useful things to add to this app we are on, LocalDesk?")||
            IsAudit("Add a feature to this app")||IsAudit("What features would you add, then implement the first one")||IsAudit("What features does this app have?"))
            throw new IOException("Natural-language review routing regression.");
        var folder=Path.Combine(root,"audit-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try{
            var zip=Path.Combine(folder,"extension-source.zip");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)){
                void Add(string name,string text){using var w=new StreamWriter(z.CreateEntry(name).Open());w.Write(text);}
                Add("manifest.json","""{"manifest_version":2,"browser_specific_settings":{"gecko":{"id":"fixture@example.test"}},"content_security_policy":"script-src 'self'"}""");
                Add("core.js","function cooldownAfter(){}\nfunction customStore(){}");
                Add("background.js","switch(type){case 'import': break;}");
                Add("dashboard.js","$('#export').onclick=()=>{};");
                Add("tests/core.test.cjs","fixture");
                Add("../escaped.txt","not extracted");
            }
            File.WriteAllText(Path.Combine(folder,"test-results.txt"),"PASS existing test suite");
            string before=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
            var r=Run(folder,root,CancellationToken.None);
            if(!r.Contains("Existing adaptive rate-limit handling")||!r.Contains("Existing backup import")||!r.Contains("Existing custom retailer support")||!r.Contains("Existing CSP")||!r.Contains("Source archive contains test files")||!r.Contains("Firefox target declared")||Directory.GetFiles(folder).Length!=2||before!=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))))throw new IOException("Game Shelf audit regression.");
        }finally{Directory.Delete(folder,true);}
    }
}
