namespace LocalDesk;
internal static class ProjectModelCheck
{
    internal static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var fixture=Directory.CreateDirectory(Path.Combine(root,"sample-"+Guid.NewGuid().ToString("N"))).FullName;
        var report=Path.Combine(root,"test.log");
        void Log(string text)=>File.AppendAllText(report,DateTime.Now.ToString("HH:mm:ss")+" "+text+Environment.NewLine);
        if(Qwen4BasaltPreset.MemoryBlock(19754,13073,0,true,true)!=null ||
           Qwen4BasaltPreset.MemoryBlock(19754,13073,0,true)==null ||
           Qwen4BasaltPreset.MemoryBlock(13311,13073,0,true,true)==null ||
               Qwen4BasaltPreset.MemoryBlock(13312,12288,0,true,true)!=null ||
               Qwen4BasaltPreset.ProjectCacheGiB(14335)!=1 ||
               Qwen4BasaltPreset.ProjectCacheGiB(14336)!=2 ||
               Qwen4BasaltPreset.ProjectCacheGiB(16383)!=2 ||
               Qwen4BasaltPreset.ProjectCacheGiB(16384)!=4 ||
           Qwen4BasaltPreset.MemoryBlock(16384,12288,0,true,true)!=null ||
           Qwen4BasaltPreset.ProjectCacheGiB(18431)!=4 ||
           Qwen4BasaltPreset.ProjectCacheGiB(18432)!=6 ||
           Qwen4BasaltPreset.MemoryBlock(19754,12287,0,true,true)==null ||
           Qwen4BasaltPreset.MemoryBlock(19754,13073,25,true,true)==null ||
           Qwen4BasaltPreset.MemoryBlock(4095,13073,12,false,true)==null ||
           Qwen4BasaltPreset.MemoryBlock(19754,849,12,false,true)==null)
            throw new InvalidOperationException("Resource boundary check failed.");
        Log("Memory and load limits passed");
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var value=Guid.NewGuid().ToString("N")[..10];
        var file=Path.Combine(fixture,"sample.py");
        var contents="def label():\n    return '"+value+"'\n";
        File.WriteAllText(file,contents);
        try{
            var watch=System.Diagnostics.Stopwatch.StartNew();
            using var qwen=await QwenProjectSession.Start(limit.Token,Log);
            Log("Cold server ready "+watch.ElapsedMilliseconds+" ms");
            Log("Local model online");
            var sample=new Conversation{Project=fixture,Mode="agent",QwenProject=true};
            var calc=Path.Combine(fixture,"Score.cs");var config=Path.Combine(fixture,"settings.json");
            var source="public static class Score { public static int Bonus() => 3; }\n";
            File.WriteAllText(calc,source);File.WriteAllText(config,"{\"bonus\": 7}");
            var work=WorkingCopy.Create(sample,Path.Combine(root,"test-data"),limit.Token);
            var allowed=new WorkingCopy(work,Path.Combine(root,"test-data"));var meter=new ProjectRunMonitor();
            var job="Update Bonus() in Score.cs so the return value matches the number in settings.json. Keep the existing method signature and change the number only. Leave settings.json unchanged.";
            var done=await BasaltNativeTools.Run(work.Project,DailyProject.Guide(work.Project,root,null,job,true,limit.Token)+"\n"+job,true,QwenProjectSession.Context,(m,t,c)=>qwen.Turn(m,t,true,c),
                allowed.Allow,s=>Log("Work "+s),limit.Token,meter);
            var edits=BranchApply.Compare(work.Project,BranchApply.ReadOrigin(work.Project),limit.Token);
            var inspected=allowed.Inspect(limit.Token);
            if(edits.Count!=1||inspected.Checked!=1||inspected.Error.Length>0||File.ReadAllText(calc)!=source||
                File.ReadAllText(Path.Combine(work.Project,"Score.cs"))!=source.Replace("=> 3","=> 7")||File.ReadAllText(config)!="{\"bonus\": 7}")
                throw new IOException("Copy test failed. "+meter.Label+" "+inspected.Summary);
            Log("PASS real autonomous edit, number from second file, syntax, one diff, unchanged originals. "+meter.Label);
            // Seed a syntax mistake exclusively in the copy, then test diagnostic repair.
            string copyPath=Path.Combine(work.Project,"Score.cs");
            File.WriteAllText(copyPath,File.ReadAllText(copyPath).Replace("=> 7;","=> 7"));
            var fault=allowed.Inspect(limit.Token);
            if(fault.Error.Length==0)throw new IOException("Missing syntax error");
            string repair=WorkingCopy.RepairRequest(fault);
            await BasaltNativeTools.Run(work.Project,repair,true,QwenProjectSession.Context,(m,t,c)=>qwen.Turn(m,t,true,c),
                allowed.Allow,s=>Log("Repair "+s),limit.Token,new ProjectRunMonitor());
            bool repaired=allowed.Inspect(limit.Token).Error.Length==0&&File.ReadAllText(copyPath)==source.Replace("=> 3","=> 7")&&File.ReadAllText(calc)==source;
            Log(repaired?"PASS real syntax repair on copy with unchanged original.":"No verified repair.");
            var monitor=new ProjectRunMonitor();
            var answer=await BasaltNativeTools.Run(fixture,
                "Use the read_file tool to read sample.py. What exact string does label() return? Reply with that value only.",
                false,QwenProjectSession.Context,(m,t,c)=>qwen.Turn(m,t,false,c),
                (_,_)=>Task.FromResult(false),s=>Log("Tool "+s),limit.Token,monitor);
            if(!answer.Contains(value,StringComparison.Ordinal)||monitor.Calls<1||File.ReadAllText(file)!=contents)
                throw new IOException("Model did not verify the sample value with a tool.");
            Log("PASS real Qwen4 response from a read-only project file. Calls "+monitor.Calls);
            var other=Guid.NewGuid().ToString("N")[..10];
            var otherFile=Path.Combine(fixture,"second.rs");
            string rust="pub fn second() -> &'static str { \""+other+"\" }\n";
            File.WriteAllText(otherFile,rust);
            var two=new ProjectRunMonitor();
            var result=await BasaltNativeTools.Run(fixture,
                "Inspect both versions. List the project files, then use read_file on sample.py and second.rs. Return the two exact string literals in order.",
                false,QwenProjectSession.Context,(m,t,c)=>qwen.Turn(m,t,false,c),
                (_,_)=>Task.FromResult(false),s=>Log("Tool "+s),limit.Token,two);
            if(!result.Contains(value)||!result.Contains(other)||two.Calls<2||File.ReadAllText(file)!=contents||File.ReadAllText(otherFile)!=rust)
                throw new IOException("Two-file check failed. "+two.Label);
            Log("PASS real Qwen4 project comparison. "+two.Label);
            // Neither label is in the files or the new prompt. Recreate an existing
            // chat from disk as the desktop does after a restart.
            string nickname="Iris"+Guid.NewGuid().ToString("N")[..5];
            string alias="Cedar"+Guid.NewGuid().ToString("N")[..5];
            var chat=new Conversation{Project=fixture,Mode="agent",QwenProject=true};
            chat.Messages.Add(new(){Text=$"Call the Python version {nickname}. Please suggest a nickname for the Rust version."});
            chat.Messages.Add(new(){Role="assistant",Text=$"I suggest {alias} for the Rust version.",ProjectUsed=fixture,Successful=true,ReadOnlyAudit=true});
            chat=System.Text.Json.JsonSerializer.Deserialize<Conversation>(System.Text.Json.JsonSerializer.Serialize(chat))!;
            var next=new ChatMessage{Text="OK, what were those two nicknames again? Reply with just the two names, Python then Rust. Use our discussion only."};
            chat.Messages.Add(next);
            qwen.Dispose();
            await Task.Delay(1500,limit.Token);
            bool reused=false;watch.Restart();
            using var warm=await QwenProjectSession.Start(limit.Token,s=>{Log(s);if(s.StartsWith("Reusing"))reused=true;});
            Log("Follow-up server ready "+watch.ElapsedMilliseconds+" ms");
            if(!reused)throw new IOException("Lease not reused");
            var follow=new ProjectRunMonitor();
            var recall=await BasaltNativeTools.Run(fixture,ProjectContext.Goal(chat,next,fixture,Log),false,QwenProjectSession.Context,
                (m,t,c)=>warm.Turn(m,t,false,c),(_,_)=>throw new IOException("Unexpected edit"),_=>{},limit.Token,follow);
            if(!recall.Contains(nickname,StringComparison.OrdinalIgnoreCase)||!recall.Contains(alias,StringComparison.OrdinalIgnoreCase)
                ||File.ReadAllText(file)!=contents||File.ReadAllText(otherFile)!=rust)throw new IOException("Recall check failed.");
            Log("PASS remembered both the user's and assistant's unique labels after chat reload. "+follow.Label);
            if(!repaired)throw new IOException("Syntax repair failed.");
        }catch(Exception e){Log("FAIL "+e.Message);throw;}
    }
}
