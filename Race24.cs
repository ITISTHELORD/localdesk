using System.Diagnostics;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class Race24
{
 internal static async Task Run(string root,string mode){
    if(mode is not ("qwen" or "ora" or "stq" or "ora-fast" or "stq-fast" or "pi"))throw new ArgumentException();
    Directory.CreateDirectory(root);
    var watch=Stopwatch.StartNew();
    void Log(string s)=>File.AppendAllText(Path.Combine(root,"live.log"),$"{watch.Elapsed.TotalSeconds:F2}s {s}\n");
    Log("START "+mode);
    using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(14));
    var ct=limit.Token;
    var c=new Conversation{QwenProject=true,GlimmerProject=mode!="qwen",OraProject=mode.StartsWith("ora"),DFlash24=mode.EndsWith("-fast"),Mode="agent",WaitForGpu24=false};
    int passed=0;
    try{
        using var e=await ProjectEngine.Start(c,ct,Log);
        var stats=new RateSummary();
        e.Meter=s=>{stats.Include(s);if(s.Finished)Log(stats.Format(s)+" "+s.Tokens+" generated");};
        var warm=watch.Elapsed.TotalSeconds;
        Log("READY");
        async Task Test(string name,Func<CancellationToken,Task<bool>> test,int budget=135){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(budget));
            var start=watch.Elapsed.TotalSeconds;
            bool ok=false;
            try{ok=await test(timeout.Token);}
            catch(Exception err) when(!ct.IsCancellationRequested){Log("ERROR "+name+" "+err.Message);}
            ct.ThrowIfCancellationRequested();
            if(ok)passed++;
            Log($"{(ok?"PASS":"FAIL")} {name} time={watch.Elapsed.TotalSeconds-start:F1}s");
        }
        async Task<string> Ask(JsonArray messages,CancellationToken cancel){
            var ans=await e.Turn(messages,new(),false,cancel);
            Log("ANSWER "+ans.Text[..Math.Min(ans.Text.Length,120)].Replace("\n"," "));
            return ans.Text.Trim();
        }
        JsonArray Prompt(string q)=>new(new JsonObject{["role"]="system",["content"]="You are a precise programming assistant. Follow the answer format."},new JsonObject{["role"]="user",["content"]=q});
        await Test("boundary",async t=>{
            var s=await Ask(Prompt("C# integer fee(int n) returns n <= 2000 ? 0 : 7 + ((n - 2001) / 250) * 3. Evaluate for n = 2000,2001,2250,2251,3000. Answer only the five integers separated by commas."),t);
            return s.Replace(" ","")=="0,7,7,10,16";
        });
        await Test("state",async t=>{
            var h=Prompt("Start with 2 red and 3 blue. Double red then transfer one blue to red. Reply only red,blue as digits separated by a comma.");
            var s=await Ask(h,t);
            h.Add(new JsonObject{["role"]="assistant",["content"]=s});h.Add(new JsonObject{["role"]="user",["content"]="Now swap the counts and triple the blue count. Same format."});
            string next=await Ask(h,t);
            return s.Replace(" ","")=="5,2"&&next.Replace(" ","")=="2,15";
        });
        await Test("code trace",async t=>{
            var s=await Ask(Prompt("For each key accept an event if its time is at least 4 after the previous ACCEPTED time of that key or it has no accepted event yet. Input in order A0,B1,A2,B3,A4,A6,B6,B8,A9. Output one string of nine digits, 1 for accept and 0 for reject, nothing else."),t);
            return s=="110010101";
        });
        var source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;
        var state=Directory.CreateDirectory(Path.Combine(root,"state")).FullName;
        c.Project=source;
        var dest=Path.Combine(source,"tiers.rs");
        var reference=Path.Combine(source,"Rules.cs");
        const string src="public static class Rules { public static string Tier(int count) => count >= 13 ? \"River47\" : \"Basic\"; }\n";
        const string old="pub fn tier(count: i32) -> &'static str {\n    if count >= 98 { \"Old\" } else { \"Basic\" }\n}\n";
        File.WriteAllText(reference,src);File.WriteAllText(dest,old);
        var work=WorkingCopy.Create(c,state,ct);
        var index=new ProjectSearchIndex(work.Project,state);
        var guard=new WorkingCopy(work,state);
        var meter=new ProjectRunMonitor();
        await Test("C# to Rust edit",async t=>{
            const string goal="Read Rules.cs and tiers.rs. Port the C# Tier rule into the existing Rust tier function using the editor tool. Change only the two incorrect literals in tiers.rs, leaving all other bytes unchanged. No other changes. Verify and report the new threshold and label.";
            var request=new ChatMessage{Text=goal};
            var reply=new ChatMessage{Role="assistant",ProjectUsed=work.Project,Work=new WorkRecord{Chat=work.Id,Goal=goal}};
            work.Messages.Add(request);work.Messages.Add(reply);
            var point=new CopyCheckpoint(state,work,reply);
            Task<BasaltToolTurn> Query(JsonArray h,JsonArray tools,CancellationToken token)=>e.Turn(h,tools,true,token);
            var answer=mode=="pi"?await PiProject.Run(work.Project,goal,true,16384,Query,guard.Allow,Log,t,meter,index,true,point:point)
                :await BasaltNativeTools.Run(work.Project,goal,true,16384,Query,guard.Allow,Log,t,meter,index,true,point:point);
            string expected=old.Replace("98","13").Replace("\"Old\"","\"River47\"");
            var output=File.ReadAllText(Path.Combine(work.Project,"tiers.rs"));
            var exact=output==expected;
            var protectedFiles=File.ReadAllText(reference)==src&&File.ReadAllText(dest)==old&&File.ReadAllText(Path.Combine(work.Project,"Rules.cs"))==src;
            Log($"Verified exact={exact} protected={protectedFiles} edits={guard.EditCount} tools={meter.Calls}");
            return protectedFiles&&exact&&guard.HasChanges&&answer.Contains("13")&&answer.Contains("River47");
        },300);
        Log($"TOTAL {mode} score={passed}/4 load={warm:F1}s tasks={watch.Elapsed.TotalSeconds-warm:F1}s calls={stats.Calls} average={stats.Average:F2} tokens/s");
    }catch(Exception err){Log("STOP "+err.Message);throw;}
 }
}