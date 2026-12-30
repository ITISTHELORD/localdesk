using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
internal static class ZipChecks
{
    internal static string Fixture(string root,string value){
        string path=Path.Combine(root,"Widget.zip");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string name,string text){
            var e=zip.CreateEntry(name);
            using var w=new StreamWriter(e.Open(),new UTF8Encoding(false));w.Write(text);
        }
        Add("Widget/src/label.rs","pub fn label() -> &'static str { \""+value+"\" }\n");
        Add("Widget/README.md","A tiny widget. The label is defined by the label function.\n");
        Add("Widget/docs/example.txt",string.Concat(Enumerable.Range(1,2100).Select(n=>"Widget example line "+n+" and more notes\n")));
        Add("Widget/bin/icon.exe","SKIP_ME");
        Add("../outside.txt","SKIP_ME");Add("D:/wrong.cs","SKIP_ME");
        Add("Widget/.env","SKIP_ME");Add("Widget/.git/hidden.cs","SKIP_ME");
        Add("Widget/docs/Duplicate.txt","SKIP_ME");Add("Widget/docs/duplicate.TXT","SKIP_ME");
        Add("Widget/key.secret.txt","SKIP_ME");
        var link=zip.CreateEntry("Widget/link.cs");link.ExternalAttributes=unchecked((int)0xA1FF0000);
        using var s=link.Open();s.Write("SKIP_ME"u8);return path;
    }
    internal static string Fixture7z(string root,string value){
        string path=Path.Combine(root,"Widget.7Z");
        string dir=Directory.CreateDirectory(Path.Combine(root,"Widget","src")).FullName;
        File.WriteAllText(Path.Combine(dir,"label.rs"),"pub fn label() -> &'static str { \""+value+"\" }\n");
        File.WriteAllText(Path.Combine(dir,"notes.md"),"A sample with a local preview only.\n");
        File.WriteAllText(Path.Combine(dir,".env"),"SKIP_ME");
        File.WriteAllText(Path.Combine(dir,"key.secret.txt"),"SKIP_ME");
        File.WriteAllText(Path.Combine(dir,"widget.exe"),"SKIP_ME");
        var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"tar.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,ArgumentList={"-cf",path,"--format","7zip","Widget"}};
        using var tar=System.Diagnostics.Process.Start(start)!;
        if(!tar.WaitForExit(15000)||tar.ExitCode!=0)throw new IOException("Fixture creation failed.");
        return path;
    }
    static void Check(bool condition,string error){if(!condition)throw new IOException(error);}
    internal static async Task Run(string root){
        string dir=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(root,"zip-result.txt");
        void Log(string value)=>File.AppendAllText(file,value+"\n");
        using var limit=new CancellationTokenSource(150000);var ct=limit.Token;
        try{
            FocusChecks.Run();Log("PASS source hints, measured input, trimming, budgets and timing");
            string zip=Fixture(dir,"ALPINE_919");var archive=new QwenZip(zip,ct);
            Check(archive.Entries.Length==3,"Unexpected entry count "+archive.Entries.Length);
            var choices=archive.Suggest("label",3);Check(choices[0].Name.EndsWith("label.rs"),"Wrong filename rank");
            var texts=archive.Read(choices,ct);
            var excerpt=archive.Preview(texts,"What is the label?",6600);
            Check(excerpt.Preview.Contains("ALPINE_919")&&excerpt.Preview.Contains("partial")&&!excerpt.Preview.Contains("SKIP_ME")&&!excerpt.Preview.Contains(dir),"ZIP preview failed");
            var single=archive.Preview([texts.Single(x=>x.Name.EndsWith("example.txt"))],"",2000,1950,5);
            Check(single.Preview.Contains("line 1952 ")&&!single.Preview.Contains("line 1955 "),"Line range failed");
            var payload=QwenExcerptReader.Request("Which label?",[excerpt],true,49152);
            Check(payload.Contains("ALPINE_919")&&!payload.Contains("SKIP_ME"),"Send payload failed");
            var autoZip=QwenSource.Attach(zip,true);
            Check(autoZip.Keep&&autoZip.Preview==""&&autoZip.Source!=null,"Drop did not defer ZIP reading");
            var label=autoZip.Source!.Search("Where is label defined?",49152,ct)(1200);
            Check(label.Preview.Contains("ALPINE_919")&&!label.Preview.Contains("SKIP_ME")&&!label.Preview.Contains(dir),"ZIP automatic selection failed");
            File.Move(zip,zip+".moved");
            Check(excerpt.Preview.Contains("ALPINE_919")&&Directory.GetFileSystemEntries(dir).Length==1,"ZIP snapshot or no-extraction invariant failed");
            bool refused=false;try{archive.Read(choices,ct);}catch(IOException){refused=true;}Check(refused,"Stale ZIP accepted");
            File.WriteAllText(zip,"Not an archive");refused=false;try{new QwenZip(zip,ct);}catch(IOException){refused=true;}Check(refused,"Invalid ZIP accepted");
            Log("PASS source selection, exclusions, clipping, ranges, snapshot, paths, moved and invalid archives");
            string seven=Fixture7z(dir,"ALPINE_828");
            int before=Directory.GetFileSystemEntries(dir).Length;
            var other=new QwenZip(seven,ct);
            Check(QwenZip.Supports(seven)&&other.Entries.Length==2&&other.Skipped==3,"Unexpected 7-Zip listing");
            var ordered=other.Entries.Reverse().ToArray();
            var docs=other.Read(ordered,ct);
            var sample=other.Preview(docs,"label",5000);
            Check(docs[0].Name==ordered[0].Name&&sample.Preview.Contains("ALPINE_828")&&!sample.Preview.Contains("SKIP_ME"),"7-Zip read failed");
            Check(!other.Preview(other.Read([ordered[0]],ct),"",5000).Preview.Contains("ALPINE_828"),"Unselected text included");
            Check(Directory.GetFileSystemEntries(dir).Length==before,"7-Zip wrote an extracted file");
            var auto7=QwenSource.Attach(seven,true);
            var first7=auto7.Source!.Search("label",49152,ct)(1150);
            var next7=auto7.Source!.Search("sample",49152,ct)(1150);
            Check(first7.Preview.Contains("ALPINE_828")&&!first7.Preview.Contains("SKIP_ME")&&next7.Preview.Contains("local preview")&&!next7.Preview.Contains("ALPINE_828"),"Search did not follow question");
            var many=Path.Combine(dir,"many.zip");
            using(var z=ZipFile.Open(many,ZipArchiveMode.Create)){
                for(int i=0;i<3208;i++){
                    using var writer=new StreamWriter(z.CreateEntry($"Example/src/part{i:D4}.cs").Open());
                    writer.WriteLine(i==3155?"string OrchardBeacon = \"AZALEA_88\";":"// regular file "+i);
                }
            }
            var ranked=QwenSource.Attach(many,true).Source!.Search("What is OrchardBeacon?",49152,ct)(1300);
            Check(ranked.Preview.Contains("part3155.cs")&&ranked.Preview.Contains("AZALEA_88"),"Missed content in a large archive");
            var wide=other.Preview([new QwenZip.Text("data.json",[new string('a',4000),new string('b',20000)+"longlinehit: 8913"],false)],"longlinehit",950);
            Check(wide.Preview.Contains("8913")&&wide.Preview.Contains("clipped"),"Missed a match in a wide row");
            var plain=Path.Combine(dir,"note.txt");
            File.WriteAllText(plain,new string('x',38000)+"\n\nVioletOrchid points to the BLUE_RING\n\n"+new string('y',14000));
            var autoText=QwenSource.Attach(plain,true);
            var small=autoText.Source!.Search("Find VioletOrchid",49152,ct)(1400);
            Check(small.Preview.Contains("BLUE_RING")&&small.Bytes<=1400&&!small.Preview.Contains(dir),"Long plain file did not fit");
            bool invalid=false;try{QwenExcerptReader.Request("Which?",[auto7],true);}catch(IOException){invalid=true;}
            Check(invalid,"Unprepared source handed to model");
            File.AppendAllText(plain,"changed");
            invalid=false;try{autoText.Source.Search("label",49152,ct);}catch(IOException){invalid=true;}
            Check(invalid,"Changed draft source accepted");
            Log("PASS delayed reads, 3,208 entries, question-specific search, long text and changed file rejection");
            await DailyChecks.Verify(dir,seven,plain,ct,Log);
            await CopyRepairChecks.Run(Path.Combine(dir,"repair"),Log,ct);
            File.Move(seven,seven+".moved");
            refused=false;try{other.Read(ordered,ct);}catch(IOException){refused=true;}Check(refused,"Stale 7-Zip accepted");
            File.WriteAllText(seven,"Bad archive");
            refused=false;try{new QwenZip(seven,ct);}catch(IOException){refused=true;}Check(refused,"Invalid 7-Zip accepted");
            File.WriteAllBytes(seven,File.ReadAllBytes(seven+".moved")[..33]);
            refused=false;try{new QwenZip(seven,ct);}catch(IOException){refused=true;}Check(refused,"Truncated 7-Zip accepted");
            Log("PASS 7-Zip listing, exclusions, ordered and single selection, no extraction, moved and damaged archives");
            var chat=new Conversation{Project=dir,Mode="agent"};
            chat.Messages.Add(new ChatMessage{Role="user",Text="Inspect widget behaviour."});
            chat.Messages.Add(new ChatMessage{Role="assistant",ProjectUsed=dir,Text="Partial"});
            var next=new ChatMessage{Role="user",Text="Can you continue from where this left off?"};chat.Messages.Add(next);
            Check(ProjectContext.Goal(chat,next,dir).Contains("Inspect widget"),"Follow-up lost task");
            refused=false;try{ProjectContext.Goal(chat,next,Path.Combine(dir,"other"));}catch(IOException){refused=true;}Check(refused,"Cross-root reuse");
            Log("PASS same-project continuation and unrelated folder isolation");
            chat.Messages.Remove(next);
            chat.Messages[^1].Successful=true;
            chat.Messages[^1].Text="The old widget is Cedar.\n~~~\nPRIVATE_SOURCE_BODY\n~~~\nThe new one is Iris.";
            chat.Messages[^1].ProjectReferenceNames=["sample.zip"];
            chat.Messages[^1].ProjectReadNames=["src/chart.rs"];
            chat.Messages.Add(new(){Text="Which version should I use?"});
            chat.Messages.Add(new(){Role="assistant",ProjectUsed=dir,PauseReason="test failure",Text="NOT_A_FACT"});
            next=new ChatMessage{Text="Ok can you explain it now?"};
            Check(ProjectContext.SearchQuery(chat,next.Text).Contains("chart.rs"),"Missing attachment topic");
            chat.Messages.Add(next);
            string follow=ProjectContext.Goal(chat,next,dir);
            Check(follow.Contains("Cedar")&&follow.Contains("Iris")&&follow.Contains("sample.zip")&&follow.Contains("src/chart.rs")&&follow.Contains("Inspect widget")
                &&!follow.Contains("PRIVATE_SOURCE_BODY")&&!follow.Contains("NOT_A_FACT")&&follow.EndsWith(next.Text),"Follow-up context failed");
            Check(ProjectContext.Goal(chat,next,Path.Combine(dir,"other"))==next.Text,"Cross-root memory");
            chat.Messages.Remove(next);
            for(int i=0;i<30;i++){
                chat.Messages.Add(new(){Text="Topic "+i+" "+new string('x',1000)});
                chat.Messages.Add(new(){Role="assistant",ProjectUsed=dir,Successful=true,Text="Review "+i+" "+string.Concat(Enumerable.Repeat("Long text. ",500))});
            }
            var bounded=ProjectContext.Recent(chat,chat.Messages.Count,dir);
            Check(bounded.Count<=7&&bounded.Text.Length<=ProjectContext.Budget&&bounded.Text.Contains("Review 29"),"History exceeded budget or lost latest answer");
            chat.Messages[^1].ProjectUsed=Path.Combine(dir,"other");
            Check(ProjectContext.Recent(chat,chat.Messages.Count,dir).Count==0,"History crossed project boundary");
            Log("PASS natural follow-ups, prior answers, failure filtering, root boundary, attachment search and bounded history");
            File.WriteAllText(Path.Combine(dir,"sample.cs"),string.Concat(Enumerable.Repeat("public class Example { public int value; }\n",550)));
            File.WriteAllText(Path.Combine(dir,"test.cs"),"SECOND_FILE");
            BasaltToolTurn Read(string name)=>new("",[new JsonObject{["id"]="read_0",["type"]="function",["function"]=new JsonObject{["name"]="read_file",["arguments"]=JsonSerializer.Serialize(new{path=name})}}]);
            int turns=0;var meter=new ProjectRunMonitor();
            var response=await BasaltNativeTools.Run(dir,"Inspect these files.",false,16384,(m,t,c)=>{
                turns++;
                if(turns==2)Check(m.Last()!["content"]!.ToString().Contains("read_file_range"),"Large read lacks next line guidance");
                if(turns==3)Check(m.Last()!["content"]!.ToString().Contains("identical read"),"Duplicate read not guided");
                if(turns==4)Check(m.Last()!["content"]!.ToString().Contains("SECOND_FILE"),"Different read with reused ID lost");
                return Task.FromResult(turns<3?Read("sample.cs"):turns==3?Read("test.cs"):new BasaltToolTurn("Done",[]));
            },(_,_)=>Task.FromResult(false),_=>{},ct,meter);
            Check(response=="Done"&&meter.Calls==2,"Read count mismatch");
            refused=false;
            try{await BasaltNativeTools.Run(dir,"Read sample.",false,16384,(m,t,c)=>Task.FromResult(Read("test.cs")),(_,_)=>Task.FromResult(false),_=>{},ct);}
            catch(IOException e){refused=e.Message.Contains("kept asking");}
            Check(refused,"Infinite read retries");
            var loop=new ProjectRunMonitor();int finals=0;
            var partial=await BasaltNativeTools.Run(dir,"Read sample.",false,16384,(m,t,c)=>{
                if(t.Count>0)return Task.FromResult(Read("test.cs"));
                finals++;
                Check(m.Count==2&&m[^1]!["content"]!.ToString().Contains("SECOND_FILE"),"Missing evidence for repeated read");
                return Task.FromResult(new BasaltToolTurn("SECOND_FILE",[]));
            },(_,_)=>throw new IOException("Unexpected edit"),_=>{},ct,loop);
            Check(loop.Calls==1&&finals==1&&partial.Contains("Partial answer")&&partial.Contains("SECOND_FILE"),"Loop fallback failed");
            Log("PASS duplicate read recovered with a single tool-free answer");
            string retryFile=Path.Combine(dir,"retry-copy.rs");
            File.WriteAllText(retryFile,"fn value() -> u32 { 22 }");
            int retryTurns=0,permits=0;
            var recoveryMeter=new ProjectRunMonitor();
            var recovery=await BasaltNativeTools.Run(dir,"Change value() from 22 to 24",true,16384,(m,t,c)=>{
                retryTurns++;
                if(retryTurns==1)return Task.FromResult(Read("retry-copy.rs"));
                if(retryTurns==2)return Task.FromResult(Read("./retry-copy.rs"));
                if(retryTurns==3){
                    Check(t.Count==3&&t.All(x=>x!["function"]!["name"]!.ToString() is "editor" or "write_to_file" or "read_file_range")&&
                        m[^1]!["content"]!.ToString().Contains("Inspection repeated")&&m.ToJsonString().Contains("22"),
                        "A spelling variant replayed a read or lost its evidence");
                    var change=Read("retry-copy.rs");
                    change.Calls[0]["id"]="edit24";
                    change.Calls[0]["function"]!["name"]="editor";
                    change.Calls[0]["function"]!["arguments"]=JsonSerializer.Serialize(new{path="retry-copy.rs",old_text="22",new_text="24"});
                    return Task.FromResult(change);
                }
                Check(m[^1]!["content"]!.ToString().Contains("Verified saved bytes"),"No independent disk confirmation");
                return Task.FromResult(new BasaltToolTurn("recovered",[]));
            },(_,_)=>{permits++;return Task.FromResult(true);},_=>{},ct,recoveryMeter,coachEdit:true);
            Check(recovery=="recovered"&&permits==1&&retryTurns==4&&recoveryMeter.Calls==2&&
                File.ReadAllText(retryFile)=="fn value() -> u32 { 24 }","Unverified recovery or duplicate dispatch");
            Log("PASS repeated inspection in a copy → focused tool change, one approved edit and exact readback");
            int scans=0;
            var scanMeter=new ProjectRunMonitor();
            await BasaltNativeTools.Run(dir,"Check retry-copy.rs",true,16384,(m,t,c)=>{
                if(++scans<=2){
                    var list=Read(scans==1?".":"./");
                    list.Calls[0]["function"]!["name"]="list_files";
                    return Task.FromResult(list);
                }
                if(scans==3){
                    Check(t.Count>0&&t.All(x=>x!["function"]!["name"]!.ToString() is "read_file" or "read_file_range" or "find_in_file"),
                        "A repeated directory scan retained write or list tools");
                    return Task.FromResult(Read("retry-copy.rs"));
                }
                Check(m[^1]!["content"]!.ToString().Contains("24"),"Focused navigation lost source");
                return Task.FromResult(new BasaltToolTurn("Already implemented. No changes needed.",[]));
            },(_,_)=>throw new IOException("Unexpected write"),_=>{},ct,scanMeter,coachEdit:true);
            Check(scans==4&&scanMeter.Calls==2,"Directory scan loop");
            Log("PASS repeated directory listings switch to scoped read-only source navigation");
            JsonNode Reply(string reason,params JsonObject[] items)=>new JsonObject{["choices"]=new JsonArray(
                new JsonObject{["finish_reason"]=reason,["message"]=new JsonObject{["tool_calls"]=new JsonArray(items.Select(i=>i.DeepClone()).ToArray())}})};
            var one=Read("sample.cs").Calls[0];var two=Read("test.cs").Calls[0];
            var batch=BasaltNativeTools.Parse(Reply("tool_calls",one,two),false);
            int calls=0;var seen=new ProjectRunMonitor();
            var checkedResult=await BasaltNativeTools.Run(dir,"Check both files.",false,16384,(m,t,c)=>{
                calls++;
                if(calls==1)return Task.FromResult(batch);
                var ids=m[^3]!["tool_calls"]!.AsArray().Select(i=>i!["id"]!.ToString()).ToArray();
                Check(ids.Length==2&&ids[0]!=ids[1]&&ids[0]==m[^2]!["tool_call_id"]!.ToString()&&ids[1]==m[^1]!["tool_call_id"]!.ToString(),"Unpaired tool output");
                Check(m[^1]!["content"]!.ToString().Contains("SECOND_FILE"),"Second read lost");
                if(calls==2)return Task.FromResult(BasaltNativeTools.Parse(Reply("length",one),false));
                Check(calls==3&&m[0]!["content"]!.ToString().Contains("last response"),"Missing corrective request");
                return Task.FromResult(new BasaltToolTurn("Both",[]));
            },(_,_)=>throw new IOException("Unexpected edit"),_=>{},ct,seen);
            Check(checkedResult=="Both"&&seen.Calls==2&&calls==3,"Incorrect tool batch or replay");
            int attempts=0;
            try{
                await BasaltNativeTools.Run(dir,"Inspect again",false,16384,(m,t,c)=>{
                    attempts++;
                    return Task.FromResult(BasaltNativeTools.Parse(Reply("tool_calls"),false));
                },(_,_)=>Task.FromResult(false),_=>{},ct);
                throw new Exception("Incomplete responses treated as complete");
            }catch(BasaltNativeTools.IncompleteTurn){Check(attempts==2,"Read format retry did not stop");}
            var mixed=(JsonObject)two.DeepClone();
            mixed["function"]!["name"]="editor";
            mixed["function"]!["arguments"]=JsonSerializer.Serialize(new{path="test.cs",old_text="SECOND_FILE",new_text="changed"});
            bool mixedRejected=false;
            try{BasaltNativeTools.Parse(Reply("tool_calls",one,mixed),true);}catch(IOException){mixedRejected=true;}
            Check(mixedRejected,"Mixed tools accepted");
            var malformed=(JsonObject)two.DeepClone();malformed["function"]!["arguments"]="{";
            bool bad=false;try{BasaltNativeTools.Parse(Reply("tool_calls",one,malformed),false);}catch(BasaltNativeTools.IncompleteTurn){bad=true;}
            Check(bad,"Malformed read accepted");
            int blocked=0;attempts=0;
            try{
                await BasaltNativeTools.Run(dir,"Edit test.cs",true,16384,(m,t,c)=>{
                    attempts++;
                    return Task.FromResult(BasaltNativeTools.Parse(Reply("length",mixed),true));
                },(_,_)=>{blocked++;return Task.FromResult(true);},_=>{},ct);
            }catch(BasaltNativeTools.IncompleteTurn){}
            Check(attempts==1&&blocked==0&&File.ReadAllText(Path.Combine(dir,"test.cs"))=="SECOND_FILE","Retried incomplete write");
            Log("PASS multiple reads, paired IDs, one read retry, malformed messages, no partial or repeated edits");
            var manyReads=new List<JsonObject>();
            for(int i=0;i<6;i++){
                string path=$"part{i}.rs";
                File.WriteAllText(Path.Combine(dir,path),"// Value "+i+"\n"+new string('a',8700));
                manyReads.Add(Read(path).Calls[0]);
            }
            int passes=0;
            await BasaltNativeTools.Run(dir,"Inspect six parts.",false,16384,(m,t,c)=>{
                if(++passes==1)return Task.FromResult(BasaltNativeTools.Parse(Reply("tool_calls",manyReads.ToArray()),false));
                Check(m.Count==9&&m.ToJsonString().Length+t.ToJsonString().Length<28672&&m[^1]!["content"]!.ToString().Contains("Value 5"),"Tool history overflow or pairing loss");
                return Task.FromResult(new BasaltToolTurn("Done",[]));
            },(_,_)=>Task.FromResult(false),_=>{},ct);
            Log("PASS six long reads within context");
            await CheckCapacity(dir,ct);
            Log("PASS HTTP 500 capacity classification, redacted errors, bounded read-only fallback and no tool replay");
            await BasaltNativeTools.Check(dir,ct);
            Log("PASS large file, repeated read, reused ID, retry cap and edit approval controls");
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
    sealed class CapacityStub(string reason):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError){
                Content=new StringContent(JsonSerializer.Serialize(new{error=new{type="server_error",message=reason}}))
            });
    }
    static async Task CheckCapacity(string dir,CancellationToken ct){
        async Task<IOException> Failure(string error){
            using var client=new HttpClient(new CapacityStub(error)){BaseAddress=new Uri("http://127.0.0.1:1234")};
            client.DefaultRequestHeaders.Authorization=new("Bearer","fixture");
            try{await QwenProjectSession.Query(client,[],BasaltNativeTools.Tools(false),false,ct);}
            catch(IOException e){return e;}
            throw new Exception("Error response was accepted");
        }
        var known=await Failure("the KV pool has no room for this prompt (the KV pool has no room and no running slot to preempt)");
        var unknown=await Failure("other engine error PRIVATE_TEXT");
        Check(known is QwenProjectSession.CapacityError&&unknown is not QwenProjectSession.CapacityError&&!unknown.Message.Contains("PRIVATE_TEXT"),"Bad capacity classification");
        var read=new BasaltToolTurn("",[new JsonObject{["id"]="r1",["type"]="function",["function"]=new JsonObject{["name"]="read_file",["arguments"]=JsonSerializer.Serialize(new{path="test.cs"})}}]);
        int calls=0;
        var meter=new ProjectRunMonitor();
        var result=await BasaltNativeTools.Run(dir,"Check test.cs",false,16384,(m,t,c)=>{
            if(++calls==1)return Task.FromResult(read);
            if(calls==2)throw known;
            var payload=QwenProjectSession.Payload(m,t);
            Check(calls==3&&t.Count==0&&m.Count==2&&!payload.ContainsKey("tools")&&!payload.ContainsKey("tool_choice")&&m.Last()!["content"]!.ToString().Contains("SECOND_FILE"),"Fallback lost evidence or retained tools");
            return Task.FromResult(new BasaltToolTurn("checked",[]));
        },(_,_)=>throw new Exception("Write in fallback"),_=>{},ct,meter);
        Check(calls==3&&meter.Calls==1&&result.StartsWith("Partial answer")&&result.EndsWith("checked"),"Read replay");
        calls=0;
        try{
            await BasaltNativeTools.Run(dir,"Edit test.cs",true,16384,(m,t,c)=>{
                if(++calls==1)return Task.FromResult(read);
                throw known;
            },(_,_)=>throw new Exception("Edits repeated"),_=>{},ct);
            throw new Exception("Editing run swallowed capacity error");
        }catch(QwenProjectSession.CapacityError){Check(calls==2,"Automatic edit retry");}
    }
}

public sealed partial class MainWindow
{
    internal static MainWindow ZipLive(string directory,IClassicDesktopStyleApplicationLifetime app){
        var root=Directory.CreateDirectory(Path.Combine(directory,Guid.NewGuid().ToString("N"))).FullName;
        var data=new ChatStore(root);
        new DeskSettings{WorkingFolder=root,StartInAgent=false,RunNotifications=false,DefaultEffortMode="Manual",AutoRouteNewChats=false,AutomaticModelHandoff=false}.Save(root);
        var w=new MainWindow(true,new OllamaClient(),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        var report=Path.Combine(directory,"zip-live.txt");
        void Log(string text)=>File.AppendAllText(report,DateTime.Now.ToString("HH:mm:ss")+" "+text+"\n");
        w.Opened+=async(_,_)=>
        {
            try{
                var id="ALPINE_"+Random.Shared.Next(10000,99999);
                var path=ZipChecks.Fixture7z(root,id);
                w.current.OutputTokens=512;
                Log("Loading Performance");
                await w.SelectQwen4(true,true);
                if(!w.Qwen4Fast)throw new IOException(w.status.Text);
                Log("Performance ready · "+w.nativeServer!.PerformanceGiB+" GiB cache");
                var second="GARDEN_"+Random.Shared.Next(10000,99999);
                var file=Path.Combine(root,"station.txt");
                File.WriteAllText(file,string.Concat(Enumerable.Repeat("Pressure remains within the test limits.\n",2500))+"The station code is "+second+".\n");
                await w.ImportPickedFiles([path,file]);
                await w.ImportPickedFiles([path]);
                if(w.qwenExcerpts.Count!=2||w.attachments.Children.Count!=2||w.qwenExcerpts.Any(e=>e.Source==null||e.Preview.Length!=0)||w.current.Messages.Count!=0||w.OwnedWindows.Count!=0)
                    throw new IOException("Direct attachment failed or opened an unexpected dialog. "+w.status.Text);
                Log("Two direct attachments before typing, no dialog, no messages and no duplicates.");
                w.input.Text="Read both attachments. What is the string returned by label in label.rs and what is the station code in station.txt? Reply with both exact values.";
                await w.Send();
                var response=w.current.Messages.LastOrDefault()?.Text??"";
                if(!response.Contains(id)||!response.Contains(second)||w.qwenExcerpts.Count!=2||w.attachments.Children.Count!=2)
                    throw new IOException("Two-file answer missing or attachment lost. "+w.status.Text+" "+response[..Math.Min(response.Length,240)]);
                File.Move(path,path+".moved");
                int turns=w.current.Messages.Count;w.input.Text="Inspect the attachment again.";
                await w.Send();
                if(w.current.Messages.Count!=turns||w.input.Text.Length==0||w.qwenExcerpts.Count!=2)throw new IOException("Incomplete follow-up sent or draft lost");
                Log("PASS real Performance reply used both attachments, retained files and preserved draft on missing source.");
                w.StopQwenSession();app.Shutdown(0);
            }catch(Exception e){Log("FAIL "+e);w.StopQwenSession();app.Shutdown(1);}
        };
        return w;
    }
}
