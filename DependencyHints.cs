using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal sealed record SourceRelation(string Source,string Target,string Symbol,int Line)
{
    public override string ToString()=>$"{Source}:{Line} → {Target} · {Symbol}";
}
internal static class DependencyHints
{
    static readonly Regex Declaration=new(@"\b(?:class|interface|record|struct|enum|trait|def|function|fn)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]{2,})",RegexOptions.Compiled);
    static readonly Regex Word=new(@"\b[A-Za-z_][A-Za-z0-9_]{2,}\b",RegexOptions.Compiled);
    internal static List<SourceRelation> Find(string root,Dictionary<string,IndexedSource> docs,string query,CancellationToken ct)
    {
        var symbols=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        foreach(var (file,doc) in docs)
        {
            ct.ThrowIfCancellationRequested();
            foreach(var line in doc.Lines)foreach(Match m in Declaration.Matches(line))
            {var name=m.Groups[1].Value;if(!symbols.TryGetValue(name,out var files))symbols[name]=files=new(StringComparer.OrdinalIgnoreCase);files.Add(file);}
        }
        var words=Word.Matches(query).Select(m=>m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        if(words.Length==0)return [];
        var candidates=symbols.Where(x=>x.Value.Count==1&&words.Any(w=>x.Key.Contains(w,StringComparison.OrdinalIgnoreCase)||x.Value.Single().Contains(w,StringComparison.OrdinalIgnoreCase))).Take(100).ToDictionary(x=>x.Key,x=>x.Value.Single(),StringComparer.Ordinal);
        var results=new List<SourceRelation>();var seen=new HashSet<string>();
        foreach(var (file,doc) in docs)
        {
            ct.ThrowIfCancellationRequested();
            for(int i=0;i<doc.Lines.Length;i++)foreach(Match m in Word.Matches(doc.Lines[i]))
                if(candidates.TryGetValue(m.Value,out var target)&&!file.Equals(target,StringComparison.OrdinalIgnoreCase)&&seen.Add(file+"|"+target+"|"+m.Value))
                {results.Add(new(Path.GetRelativePath(root,file),Path.GetRelativePath(root,target),m.Value,i+1));if(results.Count>=150)return results;}
        }
        return results;
    }
    internal static void Check(string root)
    {
        var docs=new Dictionary<string,IndexedSource>{{Path.Combine(root,"A.cs"),new(1,DateTime.UtcNow,["class Widget {}"])},{Path.Combine(root,"B.cs"),new(1,DateTime.UtcNow,["var instance = new Widget();"])}};
        var rows=Find(root,docs,"Widget",CancellationToken.None);if(rows.Count!=1||rows[0].Source!="B.cs"||rows[0].Target!="A.cs")throw new Exception("Dependency hint test failed.");
    }
}
