using System.Globalization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text.Json;
namespace LocalDesk;
internal static class InvestigationMath
{
    static double D(string s)=>double.Parse(s,CultureInfo.InvariantCulture);
    const string Num=@"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?";
    internal static (double Angle,string Axis)? Rotation(string text)
    {
        var block=Regex.Match(text,@"quat[fdh]\[\]\s+rotations\.timeSamples\s*=\s*\{([^}]{1,2500})\}");
        if(!block.Success)return null;
        var pattern=@"(?:^|,)\s*"+Num+@"\s*:\s*\[\s*\(\s*("+Num+@")\s*,\s*("+Num+@")\s*,\s*("+Num+@")\s*,\s*("+Num+@")\s*\)\s*\]";
        var m=Regex.Matches(block.Groups[1].Value,pattern).Cast<Match>().ToArray();
        if(m.Length!=2)return null; // Only an unambiguous single-joint, two-sample block.
        double[] Q(Match x)=>x.Groups.Cast<Group>().Skip(1).Select(g=>D(g.Value)).ToArray();
        var a=Q(m[0]);var b=Q(m[1]);
        double na=Math.Sqrt(a.Sum(x=>x*x)),nb=Math.Sqrt(b.Sum(x=>x*x));
        if(!double.IsFinite(na)||!double.IsFinite(nb)||na<.999-0.01||nb<.999-0.01||na>1.01||nb>1.01)return null;
        // q2 * conjugate(q1), scalar-first USD quaternions.
        double w=(b[0]*a[0]+b[1]*a[1]+b[2]*a[2]+b[3]*a[3])/(na*nb);
        double x=(-b[0]*a[1]+b[1]*a[0]-b[2]*a[3]+b[3]*a[2])/(na*nb);
        double y=(-b[0]*a[2]+b[1]*a[3]+b[2]*a[0]-b[3]*a[1])/(na*nb);
        double z=(-b[0]*a[3]-b[1]*a[2]+b[2]*a[1]+b[3]*a[0])/(na*nb);
        if(w<0){w=-w;x=-x;y=-y;z=-z;}
        var angle=2*Math.Acos(Math.Clamp(w,-1,1))*180/Math.PI;
        var length=Math.Sqrt(x*x+y*y+z*z);
        if(length<1e-6)return (angle,"none");
        var axis=new[]{x/length,y/length,z/length};var labels=new[]{"X","Y","Z"};
        int largest=Array.IndexOf(axis.Select(Math.Abs).ToArray(),axis.Select(Math.Abs).Max());
        return (angle,Math.Abs(axis[largest])>.9999?(axis[largest]<0?"-":"")+labels[largest]:"non-cardinal");
    }
    internal static double? Percent(double before,double after)=>before==0||!double.IsFinite(before)||!double.IsFinite(after)?null:(after-before)/Math.Abs(before)*100;
    internal static string? Explain(ArchiveEvidence e)
    {
        if(e.Observation?.StartsWith("USDA motion-related")!=true)return null;
        if(Rotation(e.Excerpt) is {} r&&r.Axis!="none")
            return $"Calculated shortest relative rotation: approximately {r.Angle.ToString("0.#",CultureInfo.InvariantCulture)}° about {r.Axis} (quaternion delta; not a world-space axis).";
        return null;
    }
    internal static void Check()
    {
        var r=Rotation("quatf[] rotations.timeSamples = { 1: [(1,0,0,0)], 10: [(0.7071,0.7071,0,0)] }");
        if(r==null||Math.Abs(r.Value.Angle-90)>.01||r.Value.Axis!="X"||Percent(80,100)!=25||Percent(0,1)!=null||Rotation("quatf[] rotations.timeSamples = { 1: [(1,0,0,0),(1,0,0,0)], 10: [(0,1,0,0)] }")!=null)throw new Exception("Numerical calculation fixture failed.");
    }
}
public sealed record CachedPrefix(string Text,bool Complete);
internal sealed class InvestigationDiskCache
{
    const int MaxFile=24*1024*1024, MaxChars=4000000;
    readonly string path;readonly Dictionary<string,CachedPrefix> rows=new(StringComparer.Ordinal);int chars;bool dirty;
    InvestigationDiskCache(string file){path=file;}
    internal static InvestigationDiskCache? Open(string? root,string archive,CancellationToken ct)
    {
        if(root==null)return null;
        try{
            if(new FileInfo(archive).Length>512L*1024*1024)return null;
            using var stream=File.Open(archive,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[1024*1024];
            int n;while((n=stream.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);}
            var dir=Path.Combine(root,"archive-prefix-cache-v1");Directory.CreateDirectory(dir);
            var p=Path.Combine(dir,Convert.ToHexString(hash.GetHashAndReset())+".json");
            var cache=new InvestigationDiskCache(p);
            if(File.Exists(p)&&new FileInfo(p).Length<=MaxFile){
                try{var data=JsonSerializer.Deserialize<Dictionary<string,CachedPrefix>>(File.ReadAllText(p));if(data!=null)foreach(var row in data.Take(300)){if(row.Value!=null&&row.Value.Text!=null&&row.Value.Text.Length<=64000&&cache.chars+row.Value.Text.Length<=MaxChars){cache.rows[row.Key]=row.Value;cache.chars+=row.Value.Text.Length;}}File.SetLastWriteTimeUtc(p,DateTime.UtcNow);}catch(JsonException){}
            }
            return cache;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or NotSupportedException){return null;}
    }
    internal string Identity=>Path.GetFileNameWithoutExtension(path);
    internal bool TryGet(string key,out CachedPrefix? value)=>rows.TryGetValue(key,out value);
    internal void Add(string key,string text,bool complete)
    {
        if(rows.ContainsKey(key)||rows.Count>=300||chars+text.Length>MaxChars)return;
        rows[key]=new(text,complete);chars+=text.Length;dirty=true;
    }
    internal void Save()
    {
        if(!dirty)return;
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            var json=JsonSerializer.SerializeToUtf8Bytes(rows);if(json.Length>MaxFile)return;
            File.WriteAllBytes(tmp,json);File.Move(tmp,path,true);dirty=false;
            long total=0;foreach(var f in new DirectoryInfo(Path.GetDirectoryName(path)!).GetFiles("*.json").OrderByDescending(f=>f.LastWriteTimeUtc)){total+=f.Length;if(total>96L*1024*1024)try{f.Delete();}catch(IOException){}}
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}finally{try{File.Delete(tmp);}catch{}}
    }
    internal static void Check(string root,CancellationToken ct)
    {
        string p=Path.Combine(root,"cache-fixture-"+Guid.NewGuid()+".zip");try{File.WriteAllText(p,"one");var a=Open(root,p,ct)!;a.Add("entry","marker",true);a.Save();if(!Open(root,p,ct)!.TryGet("entry",out var v)||v?.Text!="marker")throw new Exception("Persistent cache miss.");File.WriteAllText(p,"two");if(Open(root,p,ct)!.TryGet("entry",out _))throw new Exception("Changed archive reused stale cache.");}finally{File.Delete(p);}
    }
}
public sealed record ContributionObservation(int Runs,int CandidateFindings,int ReusedFindings,double Seconds);
internal static class InvestigationRouting
{
    internal static double PredictedLoad(DeskSettings s,FitChoice f,int context,bool warm)
    {
        if(warm)return 0;
        var observed=s.ResidencyResults.GetValueOrDefault(f.Digest+"|"+context);
        if(observed is {Runs:>0}&&observed.Runs>observed.WarmRuns)return observed.LoadSeconds/(observed.Runs-observed.WarmRuns);
        var bench=s.Benchmarks.GetValueOrDefault(f.Model.Id)?.OrderBy(x=>Math.Abs(x.Context-context)).FirstOrDefault();
        return bench?.Load??s.RoleBenchmarks.GetValueOrDefault(f.Model.Id)?.LoadSeconds??20;
    }
    internal static bool UsePrimary(DeskSettings s,FitChoice? f,int context,bool warm,bool standalone,string prompt,bool covered)
    {
        if(!string.IsNullOrWhiteSpace(s.IntelligentReviewer)||!standalone||!covered||SmartInference.Complex(prompt,false,false)||Regex.IsMatch(prompt,@"\b(compare|calculate|audit|verify|explain why|implement|design|recommend|extract|convert|how to)\b",RegexOptions.IgnoreCase))return false;
        var contribution=f?.Digest is {} d?s.Contributions.GetValueOrDefault(d):null;
        return f==null||!warm&&(PredictedLoad(s,f,context,false)>=8||contribution is {Runs:>=3}&&contribution.ReusedFindings==0&&contribution.Seconds/contribution.Runs>=8);
    }
    internal static int Context(FitChoice fit,IEnumerable<ResidentMemory>? resident,int maximum)
    {
        int cap=Math.Min(maximum,fit.Context);
        var warm=resident?.FirstOrDefault(r=>r.Name.Equals(OllamaClient.RuntimeModel(fit.Model.Id),StringComparison.OrdinalIgnoreCase)&&r.Context is >=4096&&r.Context<=cap)?.Context;
        return warm??Math.Min(cap,4096);
    }
    internal static void Record(DeskSettings s,string? digest,int accepted,int reused,double seconds)
    {
        if(string.IsNullOrEmpty(digest))return;
        if(!s.Contributions.TryGetValue(digest,out var r)){if(s.Contributions.Count>=128)return;r=new(0,0,0,0);}
        if(r.Runs>=1000)r=new(r.Runs/2,r.CandidateFindings/2,r.ReusedFindings/2,r.Seconds/2);
        s.Contributions[digest]=new(r.Runs+1,r.CandidateFindings+accepted,r.ReusedFindings+reused,r.Seconds+Math.Clamp(seconds,0,300));
    }
    internal static void Check()
    {
        var s=new DeskSettings();var f=new FitChoice(LocalModel.Gemma,8192,"fixture",true,true,false,false,null,"a");
        if(!UsePrimary(s,f,4096,false,true,"look at these files",true)||UsePrimary(s,f,4096,true,true,"look at these files",true)||UsePrimary(s,f,4096,false,true,"compare these files",true))throw new Exception("Single-model gate failed.");
        s.IntelligentReviewer=f.Model.Id;if(UsePrimary(s,f,4096,false,true,"look at these files",true))throw new Exception("Explicit reviewer preference ignored.");
    }
}
