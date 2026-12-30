using System.Text;
using System.Text.RegularExpressions;

namespace LocalDesk;

internal static class ProjectSymbolMap
{
    internal sealed record Input(string Path,string Text);
    sealed record Symbol(string File,string Name,int Line);
    static readonly Regex Declaration=new(@"\b(?:function\*?|class|interface|record|struct|def)\s+([A-Za-z_$][\w$]*)|\b(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*=\s*(?:async\s+)?(?:function\b|\([^)]{0,180}\)\s*=>|[\w$]+\s*=>)|\b(?:public|private|internal|protected)\s+(?:static\s+|async\s+|override\s+)*(?:[\w<>?,.\[\]]+\s+)([\w]+)\s*\(");
    static readonly Regex Call=new(@"\b([A-Za-z_$][\w$]*)\s*\(");
    static readonly Regex Import=new("""(?:\bfrom\s*|\brequire\s*\(\s*|\bimport\s*(?:\(\s*)?)["'](\.[^"']{1,160})["']""");
    internal static string Render(IEnumerable<Input> sources,string task,CancellationToken ct)
    {
        var terms=Regex.Matches(task.ToLowerInvariant(),@"[a-z0-9]{3,}").Select(m=>m.Value)
            .Except(new[]{"what","would","this","the","you","make","extension","please","project","improvements"}).Distinct().Take(24).ToArray();
        var symbols=new List<Symbol>();
        var calls=new Dictionary<string,List<(string File,int Line)>>(StringComparer.Ordinal);
        var imports=new Dictionary<string,HashSet<string>>();
        foreach(var file in sources.Where(s=>Regex.IsMatch(s.Path,@"\.(?:[cm]?js|tsx?|jsx|cs|py|rs|slint)$",RegexOptions.IgnoreCase)).Take(512)){
            ct.ThrowIfCancellationRequested();
            string path=file.Path.Replace('\\','/');
            var refs=imports[path]=new(StringComparer.Ordinal);
            using var reader=new StringReader(file.Text);
            for(int line=1;line<=12000 && reader.ReadLine() is {} code;line++){
                if((line&255)==0)ct.ThrowIfCancellationRequested();
                if(code.Length>3500)continue;
                foreach(Match m in Import.Matches(code))refs.Add(m.Groups[1].Value);
                var decl=Declaration.Match(code);
                if(!decl.Success&&(path.EndsWith(".rs",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".slint",StringComparison.OrdinalIgnoreCase)))
                    decl=Regex.Match(code,@"\b(?:fn|enum|trait|mod|component|callback|global)\s+([A-Za-z_][\w-]*)");
                var name=decl.Success?decl.Groups.Cast<Group>().Skip(1).First(g=>g.Success).Value:"";
                if(name.Length>0 && symbols.Count<10000)symbols.Add(new(path,name,line));
                foreach(Match m in Call.Matches(code)){
                    var target=m.Groups[1].Value;
                    if(target==name)continue;
                    if(!calls.TryGetValue(target,out var loc)){if(calls.Count>=12000)continue;calls[target]=loc=[];}
                    if(loc.Count<12)loc.Add((path,line));
                }
            }
        }
        static string Scope(string file)=>file.Contains('!')?file[..file.IndexOf('!')]:"";
        var unique=symbols.GroupBy(s=>(Scope(s.File),s.Name)).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
        IEnumerable<(string File,int Line)> References(Symbol s){
            if(!calls.TryGetValue(s.Name,out var uses))return [];
            return uses.Where(u=>Scope(u.File)==Scope(s.File)&&(u.File==s.File||
                unique.Contains((Scope(s.File),s.Name))&&imports.TryGetValue(u.File,out var deps)&&deps.Any(x=>
                    Path.GetFileNameWithoutExtension(x).Equals(Path.GetFileNameWithoutExtension(s.File.Split('!').Last()),StringComparison.OrdinalIgnoreCase))));
        }
        int Relevance(Symbol s)=>terms.Count(t=>s.Name.Contains(t,StringComparison.OrdinalIgnoreCase))*8+
            terms.Count(t=>s.File.Contains(t,StringComparison.OrdinalIgnoreCase))*3+
            Math.Min(4,References(s).DistinctBy(x=>x.File).Count());
        var ranked=symbols.OrderByDescending(Relevance).ThenBy(s=>s.File.Contains("test",StringComparison.OrdinalIgnoreCase)).ThenBy(s=>s.File,StringComparer.Ordinal).ThenBy(s=>s.Line)
            .GroupBy(s=>s.File).Select(g=>new Queue<Symbol>(g.Take(4))).ToArray();
        var result=new StringBuilder();int rows=0;
        for(int pass=0;pass<4;pass++)foreach(var group in ranked){
            if(!group.TryDequeue(out var sym))continue;
            var row=$"- {sym.File}:{sym.Line}  {sym.Name}";
            var locations=References(sym).ToArray();
            if(locations.Length>0)
                row+=" | possible calls "+string.Join(", ",locations.DistinctBy(x=>x.File).Take(2).Select(x=>$"{x.File}:{x.Line}"));
            if(pass==0&&imports[sym.File].Count>0)row+=" | imports "+string.Join(", ",imports[sym.File].Order().Take(3));
            if(result.Length+row.Length+2>3200||rows>=18)continue;
            result.AppendLine(row);rows++;
        }
        return result.ToString().TrimEnd();
    }
}
