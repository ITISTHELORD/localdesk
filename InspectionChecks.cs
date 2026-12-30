using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class InspectionChecks{
    sealed class ReviewSession:IProjectSession {
        public void Dispose(){}
        public Task<BasaltToolTurn> Turn(JsonArray history,JsonArray tools,bool edits,CancellationToken ct){
            if(tools.Count!=0||edits||!history.ToJsonString().Contains("Pricing.cs"))throw new IOException("Unexpected reviewer access");
            return Task.FromResult(new BasaltToolTurn("""{"verdict":"needs_review","findings":"Add a boundary test."}""",[]));
        }
    }
    internal static async Task Run(string area,string dll,Action<string> log,CancellationToken ct){
        void Check(bool ok,string s){if(!ok)throw new IOException("Inspector: "+s);}
        string prompt=CopyStages.Draft("Update Cart.cs\nChange Pricing.cs");
        var stages=CopyStages.Parse(prompt);
        Check(DailyProject.WantsCopyEdit(prompt,null)&&stages.Length==2&&CopyStages.Instruction(prompt,stages,1,"prior").Contains("Active stage 2 of 2"),"staged prompts");
        var sample=new ChatMessage{VerifiedFiles=[new VerifiedFile("Pricing.cs","modified","-before +after")]};
        var verdict=await CopyStages.Review(new ReviewSession(),"Check a change",sample,ct);
        Check(verdict.Verdict=="needs_review","review");
        Check(!CopyTests.Output(area,Environment.ProcessPath!),"outside launch");
        log("PASS two-stage draft, tool-free independent review with scripted model, external launch blocked");
        var inventory=await ManagedLens.Read(dll,0,ct);
        Check(inventory.Members.Any(x=>x.Name.Contains("Score.Get")),"method missing "+inventory.Error);
        var method=inventory.Members.First(x=>x.Name.Contains("Score.Get"));
        var result=await ManagedLens.Read(dll,method.Token,ct);
        Check(result.Code.Contains("Get(")&&result.Code.Contains("return"),"method decode "+result.Error);
        var part=ManagedLens.Reference(dll,method,result.Code,900);
        Check(part.Keep&&part.Bytes<=900&&part.Preview.Contains("return")&&part.Source==null,"bounded reference");
        log("PASS .NET worker recovered Score.Get from compiled library, preview as kept draft reference");
        var root=Directory.CreateDirectory(Path.Combine(area,"lookups")).FullName;
        var source="class Pricing {\n"+string.Concat(Enumerable.Repeat("// padding to simulate production source length\n",300))+"public string Discount(int x){return Format(x);}\nstring Format(int x)=>\"olive\";\n}\n";
        string target=Path.Combine(root,"Pricing.cs");
        File.WriteAllText(target,source);
        File.WriteAllText(Path.Combine(root,"Cart.cs"),"class Cart { string Label()=>new Pricing().Discount(12); }");
        File.WriteAllText(Path.Combine(root,"password.cs"),"class Hidden { int Discount()=>13; }");
        var first=new ProjectSearchIndex(root,area);first.Search("Discount",ct);
        var index=new ProjectSearchIndex(root,area);index.Search("Discount",ct);
        Check(index.ReusedFiles==2&&index.FileCount==2,"index hydration");
        var events=new List<string>();
        Task<string> Read(string name,string args)=>BasaltNativeTools.Execute(root,name,args,false,(_,_)=>throw new IOException("write"),ct,index,events.Add);
        var body=await Read("inspect_implementation","""{"path":".","query":"Pricing.Discount"}""");
        Check(body.Contains("Pricing.cs:302")&&body.Contains("Calls: Format")&&body.Contains("Cart.cs:1 in Label")&&!body.Contains("Hidden"),"implementation + reference: "+body);
        var wide=await Read("read_file_range","""{"path":"Pricing.cs","start_line":1,"end_line":600}""");
        Check(wide.Contains("Next start_line 101")&&!wide.Contains("101: ")&&events.Count==1,"numeric paging or reuse");
        Check((await Read("read_file","""{"path":"Pricing.cs"}""")).Contains("Discount@302"),"method outline");
        var prior=new ChatMessage{ProjectReadNames=["Pricing.cs"],ReadPositions=new(){["Pricing.cs"]=302}};
        Check(index.Resume([prior]).Contains("302: public string Discount"),"position memory");
        File.WriteAllText(target,source.Replace("olive","lemon"));File.SetLastWriteTimeUtc(target,DateTime.UtcNow.AddSeconds(-30));
        Check(index.Cached(target)==null&&!index.Resume([prior]).Contains("olive"),"stale hint");
        Check((await Read("read_file_range","""{"path":"Pricing.cs","start_line":"303","end_line":"303"}""")).Contains("lemon"),"refresh");
        index.Search("Discount",ct);Check(index.ReusedFiles==1,"changed entry refresh");
        log("PASS cached range, oversized page, source outline, cross-session reuse, stale invalidation, recent code, C# method and caller, sensitive exclusion");
        int passes=0;var meter=new ProjectRunMonitor();
        var reply=await BasaltNativeTools.Run(root,"Look up Discount",false,16384,(m,t,c)=>{
            passes++;
            if(passes==1)return Task.FromResult(new BasaltToolTurn("",[new JsonObject{["id"]="a",["type"]="function",["function"]=new JsonObject{["name"]="inspect_implementation",["arguments"]="""{"path":".","query":"Discount"}"""}}]));
            if(passes<=3)throw new BasaltNativeTools.IncompleteTurn("Invalid read");
            Check(t.Count==0&&m.ToJsonString().Contains("Format"),"lost earlier evidence");
            return Task.FromResult(new BasaltToolTurn("partial response",[]));
        },(_,_)=>throw new IOException("write"),events.Add,ct,meter,index);
        Check(index.Resume([new ChatMessage{ProjectReadNames=meter.RecentReads,ReadPositions=meter.Positions}]).Contains("302: public string Discount"),"method position handoff");
        Check(passes==4&&reply.StartsWith("Partial answer"),"failed retry");
        var follow=new ProjectSearchIndex(root,area);
        var guide=DailyProject.Guide(root,area,new SavedProject{Folder=root,Corrections="Compute in integer cents."},"Discount",false,ct,follow);
        Check(guide.Contains("integer cents")&&follow.ReusedFiles==2,"correction or updated index");
        var incomplete=new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""data: {"choices":[{"delta":{"content":"ignored"},"finish_reason":"stop"}]}"""+Environment.NewLine));
        bool stopped=false;
        try{await StreamReading.Read(incomplete,null,ct);}catch(BasaltNativeTools.IncompleteTurn){stopped=true;}
        Check(stopped,"truncated stream");
        var rate=new RateSummary();rate.Include(new(10,20,false,true));rate.Include(new(40,40,false,true));rate.Include(new(998,1,true,false));
        Check(rate.Average==20&&rate.Highest==40&&rate.Calls==2,"weighted throughput");
        log("PASS invalid read recovery from prior evidence, weighted average and highest completed call");
    }
}