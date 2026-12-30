using System.Globalization;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class ClaimGuard
{
    internal static string? NormalizeReferences(string claim,string id)
    {
        var refs=Regex.Matches(claim,@"\[(?:[ZI]\d+)\]",RegexOptions.IgnoreCase);
        if(refs.Any(m=>!m.Value.Equals("["+id+"]",StringComparison.OrdinalIgnoreCase)))return null;
        // A repeated correct reference may introduce a copied quotation. Retain the prose only.
        if(refs.Count>0)claim=claim[..refs[0].Index].Trim();
        return claim;
    }
    static string Number(string value)=>decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)?number.ToString("G29",CultureInfo.InvariantCulture):value;
    static HashSet<string> Numbers(string text)=>Regex.Matches(text,@"(?<![\w.])[-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?(?![\w.])").Select(m=>Number(m.Value)).ToHashSet();
    internal static string? Check(string claim,string excerpt)
    {
        // Check literals, not arithmetic: calculated conclusions need their own derivation.
        var text=Regex.Replace(claim,@"\b[^\s]+\.(?:usda|usdc|usd|blend|py|txt|md|zip)\b","",RegexOptions.IgnoreCase);
        var supplied=Numbers(excerpt);
        foreach(var n in Numbers(text))if(!supplied.Contains(n))return "Numeric literal not in selected excerpt: "+n;
        // A default value is not a time sample. Parse simple scalar authored attributes.
        foreach(Match m in Regex.Matches(excerpt,@"\b([\w:]+)\.timeSamples\s*=\s*\{([^}]{1,2000})\}")){
            var pairs=Regex.Matches(m.Groups[2].Value,@"(?:^|,)\s*(-?\d+(?:\.\d+)?)\s*:\s*(-?\d+(?:\.\d+)?)(?=\s*[,} ]|\s*$)").Cast<Match>().ToArray();
            if(pairs.Length<2)continue;
            var range=Regex.Match(text,@"\b(?:scal(?:es?|ing|ed)|chang(?:es?|ing|ed)|var(?:ies|ying|ied)|values?)\s+(?:from\s+)([-+]?\d+(?:\.\d+)?)\s+to\s+([-+]?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
            if(range.Success&&(Number(range.Groups[1].Value)!=Number(pairs[0].Groups[2].Value)||Number(range.Groups[2].Value)!=Number(pairs[^1].Groups[2].Value)))return "Claim confuses default/endpoint values with authored scalar samples.";
        }
        // Avoid asserting motion on a static/default attribute.
        if(Regex.IsMatch(text,@"\b(?:time.sampled|animated)\s+[^.;]{0,80}\btranslations\b",RegexOptions.IgnoreCase)&&excerpt.Contains("rotations.timeSamples",StringComparison.Ordinal)&&!excerpt.Contains("translations.timeSamples",StringComparison.Ordinal))return "Translation samples not present in the selected rotation evidence.";
        return null;
    }
    internal static void SelfCheck()
    {
        const string src="float size = 1.0 float size.timeSamples = { 2: -2.0, 4: -4.0, }";
        if(Check("size scaling from 1.0 to -4.0",src)==null||Check("size scaling from -2.0 to -4.0",src)!=null||Check("frame 99",src)==null)throw new Exception("Numerical evidence check failed.");
        if(NormalizeReferences("Valid finding [Z7] copied quote","Z7")!="Valid finding"||NormalizeReferences("Wrong [Z8]","Z7")!=null)throw new Exception("Reviewer reference recovery failed.");
    }
}
public sealed record ResidencyObservation(int Runs,int WarmRuns,double LoadSeconds,double InferenceSeconds);
internal static class CollaborationEconomy
{
    internal static void Record(DeskSettings s,string? digest,int context,bool warm,double load,double inference)
    {
        if(string.IsNullOrEmpty(digest))return;
        var key=digest+"|"+context;
        if(!s.ResidencyResults.TryGetValue(key,out var r)){if(s.ResidencyResults.Count>=256)return;r=new(0,0,0,0);}
        if(r.Runs>=1000)r=new(r.Runs/2,r.WarmRuns/2,r.LoadSeconds/2,r.InferenceSeconds/2);
        s.ResidencyResults[key]=new(r.Runs+1,r.WarmRuns+(warm?1:0),r.LoadSeconds+Math.Clamp(load,0,300),r.InferenceSeconds+Math.Clamp(inference,0,300));
    }
    internal static double Cost(DeskSettings s,string? digest,int context)
    {
        if(digest==null||!s.ResidencyResults.TryGetValue(digest+"|"+context,out var r)||r.Runs<3)return 0;
        return (r.LoadSeconds+r.InferenceSeconds)/r.Runs;
    }
    internal static bool Skip(DeskSettings s,FitChoice fit,bool warm,string prompt,bool strongEvidence)
    {
        if(!string.IsNullOrWhiteSpace(s.IntelligentReviewer)||!strongEvidence||warm||fit.ConcurrentFit||SmartInference.Complex(prompt,false,false))return false;
        // Skip only after multiple measured poor-quality, costly reviews, never on a single failure.
        return fit.ReviewReliability is <0.35&&Cost(s,fit.Digest,Math.Min(fit.Context,8192))>12;
    }
    internal static void Check()
    {
        var s=new DeskSettings();for(int i=0;i<3;i++)Record(s,"a",4096,false,12,8);
        var f=new FitChoice(LocalModel.Gemma,4096,"fixture",true,true,false,false,null,"a",0.2);
        if(!Skip(s,f,false,"look at these files",true)||Skip(s,f,true,"look at these files",true)||Skip(s,f,false,"look at these files",false))throw new Exception("Adaptive collaboration guard failed.");
    }
}
