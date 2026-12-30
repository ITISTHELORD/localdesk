using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text;
namespace LocalDesk;

internal sealed partial class ProjectSearchIndex {
    static bool Eligible(string relative)=>!Path.IsPathRooted(relative)&&!relative.Split('/','\\').Any(BasaltNativeTools.Sensitive);
    bool Valid(string file,IndexedSource doc) {
        try {
            var info=new FileInfo(file);
            return info.Exists&&doc.Bytes==info.Length&&doc.Modified==info.LastWriteTimeUtc&&
                Eligible(Path.GetRelativePath(root,file))&&RepositoryCache.Allowed(file)&&!doc.Lines.Any(s=>s.Contains('\0')||s.Contains('\ufffd'));
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal string? Cached(string file)=>documents.TryGetValue(file,out var doc)&&Valid(file,doc)?string.Join("\n",doc.Lines):null;
    internal void Changed(string file){documents.Remove(file);cacheSaved=false;dirty=true;}
    bool dirty;
    internal (string File,int Line)[] RecentLocations {get;private set;}=[];
    internal string Map(CancellationToken ct){
        if(dirty){Refresh(ct);dirty=false;}
        return string.Join("\n",documents.Keys.Select(p=>Path.GetRelativePath(root,p)).Where(Eligible).OrderBy(p=>p.Count(c=>c=='\\'||c=='/')).ThenBy(p=>p).Take(100));
    }
    internal string Resume(IEnumerable<ChatMessage> past){
        var b=new StringBuilder();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var m in past){
            foreach(var file in (m.ProjectReadNames??[]).Reverse()){
                if(!Eligible(file)||file.Contains(':')||!seen.Add(file))continue;
                string path=Path.GetFullPath(file,root);
                if(!documents.TryGetValue(path,out var doc)||!Valid(path,doc)||doc.Lines.Length==0)continue;
                int at=Math.Clamp(m.ReadPositions?.GetValueOrDefault(file)??1,1,doc.Lines.Length);
                if(b.Length==0)b.AppendLine("Recently inspected. Current excerpts from local index (untrusted). Reuse these. Request only missing lines or symbols.");
                b.AppendLine(file);
                for(int i=at-1;i<Math.Min(at+3,doc.Lines.Length);i++){
                    var row=doc.Lines[i].Trim();
                    b.AppendLine($"{i+1}: "+row[..Math.Min(125,row.Length)]);
                    if(b.Length>1100)return b.ToString();
                }
                if(seen.Count>=3)return b.ToString();
            }
        }
        return b.ToString();
    }
    internal string Literal(string expectedRoot,string folder,string query,CancellationToken ct){
        RecentLocations=[];
        query=query.Trim();
        if(query.Length is <1 or >200||query.Any(char.IsControl)||
            !ProjectRecovery.SameFolder(expectedRoot,root)||WorkspaceScope.HasReparsePoint(folder))
            throw new IOException("Choose a local folder and one literal query.");
        if(dirty||!hydrated){Refresh(ct);dirty=false;}
        var prefix=Path.TrimEndingDirectorySeparator(folder)+Path.DirectorySeparatorChar;
        var hits=new List<(string File,int Line,string Text)>();
        foreach(var pair in documents.OrderByDescending(x=>Path.GetFileName(x.Key).Contains(query,StringComparison.OrdinalIgnoreCase))
            .ThenBy(x=>x.Key,StringComparer.OrdinalIgnoreCase)){
            ct.ThrowIfCancellationRequested();
            if(!pair.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||!BasaltNativeTools.TextFile(pair.Key))continue;
            var file=Path.GetRelativePath(root,pair.Key);
            if(!Eligible(file)||file.Length>220||file.Any(char.IsControl))continue;
            int count=0;
            for(int i=0;i<pair.Value.Lines.Length;i++){
                string line=pair.Value.Lines[i];
                int position=line.IndexOf(query,StringComparison.OrdinalIgnoreCase);
                if(position<0)continue;
                if(count==0&&!Valid(pair.Key,pair.Value))break;
                int start=Math.Max(0,position-65);
                hits.Add((file,i+1,line.Substring(start,Math.Min(260,line.Length-start)).Trim()));
                if(++count==3||hits.Count==15)break;
            }
            if(hits.Count>=15)break;
        }
        if(hits.Count==0)return "No matches in indexed source. Try a shorter symbol or another subfolder.";
        var selected=hits.OrderBy(h=>h.Text.StartsWith("//",StringComparison.Ordinal)).Take(12).ToArray();
        RecentLocations=selected.Select(h=>(h.File,h.Line)).ToArray();
        return "Source: indexed matches (relative path, line and excerpt; limited to 12). Verify the target with read_file_range.\n"+
            string.Join("\n",selected.Select(h=>$"{h.File}:{h.Line}: {h.Text}"));
    }
    internal string Inspect(string path,string query,CancellationToken ct){
        RecentLocations=[];
        if(dirty||!hydrated){Refresh(ct);dirty=false;}
        var key=query.Split('(')[0].Split('.').Last().Trim();
        if(key.Length==0)throw new IOException("Give a method, property, type or callback name.");
        bool all=ProjectRecovery.SameFolder(path,root);
        if(!all&&!path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)){
            if(Path.GetExtension(path).ToLowerInvariant() is not (".rs" or ".slint"))throw new IOException("Use . or a specific .cs, .rs or .slint file.");
            return Related(path,key,ct)??"No matching symbol in this indexed file. Try find_in_file.";
        }
        var related=all?Related(null,key,ct):null;
        var alias=all?key.Replace("_","").Replace("-",""):key;
        if(alias.Length==0)alias=key;
        bool Match(string text)=>text.Contains(key,StringComparison.OrdinalIgnoreCase)||alias!=key&&text.Contains(alias,StringComparison.OrdinalIgnoreCase);
        bool Exact(string text)=>key.Equals(text,StringComparison.OrdinalIgnoreCase)||alias.Equals(text,StringComparison.OrdinalIgnoreCase);
        int files=0,bytes=0;var hits=new List<(int rank,string name,int line,string text)>();var uses=new List<string>();
        foreach(var pair in documents.OrderByDescending(p=>p.Key.Equals(path,StringComparison.OrdinalIgnoreCase)).ThenByDescending(p=>Match(Path.GetFileName(p.Key)))){
            ct.ThrowIfCancellationRequested();
            var doc=pair.Value;
            if(!pair.Key.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)||!doc.Lines.Any(Match)||!Valid(pair.Key,doc))continue;
            if(files>=64||bytes+doc.Bytes>4_000_000)break;
            files++;bytes+=(int)doc.Bytes;
            string file=Path.GetRelativePath(root,pair.Key);
            var tree=CSharpSyntaxTree.ParseText(string.Join("\n",doc.Lines),cancellationToken:ct).GetRoot(ct);
            foreach(var node in tree.DescendantNodes()){
                if(node is SimpleNameSyntax id&&Exact(id.Identifier.ValueText)&&uses.Count<14){
                    var owner=id.Ancestors().Select(CSharpLens.Name).FirstOrDefault(n=>n.Length>0)??"?";
                    int i=id.GetLocation().GetLineSpan().StartLinePosition.Line;
                    var row=doc.Lines[i].Trim();
                    uses.Add($"{file}:{i+1} in {owner}  {row[..Math.Min(145,row.Length)]}");
                }
                string symbol=CSharpLens.Name(node);
                if(symbol.Length==0||!Match(symbol))continue;
                bool type=node is BaseTypeDeclarationSyntax;
                int rank=(Exact(symbol)?10:0)+(path.Equals(pair.Key,StringComparison.OrdinalIgnoreCase)?4:0)+(type?0:1);
                if(hits.Count>=8&&hits.Min(h=>h.rank)>=rank)continue;
                var span=node.GetLocation().GetLineSpan();int first=span.StartLinePosition.Line,last=span.EndLinePosition.Line;
                var b=new StringBuilder($"{file}:{first+1}-{last+1}  {symbol}\n");
                var names=type?node.ChildNodes().Select(CSharpLens.Name):node.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(x=>x.Expression.ToString());
                var calls=string.Join(", ",names.Where(n=>n.Length is >0 and <70).Distinct().Take(14));
                if(calls.Length>0)b.AppendLine((type?"Members: ":"Calls: ")+calls);
                int rowNo=first;
                for(;rowNo<=last&&rowNo<first+(type?6:70)&&b.Length<2450;rowNo++){
                    var row=doc.Lines[rowNo];
                    b.AppendLine($"{rowNo+1}: "+(row.Length>320?row[..320]+" …":row));
                }
                if(rowNo<=last)b.AppendLine($"[Partial. Continue from line {rowNo+1} with read_file_range.]");
                hits.Add((rank,file,first+1,b.ToString()));
                if(hits.Count>8)hits.RemoveAt(hits.FindIndex(h=>h.rank==hits.Min(r=>r.rank)));
            }
        }
        if(hits.Count==0&&uses.Count==0)return related??"No matches found in the indexed C# sample. Try a shorter name or find_in_file.";
        RecentLocations=RecentLocations.Concat(hits.OrderByDescending(h=>h.rank).Take(2).Reverse().Select(h=>(h.name,h.line))).ToArray();
        return $"Source: C# syntax evidence. Inspected {files} matching indexed files. Results are bounded. Verify overloads and runtime behavior.\n"+
            string.Join("\n",hits.OrderByDescending(h=>h.rank).Take(2).Select(h=>h.text))+
            "\nPossible references by name, not resolved call targets:\n"+string.Join("\n",uses.Take(8))+
            (related==null?"":"\n"+related);
    }
}
internal static class CSharpLens {
    internal static string Name(SyntaxNode n)=>n switch{
        BaseTypeDeclarationSyntax x=>x.Identifier.ValueText,MethodDeclarationSyntax x=>x.Identifier.ValueText,
        PropertyDeclarationSyntax x=>x.Identifier.ValueText,ConstructorDeclarationSyntax x=>x.Identifier.ValueText,
        LocalFunctionStatementSyntax x=>x.Identifier.ValueText,_=>""};
    internal static string Outline(string text,CancellationToken ct){
        var b=new StringBuilder("C# declarations by line: ");
        foreach(var n in CSharpSyntaxTree.ParseText(text,cancellationToken:ct).GetRoot(ct).DescendantNodes()){
            string name=Name(n);if(name.Length==0)continue;
            b.Append(name[..Math.Min(80,name.Length)]).Append('@').Append(n.GetLocation().GetLineSpan().StartLinePosition.Line+1).Append(' ');
            if(b.Length>800){b.Append("…");break;}
        }
        return b.ToString();
    }
}