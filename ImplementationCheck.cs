namespace LocalDesk;
internal static class ImplementationCheck{
    internal static async Task Run(string root,bool nano=false){
        var folder=Directory.CreateDirectory(Path.Combine(root,"Probe")).FullName;
        var id="ORCHID_"+Guid.NewGuid().ToString("N")[..6];
        var code="public static class Pricing {\n"+string.Concat(Enumerable.Repeat("    // sample fixture for large source inspection\n",300))+
            "    public static string DiscountLabel(int price) {\n        return price>9?\""+id+"\":\"none\";\n    }\n}\n";
        string path=Path.Combine(folder,"Pricing.cs");File.WriteAllText(path,code);
        void Log(string value)=>File.AppendAllText(Path.Combine(root,"test.log"),DateTime.Now.ToString("HH:mm:ss")+" "+value+"\n");
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(nano?10:8));var ct=limit.Token;
        try{
            using var gl=await ProjectEngine.Start(new Conversation{Mode="agent",QwenProject=true,NanoProject=nano,GlimmerProject=!nano},ct,Log);var stats=new RateSummary();int previews=0;
            gl.Meter=s=>{stats.Include(s);if(s.Finished)Log(stats.Format(s)+" · "+s.Tokens+" tokens");else previews++;};
            File.WriteAllText(Path.Combine(folder,"Shop.cs"),"class Shop { public string Show()=>Pricing.DiscountLabel(12); }");
            var index=new ProjectSearchIndex(folder,root);
            index.Search("DiscountLabel",ct);
            var answer=await BasaltNativeTools.Run(folder,"Use inspect_implementation with path . and query DiscountLabel. For price 12 give the exact returned string and name the file which calls DiscountLabel. No other information.",false,16384,(m,t,c)=>gl.Turn(m,t,false,c),(_,_)=>throw new IOException("Unexpected write"),Log,ct,new ProjectRunMonitor(),index);
            if(!answer.Contains(id)||!answer.Contains("Shop.cs")||File.ReadAllText(path)!=code||stats.Calls<2||stats.Average<=0||(!nano&&previews==0))throw new IOException($"Inspection failed, {stats.Calls} measured, {previews} previews, literal matched={answer.Contains(id)}");
            Log("PASS real C# lookup, exact literal, correct caller file, unchanged file, "+previews+" live samples, "+stats.Calls+" measured calls.");
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
}