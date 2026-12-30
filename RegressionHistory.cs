using System.Text.Json;

namespace LocalDesk;

internal static class RegressionHistory

{

    internal static RegressionReport[] Read(string root,bool includeIncomplete=false){

        string dir=Path.Combine(root,"diagnostics","coding-regressions");

        if(!Directory.Exists(dir))return [];

        var reports=new List<RegressionReport>();

        foreach(var file in new DirectoryInfo(dir).EnumerateFiles("*.json").OrderByDescending(f=>f.LastWriteTimeUtc).Take(100)){

            if(file.Length>4_000_000)continue;

            try{

                var r=JsonSerializer.Deserialize<RegressionReport>(File.ReadAllText(file.FullName));

                if(r!=null&&(r.Complete||includeIncomplete)&&!string.IsNullOrWhiteSpace(r.Model)&&!string.IsNullOrWhiteSpace(r.Digest)&&!string.IsNullOrWhiteSpace(r.Mode)&&r.Results!=null&&(r.Complete?r.Results.Length==(r.Suite=="Extended six"?6:3):r.Results.Length>0&&r.Results.Length<(r.Suite=="Extended six"?6:3))&&r.Results.All(c=>c!=null&&c.Missing!=null&&c.TestConcerns!=null&&double.IsFinite(c.Seconds)&&c.Seconds>=0)&&

                   r.Results.Select(c=>c.Task).Distinct().Count()==r.Results.Length&&r.Results.Select(c=>c.Task).SequenceEqual((r.Suite=="Extended six"?CodingRegression.ExtendedTasks:CodingRegression.Tasks).Take(r.Results.Length).Select(t=>t.Name))&&double.IsFinite(r.Seconds)&&r.Seconds>0)reports.Add(r);

            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}

        }

        return reports.ToArray();

    }

    static bool Baseline(RegressionReport r)=>r.Mode.StartsWith("Independent generation",StringComparison.Ordinal);

    internal static string ReportIdentity(RegressionReport r)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r))));
    internal static bool CanResume(RegressionReport r,string model,string digest,int context,bool extended)=>!r.Complete&&(r.Version is 5 or 6 or 7&&Baseline(r)||r.Version==7&&r.Mode.StartsWith("Full repair pipeline",StringComparison.Ordinal)&&r.ReplaySource==null)&&r.Model==model&&r.Digest==digest&&r.Context==context&&r.Suite==(extended?"Extended six":"Core three")&&r.Results.Length>0&&r.Results.Length<(extended?6:3)&&r.Results.Select(c=>c.Task).SequenceEqual((extended?CodingRegression.ExtendedTasks:CodingRegression.Tasks).Take(r.Results.Length).Select(t=>t.Name));
    internal static double? Strength(RegressionReport[] reports,string model,string? digest,string question){

        if(digest==null)return null;

        string? task=CodingRegression.Tasks.FirstOrDefault(t=>TaskFocus.Kind(t.Prompt)==TaskFocus.Kind(question)).Name;

        if(string.IsNullOrEmpty(task))return null;

        // Only comparable v6, 16K, completed initial-generation runs. Require

        // repeated evidence; old reports and full pipeline reviewer results cannot bias model ranking.

        var cases=reports.Where(r=>r.Complete&&r.Model==model&&r.Digest==digest&&r.Version==7&&r.Context==16384&&r.Suite=="Core three"&&Baseline(r)&&r.ResumedFrom==null)

            .DistinctBy(ReportIdentity).Take(5).SelectMany(r=>r.Results.Where(c=>c.Task==task)).ToArray();

        if(cases.Length<2)return null;

        return cases.Average(c=>c.Production=="Compiled"?(0.6+(c.Tests=="Test code compiled"?0.2:0)+(c.Missing.Length==0?0.2:0)):0);

    }

    internal static string[] Compare(RegressionReport[] reports){

        var rows=new List<string>();

        var newest=reports.Where(r=>r.Complete&&r.Version==7&&r.Context==16384&&r.Suite=="Core three"&&Baseline(r)&&r.ResumedFrom==null)

            .GroupBy(r=>r.Model).Select(g=>g.First()).ToArray();

        if(newest.Length>1){

            rows.Add("HEAD-TO-HEAD — latest 16K initial-generation runs (v7)");

            foreach(var task in CodingRegression.Tasks){

                rows.Add(task.Name+": "+string.Join(" | ",newest.Select(r=>{var c=r.Results.Single(x=>x.Task==task.Name);return $"{r.Model}: {c.Production}; {c.Tests}; {c.Missing.Length} concerns; {c.Seconds:F1}s";})));

            }

        }

        foreach(var full in reports.Where(r=>r.Complete&&r.Version>=2&&!Baseline(r)&&r.ReplaySource==null).GroupBy(r=>(r.Model,r.Digest,r.Context,r.Suite,r.Version,r.ResumedFrom!=null)).Select(g=>g.First())){

            int initial=full.Results.Count(c=>c.InitialProduction=="Compiled"),final=full.Results.Count(c=>c.Production=="Compiled");

            int initialTest=full.Results.Count(c=>c.InitialTests=="Test code compiled"),finalTest=full.Results.Count(c=>c.Tests=="Test code compiled");

            rows.Add($"{full.Model} pipeline outcome (may include fresh generation): production {initial}/{full.Results.Length} → {final}/{full.Results.Length}; tests {initialTest}/{full.Results.Length} → {finalTest}/{full.Results.Length}; {full.Seconds:F1}s.");

        }

        foreach(var group in reports.GroupBy(r=>(r.Model,r.Digest,r.Context,r.Mode,r.Version,r.ReplaySource,r.Suite,r.ResumedFrom!=null))){

            var latest=group.First();var previous=group.Skip(1).FirstOrDefault();

            string Summary(RegressionReport r)=>$"production {r.Results.Count(c=>c.Production=="Compiled")}/{r.Results.Length}; tests {r.Results.Count(c=>c.Tests=="Test code compiled")}/{r.Results.Length}; {r.Seconds:F1}s";

            rows.Add($"{latest.Model} · {latest.Context:N0} ctx · {(Baseline(latest)?"Initial":latest.ReplaySource!=null?"Saved-source replay":"Full repair")} v{latest.Version} ({latest.Suite}{(latest.ResumedFrom!=null?", resumed":"")}): {Summary(latest)}"+(previous==null?"":" | previous "+Summary(previous)));

            foreach(var c in latest.Results)rows.Add($"  {c.Task}: {c.Production}; {c.Tests}; {c.Missing.Length} concerns; {c.Seconds:F1}s"+(previous?.Results.FirstOrDefault(p=>p.Task==c.Task) is {} p?$" (previous {p.Seconds:F1}s)":""));

        }

        return rows.Take(60).ToArray();

    }

    internal static void Check(){

        var c=new RegressionCase("CSV parser","Compiled","Test code compiled",[],[],2);

        var r=new RegressionReport("model","digest",16384,true,"Independent generation",3,[c],7);

        var incomplete=r with{Complete=false,Suite="Extended six"};
        if(!CanResume(incomplete,"model","digest",16384,true)||CanResume(incomplete,"model","wrong",16384,true)||CanResume(incomplete,"model","digest",8192,true)||CanResume(incomplete,"model","digest",16384,false))throw new IOException("Resume identity fixture failed.");
        if(!CanResume(incomplete with{Mode="Full repair pipeline (compiler/static only)"},"model","digest",16384,true)||
            CanResume(incomplete with{Mode="Full repair pipeline (compiler/static only)",Version=6},"model","digest",16384,true))throw new IOException("Full pipeline checkpoint version fixture.");
        string q=CodingRegression.Tasks[0].Prompt;

        if(Strength([r],"model","digest",q)!=null||Strength([r,r],"model","digest",q)!=null||Strength([r,r with{Seconds=4}],"model","digest",q)!=1||Strength([r,r],"model","changed",q)!=null||Strength([r with{Mode="Full repair"},r],"model","digest",q)!=null)throw new IOException("Task evidence isolation regression.");

    }

}

