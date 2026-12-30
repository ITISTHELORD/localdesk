using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
namespace LocalDesk;
public sealed record EvidenceReference(string Id,string File,string Location,string SourceHash);
internal sealed record SourcePassage(EvidenceReference Reference,string Text);
internal sealed class EvidenceIndex
{
    static readonly HashSet<string> Stop=new("the a an and or to in of is was were be been being for on at from with as by this that these those it he she they his her their him them which who what where when why how not have has had could would should can may might did do does about than then there but so into over said says".Split(' '),StringComparer.OrdinalIgnoreCase);
    static string[] Terms(string s)=>Regex.Matches(s.ToLowerInvariant(),@"[\p{L}\p{N}]+").Select(x=>x.Value).Where(x=>x.Length>=2&&!Stop.Contains(x)).ToArray();
    readonly List<SourcePassage> passages=[];
    readonly Dictionary<string,SourcePassage> byId=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,List<int>> postings=new(StringComparer.OrdinalIgnoreCase);
    internal int Count=>passages.Count;
    internal EvidenceIndex(IEnumerable<NativeDocument> docs)
    {
        foreach(var doc in docs.Where(d=>d.Complete).DistinctBy(d=>d.Path,StringComparer.OrdinalIgnoreCase).Take(100)){
            string hash=PersistentVectors.Hash(doc.Text);
            int paragraph=0;
            foreach(var p in doc.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries)){
                paragraph++;
                // Keep exact source spans, including punctuation. Bound large paragraphs with overlap.
                for(int at=0;at<p.Length;at+=750){
                    if(passages.Count>=12000)return;
                    string span=p.Substring(at,Math.Min(1000,p.Length-at));
                    if(string.IsNullOrWhiteSpace(span))continue;
                    string id="E"+PersistentVectors.Hash(doc.Path.ToUpperInvariant()+"|"+hash+"|"+paragraph+"|"+at)[..16];
                    var item=new SourcePassage(new(id,doc.Name,$"text block {paragraph}, offset {at}",hash),span);
                    byId[id]=item;
                    int i=passages.Count;passages.Add(item);
                    if(!RustText.AddWords(span,i,postings,Stop)) foreach(var t in Terms(span).Distinct()) {
                        if(!postings.TryGetValue(t,out var rows))postings[t]=rows=[];
                        rows.Add(i);
                    }
                    if(at+span.Length>=p.Length)break;
                }
            }
        }
    }
    internal SourcePassage? Find(string id)=>byId.GetValueOrDefault(id);
    internal bool ContainsTerm(string name)=>name.Length>=3&&postings.TryGetValue(name.ToLowerInvariant(),out var rows)&&rows.Count>0;
    internal IReadOnlyList<SourcePassage> Search(string query,int limit=8,string? excludeFile=null)
    {
        var expanded=query;
        // Generic lexical query expansion, especially useful when a user asks for an unknown name.
        if(Regex.IsMatch(query,@"\bship\b",RegexOptions.IgnoreCase))expanded+=" vessel aboard board";
        if(Regex.IsMatch(query,@"\b(?:called|named|name)\b",RegexOptions.IgnoreCase))expanded+=" called named name";
        var words=Terms(expanded).Distinct().Take(100).ToArray();
        var scores=new Dictionary<int,double>();
        foreach(var term in words){
            if(!postings.TryGetValue(term,out var rows))continue;
            double weight=Math.Log(1+(passages.Count-rows.Count+.5)/(rows.Count+.5));
            foreach(int i in rows)scores[i]=scores.GetValueOrDefault(i)+weight;
        }
        if(Regex.IsMatch(query,@"\b(?:ship|vessel)\b",RegexOptions.IgnoreCase)&&Regex.IsMatch(query,@"\b(?:called|named|name)\b",RegexOptions.IgnoreCase)){
            foreach(int i in scores.Keys.ToArray())
                if(Regex.IsMatch(passages[i].Text,@"\b(?:aboard|on board)\s+(?:the\s+)?\p{Lu}[\p{Ll}\p{M}]{2,}\b"))scores[i]+=7;
        }
        // Entity-exact and phrase signals supplement lexical relevance; no extra inference or GPU load.
        var entities=Regex.Matches(query,@"\b\p{Lu}[\p{Ll}\p{M}]{2,}\b").Select(m=>m.Value.ToLowerInvariant()).Where(t=>!Stop.Contains(t)).Distinct().Take(30);
        foreach(var term in entities)if(postings.TryGetValue(term,out var rows))foreach(int i in rows)scores[i]=scores.GetValueOrDefault(i)+1.5;
        return scores.Where(x=>excludeFile==null||!passages[x.Key].Reference.File.Equals(excludeFile,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x=>x.Value).ThenBy(x=>x.Key).Take(Math.Clamp(limit,1,24)).Select(x=>passages[x.Key]).ToArray();
    }
    internal string Packet(string query,int budget=2600,string? excludeFile=null)
    {
        var b=new StringBuilder();var seen=new HashSet<string>();
        // Retrieve rare proper names individually first so one new name is not drowned out by common plot terms.
        var names=Regex.Matches(query,@"\b\p{Lu}[\p{Ll}\p{M}]{2,}\b").Select(m=>m.Value).Distinct().Where(x=>postings.TryGetValue(x.ToLowerInvariant(),out var p)&&p.Count<=Math.Max(5,passages.Count/12)).Take(12);
        var hits=names.SelectMany(n=>Search(n,1,excludeFile)).Concat(Search(query,12,excludeFile));
        foreach(var hit in hits){
            if(!seen.Add(hit.Reference.Id))continue;
            var line=$"[{hit.Reference.Id}] {hit.Reference.File}, {hit.Reference.Location}: {hit.Text}\n";
            if(b.Length+line.Length>budget)continue;
            b.Append(line);
        }
        return b.ToString();
    }
    internal bool SupportsQuote(string id,string quote)=>quote.Length>=8&&Find(id)?.Text.Contains(quote,StringComparison.Ordinal)==true;
    internal static bool Focused(string prompt)=>Regex.IsMatch(prompt.Trim(),@"^(?:who (?:is|was)|what (?:is|was|did|happened to)|where (?:is|was|did)|when (?:is|was|did)|why did|tell me about)\s+",RegexOptions.IgnoreCase)
        &&!Regex.IsMatch(prompt,@"\b(?:all|every|whole|entire|compare|summari[sz]e|overview|list|how many|throughout)\b",RegexOptions.IgnoreCase);
    internal static string[] Citations(string answer)=>Regex.Matches(answer,@"\bE[0-9A-F]{16}\b",RegexOptions.IgnoreCase).Select(m=>m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    internal static bool ValidCitations(string answer,string packet,EvidenceIndex index)=>Citations(answer) is {Length:>0} ids&&ids.All(id=>index.Find(id)!=null&&packet.Contains("["+id+"]",StringComparison.OrdinalIgnoreCase));
    internal static void Check()
    {
        var a=new NativeDocument("one","Chapter One.docx","Wes worked in The Well. The ship was called Lir.",true,null);
        var b=new NativeDocument("four","Chapter Four.docx","The captain never paid. His secretary was the only other person permitted to request drinks without payment. A bottle was labelled 1961.",true,null);
        var index=new EvidenceIndex([a,b]);
        var h=index.Search("Lir",1).Single();
        if(h.Reference.File!=a.Name||!index.SupportsQuote(h.Reference.Id,"ship was called Lir")||index.SupportsQuote(h.Reference.Id,"ship was called Moon")||!index.Packet("Lir",1000,b.Name).Contains("Lir"))throw new IOException("Evidence index exact source fixture failed.");
        if(!ValidCitations("The ship is Lir ["+h.Reference.Id+"]",index.Packet("Lir"),index)||ValidCitations("E0000000000000000",index.Packet("Lir"),index))throw new IOException("Evidence citation fixture failed.");
        var changed=new EvidenceIndex([a with{Text=a.Text+" Changed."}]);if(changed.Find(h.Reference.Id)!=null)throw new IOException("Evidence ID invalidation failed.");
    }
}
