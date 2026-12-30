using System.Text;
using System.Text.RegularExpressions;

namespace LocalDesk;

internal static class DocumentPassages
{
    sealed record Passage(string Text,string Place,int Line);
    static readonly Regex Layout=new(@"^\[(Page \d+|Table \d+ row \d+)\]|^(sheet\d+ row \d+):",RegexOptions.IgnoreCase);
    static bool MatchesLocation(string place,string question){
        // Restrict only explicit, single locations. Ranges and comparisons use normal ranking.
        var locations=Regex.Matches(question,@"\b(page|table|sheet|row)\s*#?\s*(\d+)\b",RegexOptions.IgnoreCase);
        if(locations.Count==0||locations.Count==1&&Regex.IsMatch(question,@"\d+\s*(?:[-–—,&/]|to\b|through\b|and\b|or\b)\s*(?:page|row|table|sheet)?\s*\d",RegexOptions.IgnoreCase))return true;
        if(locations.GroupBy(m=>m.Groups[1].Value,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))return true;
        return locations.All(m=>Regex.IsMatch(place,@"\b"+m.Groups[1].Value+@"\s*"+m.Groups[2].Value+@"\b",RegexOptions.IgnoreCase));
    }
    internal static ArchiveEvidence[] Retrieve(NativeDocument document,string name,string question,CancellationToken ct){
        var passages=new List<Passage>();
        var section="";int line=0;
        using var reader=new StringReader(document.Text);
        while(reader.ReadLine() is {} row){
            line++;ct.ThrowIfCancellationRequested();
            var marker=Layout.Match(row);
            if(marker.Success){
                if(marker.Groups[1].Value.StartsWith("Page ",StringComparison.OrdinalIgnoreCase))section=marker.Groups[1].Value;
                row=row[marker.Length..];
            }
            string place=marker.Success?marker.Value.Trim('[',']',':'):section;
            for(int offset=0;offset<row.Length;offset+=500){
                string text=row.Substring(offset,Math.Min(500,row.Length-offset)).Trim();
                if(text.Length>0)passages.Add(new(text,place,line));
                if(row.Length-offset<=500)break;
            }
        }
        // Interpret coordinates only for formats whose extractor supplies those labels.
        var ext=Path.GetExtension(name).ToLowerInvariant();
        string coordinates=ext switch{
            ".pdf"=>@"page", ".docx"=>@"table|row", ".xlsx"=>@"sheet|row",_=>""
        };
        if(coordinates.Length>0){
            string requested=Regex.Replace(question,@"\b(page|table|sheet|row)(?=\s*#?\s*\d)",m=>
                Regex.IsMatch(m.Value,"^(?:"+coordinates+")$",RegexOptions.IgnoreCase)?m.Value:"item",RegexOptions.IgnoreCase);
            var allowed=passages.Select(p=>p.Place).Distinct().Where(place=>MatchesLocation(place,requested)).ToHashSet();
            passages.RemoveAll(p=>!allowed.Contains(p.Place));
        }
        if(passages.Count==0)return [];
        var terms=Regex.Matches(question.ToLowerInvariant(),@"[\p{L}\d][\p{L}\d_-]{2,}").Select(m=>m.Value)
            .Except(new[]{"what","when","which","where","with","the","for","this","that","and","does","document","chapter","please","summarize"}).Distinct().Take(32).ToArray();
        var counts=terms.Select(t=>passages.Count(p=>p.Text.Contains(t,StringComparison.OrdinalIgnoreCase)||p.Place.Contains(t,StringComparison.OrdinalIgnoreCase))).ToArray();
        double Score(Passage p)=>terms.Select((t,i)=>p.Text.Contains(t,StringComparison.OrdinalIgnoreCase)||p.Place.Contains(t,StringComparison.OrdinalIgnoreCase)?
            Math.Log(1d+passages.Count/(1d+counts[i])):0).Sum();
        var ranked=passages.Select((p,i)=>(Index:i,Rank:Score(p))).Where(x=>x.Rank>0).OrderByDescending(x=>x.Rank).Select(x=>x.Index);
        // Distribute general questions across the body and fill gaps between topic matches.
        var candidates=ranked.Concat(Enumerable.Range(0,5).Select(i=>i*(passages.Count-1)/4));
        var used=new HashSet<int>();var result=new List<ArchiveEvidence>();
        foreach(int i in candidates){
            ct.ThrowIfCancellationRequested();
            if(used.Contains(i))continue;
            var center=passages[i];bool Same(int j)=>j>=0&&j<passages.Count&&passages[j].Place==center.Place;
            int first=Same(i-1)?i-1:i,last=Same(i+1)?i+1:i;
            string excerpt=string.Join("\n",passages.GetRange(first,last-first+1).Select(p=>p.Text));
            string place=(center.Place.Length>0?center.Place+", ":"")+$"extracted lines {passages[first].Line}-{passages[last].Line}";
            result.Add(new("Z"+(result.Count+1),name,place,excerpt,true));
            for(int j=first;j<=last;j++)used.Add(j);
            if(result.Count>=5)break;
        }
        return result.ToArray();
    }
}
