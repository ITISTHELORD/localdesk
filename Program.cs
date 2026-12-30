using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
namespace LocalDesk;
class Program
{
    internal static bool SoftwareMode {get; private set;}
    internal static string RendererPreference => Path.Combine(AppContext.BaseDirectory, "data", "standard-renderer.flag");

    [STAThread] public static void Main(string[] args)
    {
        if(args is ["--managed-inspect",var assembly,var token]&&int.TryParse(token,out int member)){ManagedLens.Worker(assembly,member);return;}
        if(args is ["--seven-reader"]){Environment.Exit(SevenArchive.Worker());return;}
        if(args is ["--release-worker",var target,var source,var parent]&&int.TryParse(parent,out var parentId)){ReleaseMaintenance.Worker(target,source,parentId);return;}
        if(args.Length>=3&&args[0]=="--basalt-supervisor"){Environment.Exit(BasaltJob.Supervise(args[1],args[2],args[3..]));return;}
        if(args.Contains("--self-test")){try{Smoke.Run(args).GetAwaiter().GetResult();Environment.Exit(0);}catch(Exception e){File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"self-test-error.txt"),e.ToString());Environment.Exit(1);}return;}
        if(args.Length==0||args.Contains("--iphone")||args is ["--try-nano" or "--try-qwen"])WorkspaceExitLog.Start();
        var builder=AppBuilder.Configure<DeskApp>().UsePlatformDetect();
        bool specialCheck=args is ["--qwen4-basalt-picker-live" or "--qwen4-performance-files-live" or "--qwen4-long-context-live" or "--qwen4-adaptive-live" or "--adaptive-ui-check",_];
        SoftwareMode=OperatingSystem.IsWindows() && (specialCheck || !File.Exists(RendererPreference));
        if (SoftwareMode)
            builder.With(new Avalonia.Win32PlatformOptions{RenderingMode=[Avalonia.Win32RenderingMode.Software]});
        int result=builder.StartWithClassicDesktopLifetime(args);
        WorkspaceExitLog.Record("Desktop lifetime returned "+result);
    }
}
public class DeskApp:Application
{
    public override void Initialize()
    {
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Avalonia.Media.Color.Parse("#b5a2ff") };
        theme.Palettes[ThemeVariant.Light] = new ColorPaletteResources { Accent = Avalonia.Media.Color.Parse("#674ad6") };
        Styles.Add(theme);
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = desktop.Args is ["--slint-workspace" or "--slint-check",var requestId] ? MainWindow.FromSlint(requestId,desktop.Args[0]=="--slint-check")
                : desktop.Args is ["--studio-pair-live",var writingDir,var writingPort]
                ? MainWindow.CreateStudioLive(writingDir,int.Parse(writingPort),desktop)
                : desktop.Args is ["--unload-ui-live",var unloadDir,var testPort]
                ? MainWindow.CreateUnloadLiveCheck(unloadDir,int.Parse(testPort),desktop)
                : desktop.Args is ["--qwen4-basalt-picker-live" or "--qwen4-performance-files-live" or "--qwen4-long-context-live" or "--qwen4-adaptive-live" or "--adaptive-ui-check",var fastDir] ? MainWindow.CreateQwen4BasaltPickerCheck(fastDir,desktop,desktop.Args[0]!="--qwen4-basalt-picker-live",desktop.Args[0]=="--qwen4-long-context-live",desktop.Args[0] is "--qwen4-adaptive-live" or "--adaptive-ui-check",desktop.Args[0]=="--adaptive-ui-check") : desktop.Args is ["--writers-space-ui-check",var writersDir] ? MainWindow.CreateWritersSpaceCheck(writersDir,desktop) : desktop.Args is ["--qwen4-picker-live",var qwenDir] ? MainWindow.CreateQwen4PickerCheck(qwenDir,desktop) : desktop.Args is ["--practical-live",var comparisonDir,var comparisonSettings,var comparisonBasalt] ? MainWindow.PracticalLive(comparisonDir,comparisonSettings,comparisonBasalt,desktop) : desktop.Args is ["--staged-answer-ui-check",var stagedDir]
                ? MainWindow.CreateUniversalAnswerCheck(stagedDir,desktop,true)
                : desktop.Args is ["--universal-answer-ui-check",var answerDir]
                ? MainWindow.CreateUniversalAnswerCheck(answerDir,desktop)
                : desktop.Args is ["--basalt-fallback-ui-check",var testDir,var settingsRoot]
                ? MainWindow.CreateBasaltFallbackCheck(testDir,settingsRoot,desktop)
                : desktop.Args is ["--basalt-repair-ui-check",var fixture, var resultDir]
                ? MainWindow.CreateBasaltRepairCheck(fixture,resultDir,desktop)
                : desktop.Args is ["--qwen-zip-live",var zipTest] ? MainWindow.ZipLive(zipTest,desktop)
                : desktop.Args is ["--mobile-ui-check",var mobileTest] ? MainWindow.MobileTest(mobileTest,desktop)
                : desktop.Args is ["--simple-ui-check",var simpleRoot] ? MainWindow.CheckSimpleLayout(simpleRoot,desktop)
                : desktop.Args is ["--project-211-ui-check",var root211] ? MainWindow.CreateWorkspaceCheck(root211,desktop,true,true)
                : desktop.Args is ["--workspace-ui-check" or "--agent-answer-ui-check", var directory]
                ? MainWindow.CreateWorkspaceCheck(directory, desktop, desktop.Args[0] == "--agent-answer-ui-check")
                : new MainWindow(desktop.Args?.Contains("--ui-preview") == true);
        base.OnFrameworkInitializationCompleted();
    }
}
static class Smoke
{
    public static async Task Run(string[] args)
    {
        if(args is ["--self-test","--pi-check",var piRoot]){await PiProject.Check(piRoot,CancellationToken.None);return;}
        if(args is ["--self-test","--race24",var raceRoot,var who]){await Race24.Run(raceRoot,who);return;}
        if(args is ["--self-test","--adaptive-check",var adaptivePath]){await AdaptiveChecks.Run(adaptivePath);return;}
        if(args is ["--self-test","--glimmer-repair-live",var repairDir]){await GlimmerCheck.Compile(repairDir);return;}
        if(args is ["--self-test","--focus-live",var benchModel,var benchDir]&&benchModel is "qwen" or "glimmer" or "nano"){await FocusBench.Run(benchDir,benchModel);return;}
        if(args is ["--self-test","--copy-retry-live",var retryDir]){await ContinuityCheck.Live(retryDir);return;}
        if(args is ["--self-test","--nano-live",var nanoDir]){await ImplementationCheck.Run(nanoDir,true);return;}
        if(args is ["--self-test","--implementation-live",var impl]){await ImplementationCheck.Run(impl);return;}
        if(args is ["--self-test","--glimmer-live",var testPath]){await GlimmerCheck.Run(testPath);return;}
        if(args is ["--self-test","--agent23-check",var workDir]){await MainWindow.Agent23Checks(workDir);return;}
        if(args is ["--self-test","--zip-check",var zipDir]){await ZipChecks.Run(zipDir);return;}
        if(args is ["--self-test","--archive-index",var indexPath,var indexReportPath]){
            var index=new QwenZip(indexPath,CancellationToken.None);
            File.WriteAllText(indexReportPath,$"{index.Entries.Length} eligible, {index.Entries.Count(e=>e.Name.EndsWith(".cs",StringComparison.OrdinalIgnoreCase))} C# files, {index.Skipped} excluded");
            return;
        }
        if(args is ["--self-test","--qwen-project-live",var testDir]){await ProjectModelCheck.Run(testDir);return;}
        if(args is ["--self-test", "--project-211-check",var sandbox]){await Agent211Checks.Run(sandbox);return;}
        if(args is [_, "--agent-stall-check"]){await AgentStallChecks.Run();return;}
        if(args is [_, "--project-benchmark", var benchmarkModel, var benchmarkProject]){await ProjectBenchmark.Run(benchmarkModel,benchmarkProject);return;}
        if(args.Length >= 4 && args[1] == "--project-benchmark-suite" && int.TryParse(args[2], out var suiteContext))
        { await ProjectBenchmark.RunSuite(suiteContext, args[3..]); return; }
        if(args.Length>=4 && args[1] is "--basalt-model-live" or "--basalt-tools-live" && args[^1].StartsWith("--reserve-gib=")){
            if(!int.TryParse(args[^1].Substring("--reserve-gib=".Length),out var reserve)||reserve is <2 or >8)throw new ArgumentException("RAM reserve must be 2–8 GiB.");
            BasaltMemoryPolicy.SetReserve(reserve);args=args[..^1];
        }
        var root=Path.Combine(AppContext.BaseDirectory,"validation");Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,"sample.txt"),"old value");
        if(args.Contains("--evidence-library-check")){EvidenceLibraryChecks.Run(root,CancellationToken.None);return;} if(args is [_, "--native-live", var executable]) { await NativeLlama.LiveCheck(root,executable); return; }
        if(args.Contains("--browser-live")){await ReviewBrowser.LiveCheck(root);return;}
        if(args is [_, "--piper-live", var python, var voice]){var wav=Path.Combine(root,"piper-live.wav");await PiperVoice.Synthesize(python,voice,"LocalDesk is speaking offline.",wav,new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);File.WriteAllText(Path.Combine(root,"piper-live-result.txt"),"Verified neural voice WAV: "+new FileInfo(wav).Length+" bytes");return;}
        if(args is [_, "--engine-benchmark",var executable2]){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));var results=await EngineBenchmark.Run(LocalModel.Fast.Id,executable2,4096,timeout.Token);File.WriteAllLines(Path.Combine(root,"engine-benchmark.txt"),results.Select(r=>r.ToString()));return;}
        if(args.Contains("--quality-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));var client=new OllamaClient();var lines=new List<string>();var score=await QualitySuite.Run(client,LocalModel.Fast.Id,timeout.Token,lines.Add);lines.Add($"{score.Passed}/{score.Total} in {score.Seconds:F1}s");File.WriteAllLines(Path.Combine(root,"quality-live.txt"),lines);return;}
        if(args.Contains("--specialist-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));var rows=await SpecialistWorkflow.Run(new OllamaClient(),"Calculate 17 times 24 minus 35, and give the result and a brief explanation.",LocalModel.Fast.Id,LocalModel.Gemma.Id,8192,512,true,timeout.Token);if(rows.Count!=3||rows.Any(r=>string.IsNullOrWhiteSpace(r.Text)))throw new IOException("Incomplete specialist workflow");File.WriteAllLines(Path.Combine(root,"specialist-live.txt"),rows.Select(r=>$"{r.Role} ({r.Model}) {r.Seconds:F1}s: {r.Text}"));return;}
        if(args is [_, "--spec-live",var specExe]){await SpeculativeCheck.Run(root,specExe);return;}
        if(args.Contains("--peer-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));var review=await PeerReview.Run(new OllamaClient(),LocalModel.Gemma.Id,16384,PeerReview.Prompt("Ensure Add returns the sum of its inputs.",new ChatMessage{Text="Implemented addition.",VerifiedFiles=[new("Calculator.cs","Modified","- int Add(int a,int b) => a+b;\n+ int Add(int a,int b) => a-b;")],BuildCheck=new(0,"fixture")}),timeout.Token);if(review.Verdict!="needs_review")throw new IOException("Reviewer missed deliberately incorrect diff: "+review.Findings);File.WriteAllText(Path.Combine(root,"peer-live.txt"),review.Verdict+"\n"+review.Findings);return;}
        if(args is [_, "--ocr-live",var runtime,var file]){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var text=await OfflineOcr.Read(runtime,file,1,1,timeout.Token);if(!text.Contains("LOCALDESK",StringComparison.OrdinalIgnoreCase)||!text.Contains("4729"))throw new IOException("OCR fixture not recognized: "+text);File.WriteAllText(Path.Combine(root,"ocr-live.txt"),text);return;}
        if(args.Contains("--collaboration-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));var reply=new ChatMessage{Text="Implemented addition.",ProjectUsed="fixture",RunModel=LocalModel.Fast.Id,PeerReviewRequired=true,PeerReviewVerdict="needs_review",PeerReviewFindings="Add subtracts instead of adding.",TestReviewRequired=true,TestReviewVerdict="needs_review",TestReviewFindings="Only build run; add a functional test.",VerifiedFiles=[new("Calculator.cs","Modified","- int Add(int a,int b) => a+b;\n+ int Add(int a,int b) => a-b;")],BuildCheck=new(0,"fixture")};AgentDiscussion.Record(reply,"Reviewer","Developer",LocalModel.Gemma.Id,reply.PeerReviewFindings,"needs_review");AgentDiscussion.Record(reply,"Tester","Developer",LocalModel.Fast.Id,reply.TestReviewFindings,"needs_review");var client=new OllamaClient();await AgentDiscussion.Discuss(reply,"Ensure Add returns the sum of its inputs.","Collaborative",LocalModel.Fast.Id,LocalModel.Gemma.Id,LocalModel.Fast.Id,(m,p,t)=>PeerReview.Run(client,m,16384,p,t,false),timeout.Token);if(reply.AgentMessages.Count!=5||reply.CollaborationState!.StartsWith("Discussion failed")||!AgentDiscussion.Concern(reply))throw new IOException("Incomplete discussion: "+reply.CollaborationState+"\n"+AgentDiscussion.Transcript(reply.AgentMessages));File.WriteAllText(Path.Combine(root,"collaboration-live.txt"),reply.CollaborationState+"\n"+AgentDiscussion.Transcript(reply.AgentMessages));return;}
        if(args.Contains("--intelligence-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var client=new OllamaClient();var steps=new List<IntelligenceStep>();var intelligenceAnswer=await AdaptiveIntelligence.Team("Calculate 84 reduced by 25 percent and then increased by 10 percent of the reduced amount. Return only the final price to two decimal places.",LocalModel.Fast.Id,LocalModel.Gemma.Id,4096,256,async(m,p,b,t,c)=>{await client.Load(m,c,4096);var text=new System.Text.StringBuilder();await client.Chat(new Conversation{Model=m,ContextTokens=4096,OutputTokens=b,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new ChatMessage{Text=p}]},s=>text.Append(s),c,t);return new(text.ToString(),client.LastChatFinishReason);},steps.Add,timeout.Token);if(intelligenceAnswer.Trim()!="69.30"||steps.Count!=3)throw new IOException("Intelligence live fixture failed: "+intelligenceAnswer);File.WriteAllLines(Path.Combine(root,"intelligence-live.txt"),steps.Select(s=>$"{s.Stage} · {s.Model} · {s.Outcome} · {s.Seconds:F2}s").Append("Final: "+intelligenceAnswer));return;}
        if(args is [_, "--archive-investigation-live",var first,var second])
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var scan=new ArchiveInvestigation(new[]{first,second}.Select(p=>new FileAttachment{Name=Path.GetFileName(p),SourcePath=p}),timeout.Token);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            scan.Search("Can you take a look at these Zips? They should contain animation information",64,timeout.Token);
            scan.Search("timeSamples SkelAnimation keyframe motion",48,timeout.Token);
            scan.Search("render engine pipeline animated scene",48,timeout.Token);
            var coverage=scan.Coverage();
            if(coverage.Length!=2||coverage.Any(c=>!c.InventoryComplete||c.TextRead==0)||!scan.Evidence.Any(e=>e.Observation!=null))throw new IOException("Real archive investigation failed to locate verified animation evidence.");
            File.WriteAllText(Path.Combine(root,"archive-investigation-live.json"),System.Text.Json.JsonSerializer.Serialize(new{Seconds=watch.Elapsed.TotalSeconds,Coverage=coverage,Observations=scan.Evidence.Where(e=>e.Observation!=null).ToArray(),Packet=scan.Packet(24000)},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
            return;
        }
        if(args is [_, "--archive-answer-live",var firstZip,var secondZip])
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            using var scan=new ArchiveInvestigation(new[]{firstZip,secondZip}.Select(p=>new FileAttachment{Name=Path.GetFileName(p),SourcePath=p}),timeout.Token);
            string question="Can you take a look at these Zips? They should contain animation information";
            scan.Search(question,64,timeout.Token);scan.Search("timeSamples SkelAnimation keyframe motion",48,timeout.Token);
            var client=new OllamaClient();await client.Load(LocalModel.Fast.Id,timeout.Token,16384);
            var archiveChat=new Conversation{Model=LocalModel.Fast.Id,ContextTokens=16384,OutputTokens=2048,ArchiveContext=scan.Packet(18000),Messages=[new(){Text=question}]};
            var archiveAnswer=new System.Text.StringBuilder();await client.Chat(archiveChat,s=>archiveAnswer.Append(s),timeout.Token,false);
            var result=archiveAnswer.ToString();if(string.IsNullOrWhiteSpace(result))throw new IOException("Archive model returned no visible answer.");
            File.WriteAllText(Path.Combine(root,"archive-answer-live.txt"),result+"\n\n"+ArchiveInvestigation.CitationCheck(result,scan.Evidence)+"\n"+scan.FileClaimCheck(result));return;
        }
        if(args is [_, "--asset-decoders-live",var usdZip,var blendZip,var pythonPath]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));using var scan=new ArchiveInvestigation(new[]{usdZip,blendZip}.Select(p=>new FileAttachment{Name=Path.GetFileName(p),SourcePath=p}),timeout.Token);scan.Search("animation motion skel",64,timeout.Token);await scan.DecodeAssets(pythonPath,NativeAssetDecoders.Blender(),timeout.Token);var decoded=scan.Evidence.Where(e=>e.Observation?.StartsWith("Decoded")==true).ToArray();if(!decoded.Any(e=>e.Observation!.StartsWith("Decoded USD"))||!decoded.Any(e=>e.Observation!.StartsWith("Decoded Blender")))throw new IOException("Native decoders did not both return metadata: "+string.Join("\n",scan.Evidence.Where(e=>e.Observation?.StartsWith("Decoder status")==true).Select(e=>e.Observation)));File.WriteAllLines(Path.Combine(root,"asset-decoders-live.txt"),decoded.Select(e=>e.Entry+"\n"+e.Observation));return;}
        if(args is [_, "--archive-protocol-live",var firstProtocol,var secondProtocol]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));using var scan=new ArchiveInvestigation(new[]{firstProtocol,secondProtocol}.Select(p=>new FileAttachment{Name=Path.GetFileName(p),SourcePath=p}),timeout.Token);string question="Can you take a look at these Zips? They should contain animation information";scan.Search(question,64,timeout.Token);var client=new OllamaClient();await client.Load(LocalModel.Fast.Id,timeout.Token,8192);var output=new System.Text.StringBuilder();await client.Chat(new Conversation{Model=LocalModel.Fast.Id,ContextTokens=8192,OutputTokens=256,Messages=[new(){Text="Suggest two short missing evidence searches. Return JSON object with queries array. Task: "+question+"\n"+scan.Packet(6000)}]},s=>output.Append(s),timeout.Token,false,responseSchema:ArchiveProtocol.SearchSchema());var queries=ArchiveProtocol.Queries(output.ToString());bool fallback=queries.Length==0;if(fallback)queries=ArchiveProtocol.Fallback(question);foreach(var q in queries)scan.Search(q,48,timeout.Token);if(scan.Coverage().Any(c=>c.TextRead<100))throw new IOException("Additional investigation did not read expected entries.");File.WriteAllText(Path.Combine(root,"archive-protocol-live.txt"),"Raw: "+output+"\nFallback: "+fallback+"\nQueries: "+string.Join(" | ",queries)+"\n"+string.Join("\n",scan.Coverage().Select(c=>c.Name+" · "+c.TextRead+" reads")));return;}
        if(args is [_, "--grounded-live",var firstGrounded,var secondGrounded]){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));await GroundedLive.Run(root,firstGrounded,secondGrounded,timeout.Token);return;}
        if(args.Length>=3&&args[1]=="--quality-batch"){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));await QualityBatch.Run(root,args[2..],timeout.Token);return;}
        if(args.Contains("--resource-evaluation")){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));await ResourceEvaluation.Run(root,timeout.Token);return;}
        if(args.Length>=3&&args[1]=="--role-benchmark"){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));await RoleBenchmark.Run(root,args[2..],timeout.Token);return;}
        if(args is [_, "--workflow-benchmark",var workflowModel]){using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));await WorkflowBenchmark.Run(root,workflowModel,timeout.Token);return;}
        if(args is [_, "--native-specialist-live", var specialistRuntime, var specialistPicture, var specialistAudio]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var imageText=await NativeSpecialists.Run(new("Offline image OCR",[specialistPicture]),specialistRuntime,timeout.Token);
            var audioText=await NativeSpecialists.Run(new("Offline audio transcription",[specialistAudio]),specialistRuntime,timeout.Token);
            if(!imageText.Contains("LOCALDESK",StringComparison.OrdinalIgnoreCase)||!audioText.Contains("blue",StringComparison.OrdinalIgnoreCase)||!audioText.Contains("sky",StringComparison.OrdinalIgnoreCase))throw new Exception("Live specialist recognition failed: "+imageText+" / "+audioText);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"specialist-live-result.txt"),imageText+"\n\n"+audioText);return;
        }
        if(args is [_, "--writing-clarification-live",var writingFolder]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var writingChat=new Conversation{Mode="agent",Project=writingFolder,Messages=[new(){Role="user",Text="Can you rewrite the chapter in which Wes brings the alcohol to the Captain?"},new(){Role="assistant",Text="Could not verify a single matching chapter. Please specify its number or attach the chapter.",IntelligenceRoute="Creative writing"},new(){Role="user",Text="It is Chapter Four"},new(){Role="assistant",Text="Could not read the file."}]};
            var goal=CreativeWriting.Resolve(writingChat,"It is Chapter Four");
            var paths=CreativeWriting.Select(writingChat,goal,[],false,false);
            if(paths.Length!=1||UniversalDocuments.ChapterOrder(paths[0])!=4)throw new IOException("Real clarification did not select Chapter Four.");
            var doc=UniversalDocuments.Read(paths[0],timeout.Token);
            if(!doc.Complete||doc.Text.Length<10000||!doc.Text.Contains("Wes")||!doc.Text.Contains("Rose"))throw new IOException("Native chapter extraction failed.");
            var client=new OllamaClient();await client.Connect(timeout.Token);
            var catalog=System.Text.Json.Nodes.JsonNode.Parse(await client.Http.GetStringAsync("/api/tags",timeout.Token))?["models"]?.AsArray();
            var tags=catalog?.Select(x=>x?["name"]?.ToString()).OfType<string>().ToArray()??[];
            var writer=CreativeWriting.Candidates(tags,LocalModel.Fast.Id,true).First();
            await client.Load(writer,timeout.Token,8192);
            var writingAnswer=new System.Text.StringBuilder();
            var part=UniversalDocuments.Sections(doc.Text,2500).First();
            await client.Chat(new Conversation{Model=writer,ContextTokens=8192,OutputTokens=2048,Sampling=SamplingProfile.Preset("Creative writing"),Messages=[new(){Text="Rewrite this passage as polished fiction. Preserve all events, characters, dialogue intent and chronology; return prose only. Source text:\n"+part}]},x=>writingAnswer.Append(x),timeout.Token,false);
            if(client.LastChatFinishReason=="length"||writingAnswer.Length<300)throw new IOException("Writing specialist did not finish the real excerpt.");
            File.WriteAllText(Path.Combine(root,"writing-clarification-live.txt"),$"Selected: {doc.Name}\nExtracted: {doc.Text.Length} characters\nWriter: {writer}\nRewritten first excerpt: {writingAnswer.Length} characters\nFinish: {client.LastChatFinishReason}\n\n"+writingAnswer);return;
        }
        if(args is [_, "--writing-quality-live",var qualityFile]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var writingQualityToken=timeout.Token;var doc=UniversalDocuments.Read(qualityFile,writingQualityToken);
            if(!doc.Complete)throw new IOException("Incomplete manuscript.");
            var fileHash=PersistentVectors.Hash(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(qualityFile))));
            var part=UniversalDocuments.Sections(doc.Text,2500).First();
            var client=new OllamaClient();await client.Connect(writingQualityToken);
            async Task<string> Stage(string model,string prompt,int budget,SamplingProfile sampling){
                await client.Load(model,writingQualityToken,8192);
                var sb=new System.Text.StringBuilder();
                await client.Chat(new Conversation{Model=model,ContextTokens=8192,OutputTokens=budget,Sampling=sampling,Messages=[new(){Text=prompt}]},s=>sb.Append(s),writingQualityToken,false);
                if(client.LastChatFinishReason=="length"||sb.Length==0)throw new IOException("Incomplete stage: "+model);
                return sb.ToString();
            }
            string writer="gemma4-styletune:12b-q5km", reviewer=LocalModel.Gemma.Id;
            string initial=await Stage(writer,"Rewrite this excerpt concisely while keeping its plot, around half the original length. Return only prose.\n"+part,1500,SamplingProfile.Preset("Creative writing"));
            string feedback=WritingQuality.LengthFeedback(part,initial,"Rewrite chapter");
            if(feedback.Length==0)feedback="Restore all omitted details and original length.";
            var critique=await Stage(reviewer,"Review for omitted details and spelling. Give at most three brief actionable bullets, maximum 100 words. Original:\n"+part+"\nDraft:\n"+initial,1024,SamplingProfile.Preset("Precise / coding"));
            var repaired=WritingQuality.FixSpelling(doc.Text,await Stage(writer,"Restore omitted details and original length; keep author voice and British/Irish spelling. Return only prose. "+feedback+"\nFeedback:\n"+critique+"\nOriginal:\n"+part+"\nDraft:\n"+initial,2048,SamplingProfile.Preset("Creative writing")),"Rewrite chapter");
            if(WritingQuality.Words(repaired)<50)throw new IOException("Revision unexpectedly short.");
            var export=WritingQuality.Export(root,doc.Name,repaired);
            var exported=UniversalDocuments.Read(export,writingQualityToken);
            if(!exported.Complete||WritingQuality.Words(exported.Text)!=WritingQuality.Words(repaired))throw new IOException("Export round trip failed.");
            if(fileHash!=PersistentVectors.Hash(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(qualityFile)))))throw new IOException("Source changed.");
            File.WriteAllText(Path.Combine(root,"writing-quality-live.txt"),$"Source words: {WritingQuality.Words(part)}\nDraft words: {WritingQuality.Words(initial)}\nRevised words: {WritingQuality.Words(repaired)}\nFinal length check: {WritingQuality.LengthFeedback(part,repaired,"Rewrite chapter")}\nExport: {export}\nSource hash unchanged: True\nReviewer: {critique}");
            return;
        }
        if(args is [_, "--writing-gates-live",var gateSource,var priorExport]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var token=timeout.Token;
            var doc=UniversalDocuments.Read(gateSource,token);
            var priorDraft=UniversalDocuments.Read(priorExport,token);
            if(!doc.Complete||!priorDraft.Complete)throw new IOException("Incomplete manuscript or prior export.");
            const string goal="Rewrite chapter, improving dialogue and pacing while preserving original length.";
            var oldMetrics=WritingGates.Measure(doc.Text,priorDraft.Text,goal);
            if(oldMetrics.CopyShare<.4||WritingGates.Feedback(doc.Text,priorDraft.Text,goal).Length==0)throw new IOException("Prior copy-heavy rewrite escaped gate.");
            if(WritingGates.Accept(doc.Text,priorDraft.Text,doc.Text,goal,out _)||WritingGates.Accept(doc.Text,priorDraft.Text,"A short summary.",goal,out _))throw new IOException("Regression accepted.");
            var part=UniversalDocuments.Sections(doc.Text,1800).First();
            var client=new OllamaClient();await client.Connect(token);
            string modelId="gemma4-styletune:12b-q5km", reviewerId=LocalModel.Gemma.Id;
            async Task<string> GateStage(string m,string prompt,int budget,SamplingProfile sampling){
                await client.Load(m,token,8192);
                var sb=new System.Text.StringBuilder();
                await client.Chat(new Conversation{Model=m,ContextTokens=8192,OutputTokens=budget,Sampling=sampling,Messages=[new(){Text=prompt}]},t=>sb.Append(t),token,false);
                if(client.LastChatFinishReason=="length"||sb.Length==0)throw new IOException("Incomplete gate fixture stage: "+m);
                return sb.ToString();
            }
            var newProse=WritingQuality.FixSpelling(doc.Text,await GateStage(modelId,$"Rewrite this excerpt in approximately {WritingQuality.Words(part)} words. Improve the prose and pacing rather than copying entire passages. Preserve all facts, details, dialogue intent and British/Irish spelling. Return prose only.\n"+part,2048,SamplingProfile.Preset("Creative writing")),goal);
            var packet="Check this rewrite against the entire original excerpt. Return exactly PASS, or up to three lines ISSUE | FACT (or OMISSION, STYLE, GRAMMAR, PACE, TRANSITION, LENGTH, COPY) | concrete correction. Maximum 25 words per issue, no explanation or markdown.\nOriginal:\n"+part+"\nDraft:\n"+newProse;
            string? structured=null;
            for(int i=0;i<2&&structured==null;i++){
                try{structured=WritingGates.Structured(await GateStage(reviewerId,packet+(i==0?"":"\nSTRICT: output one ISSUE line or PASS only."),1024,SamplingProfile.Preset("Deterministic")));}
                catch(IOException) when(i==0){}
            }
            if(structured==null)throw new IOException("Live reviewer did not return valid structured feedback.");
            var fresh=WritingGates.Measure(part,newProse,goal);
            File.WriteAllText(Path.Combine(root,"writing-gates-live.txt"),$"Prior copy overlap: {oldMetrics.CopyShare:P1}\nPrior copy gate: triggered\nExact original and summary regressions: rejected\nLive source excerpt: {fresh.OriginalWords} words\nLive draft: {fresh.DraftWords} words\nLive copy overlap: {fresh.CopyShare:P1}\nLive gate feedback: {WritingGates.Feedback(part,newProse,goal)}\nStructured review: {structured}");
            return;
        }
        if(args is [_, "--writing-reliability-live",var reliabilitySource,var reliabilityDraft]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var reliabilityToken=timeout.Token;
            var doc=UniversalDocuments.Read(reliabilitySource,reliabilityToken);var draft=UniversalDocuments.Read(reliabilityDraft,reliabilityToken);
            if(!doc.Complete||!draft.Complete)throw new IOException("Incomplete manuscript.");
            var sourcePart=doc.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries).First(p=>p.Contains("1961"));
            var draftPart=draft.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries).First(p=>p.Contains("He lifted the bottle to show her"));
            var anchor=draftPart[..(draftPart.IndexOf("storage.",StringComparison.Ordinal)+8)];
            var evidence=sourcePart[..(sourcePart.IndexOf("1961",StringComparison.Ordinal)+5)];
            var fixture=new WritingIssue("OMISSION","Restore the wine name and vintage.",evidence,anchor,"He lifted the bottle of Château Lafite Rothschild to show her, its 1961 vintage clearly visible beneath the dust of storage.");
            // Test real source/draft exact anchors on the complete chapter, not a synthetic substitute.
            if(!WritingReliability.TryPatch(doc.Text,draft.Text,fixture,"Rewrite chapter",out var restored)||!restored.Contains("1961")||!restored.Contains("Château Lafite Rothschild"))throw new IOException("Actual manuscript anchored correction failed.");
            if(WritingReliability.TryPatch(doc.Text,draft.Text,fixture with{Replacement=fixture.Replacement.Replace("1961","1962")},"Rewrite chapter",out _))throw new IOException("Invented vintage accepted.");
            var client=new OllamaClient();await client.Connect(reliabilityToken);
            var reliabilityEvents=new List<string>();
            var reviewPrompt="Check the draft excerpt against the original. The missing wine name and vintage are material. Return a JSON object with issues, at most three. For each issue: category, correction, exact source_quote, unique exact draft_quote, and replacement. If no safe patch exists, leave patch strings empty. Original:\n"+sourcePart+"\nDraft:\n"+draftPart;
            List<WritingIssue>? issues=null;string used="";
            foreach(var modelId in new[]{LocalModel.Gemma.Id,LocalModel.Fast.Id}){
                try{
                    await WritingReliability.ReleaseManaged(client,modelId,8192,false,reliabilityEvents.Add,reliabilityToken);
                    await client.Load(modelId,reliabilityToken,8192);
                    var sb=new System.Text.StringBuilder();
                    await client.Chat(new Conversation{Model=modelId,ContextTokens=8192,OutputTokens=1024,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new(){Text=reviewPrompt}]},t=>sb.Append(t),reliabilityToken,false,responseSchema:WritingReliability.ReviewSchema());
                    issues=client.LastChatFinishReason=="length"?null:WritingReliability.ParseReview(sb.ToString());
                    if(issues!=null&&issues.Count>0){used=modelId;break;}
                    reliabilityEvents.Add(modelId+": no actionable validated JSON issues.");
                }catch(Exception e) when(!reliabilityToken.IsCancellationRequested){reliabilityEvents.Add(modelId+": "+e.Message);}
            }
            if(issues==null||issues.Count==0)throw new IOException("No live structured review returned actionable issues.");
            var livePatched=draft.Text;
            foreach(var issue in issues)if(WritingReliability.TryPatch(doc.Text,livePatched,issue,"Rewrite chapter",out var next))livePatched=next;
            // Exercise a second model switch and check managed residency after loading the next specialist.
            string nextModel=used==LocalModel.Fast.Id?LocalModel.Gemma.Id:LocalModel.Fast.Id;
            await WritingReliability.ReleaseManaged(client,nextModel,8192,false,reliabilityEvents.Add,reliabilityToken);
            await client.Load(nextModel,reliabilityToken,8192);
            var resident=await ResourceReader.Residents(client.Http,reliabilityToken);
            bool sole=resident!=null&&resident.Any(x=>x.Name==OllamaClient.RuntimeModel(nextModel))&&!resident.Any(x=>x.Name==OllamaClient.RuntimeModel(used));
            if(!sole)throw new IOException("Managed residency switch did not release prior specialist.");
            File.WriteAllText(Path.Combine(root,"writing-reliability-live.txt"),$"Exact manuscript patch: 1961 and wine name restored\nInvented vintage: rejected\nJSON reviewer: {used}\nParsed issues: {issues.Count}\nLive model-generated patch restored 1961: {livePatched.Contains("1961")}\nPrior specialist released: {sole}\n"+string.Join("\n",reliabilityEvents)+"\n"+WritingReliability.ReviewText(issues));return;
        }
        if(args is [_, "--evidence-platform-live",var evidenceFolder]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var evidenceToken=timeout.Token;
            var corpus=Directory.EnumerateFiles(evidenceFolder,"*.docx").Where(UniversalDocuments.ReadablePath).OrderBy(UniversalDocuments.ChapterOrder).Select(p=>UniversalDocuments.Read(p,evidenceToken)).ToArray();
            if(corpus.Length<4||corpus.Any(d=>!d.Complete))throw new IOException("Source corpus incomplete.");
            var idx=new EvidenceIndex(corpus);
            var four=corpus.Single(d=>UniversalDocuments.ChapterOrder(d.Path)==4);
            var cross=idx.Packet("Lir",3000,four.Name);
            if(!cross.Contains("Lir")||!cross.Contains("Chapter One")&&!cross.Contains("Chapter Three"))throw new IOException("Cross-document retrieval failed.");
            var nameIssue=new WritingIssue("FACT","The draft introduces an invented name 'Lir'.","","aboard the Lir","aboard the ship");
            if(!EvidenceReview.RefutedName(nameIssue,idx))throw new IOException("False ship name claim was not refuted.");
            var secretary=four.Text.Split('\n').First(p=>p.Contains("request without pay"));
            var wine=four.Text.Split('\n').First(p=>p.Contains("1961"));
            var bad=new WritingIssue("FACT","The secretary is not the only other person allowed to request without paying.",secretary,"The secretary was the only person besides the captain allowed to request without paying.","The secretary might be allowed to request without paying.");
            var good=new WritingIssue("OMISSION","Restore the exact vintage 1961.",wine,"Wes selected a bottle of Château Lafite Rothschild.","Wes selected a bottle of Château Lafite Rothschild from 1961.");
            string packet=$"CLAIM 1 (FACT)\nCorrection: {bad.Correction}\nExact source quote: {secretary}\nExact draft quote: {bad.DraftQuote}\nProposed replacement: {bad.Replacement}\nCLAIM 2 (OMISSION)\nCorrection: {good.Correction}\nExact source quote: {wine}\nExact draft quote: {good.DraftQuote}\nProposed replacement: {good.Replacement}";
            var client=new OllamaClient();await client.Connect(evidenceToken);
            string modelId=LocalModel.Fast.Id;
            await WritingReliability.ReleaseManaged(client,modelId,8192,false,_=>{},evidenceToken);
            await client.Load(modelId,evidenceToken,8192);
            var sb=new System.Text.StringBuilder();
            var prompt="You are a conservative claim verifier. Return JSON accepted IDs only for material corrections that are clearly justified by the exact source and draft text, and whose proposed replacement does not change correct facts. Reject valid paraphrases and claims contradicted by any source. User goal: rewrite while preserving facts.\n"+packet;
            await client.Chat(new Conversation{Model=modelId,ContextTokens=8192,OutputTokens=512,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new(){Text=prompt}]},t=>sb.Append(t),evidenceToken,false,responseSchema:EvidenceReview.VerdictSchema());
            var verdict=client.LastChatFinishReason=="length"?null:EvidenceReview.ParseVerdicts(sb.ToString(),2);
            bool adjudication=verdict?.SetEquals([2])==true;
            var evidenceAnswer=new System.Text.StringBuilder();
            var question="What is the ship called?";
            var evidence=idx.Packet(question,5000);
            await client.Chat(new Conversation{Model=modelId,ContextTokens=8192,OutputTokens=512,Sampling=SamplingProfile.Preset("Deterministic"),Messages=[new(){Text="Answer using the exact excerpts, cite a passage ID [E...] or reply INSUFFICIENT. Question: "+question+"\n"+evidence}]},t=>evidenceAnswer.Append(t),evidenceToken,false);
            bool cited=evidenceAnswer.ToString().Contains("Lir")&&EvidenceIndex.ValidCitations(evidenceAnswer.ToString(),evidence,idx);
            File.WriteAllText(Path.Combine(root,"evidence-platform-live.txt"),$"Complete documents indexed: {corpus.Length}\nExact source passages: {idx.Count}\nCross-chapter Lir retrieval: passed\nFalse invented-name claim rejected: passed\nLive JSON adjudication expected [2]: {adjudication}\nRaw verdict: {sb}\nLive cited evidenceAnswer: {cited}\nAnswer: {evidenceAnswer}\nGrammar: {EvidenceReview.Grammar("Wes swear he felt a breeze.")}");
            if(!adjudication||!cited)throw new IOException("Live evidence model result needs attention; see validation report.");
            return;
        }
        if(args is [_, "--prose-tools-live",var proseFolder,var proseDraft]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var proseToken=timeout.Token;
            var corpus=Directory.EnumerateFiles(proseFolder,"*.docx").Where(UniversalDocuments.ReadablePath).OrderBy(UniversalDocuments.ChapterOrder).Select(p=>UniversalDocuments.Read(p,proseToken)).ToArray();
            var original=corpus.Single(d=>UniversalDocuments.ChapterOrder(d.Path)==4);
            var rewritten=UniversalDocuments.Read(proseDraft,proseToken);
            if(!original.Complete||!rewritten.Complete)throw new IOException("Incomplete manuscript.");
            var before=PersistentVectors.Hash(original.Text);
            var fixture=await ProseTools.Lint(["This is a example. The labourer sanitised the room. Wes went aboard the Lir."],true,["Wes","Lir"],proseToken);
            if(!fixture.Any(x=>x.Suggestions.Contains("an"))||fixture.Any(x=>x.Suggestions.Any(s=>s=="sanitized"||s=="laborer")))throw new IOException("Harper British dictionary fixture failed.");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var findings=await ProseTools.Lint(UniversalDocuments.Sections(rewritten.Text,5200).ToArray(),true,ProseTools.Names(corpus),proseToken);
            if(!ProseTools.WrongDialect("Replace 'sanitised' with 'sanitized'",original.Text,"Rewrite chapter"))throw new IOException("Actual manuscript dialect check failed.");
            if(!ProseTools.Uncertainty(original.Text).Contains("possibly",StringComparison.OrdinalIgnoreCase)){
                // The global checklist is bounded; find the precise source section.
                if(!UniversalDocuments.Sections(original.Text,5200).Any(x=>ProseTools.Uncertainty(x).Contains("possibly",StringComparison.OrdinalIgnoreCase)))throw new IOException("Missing actual uncertainty evidence.");
            }
            if(PersistentVectors.Hash(UniversalDocuments.Read(original.Path,proseToken).Text)!=before)throw new IOException("Source changed.");
            File.WriteAllText(Path.Combine(root,"prose-tools-live.txt"),$"Harper article/dialect/dictionary fixture: passed\nChapter Four grammar audit: {findings.Length} suggestions in {timer.Elapsed.TotalSeconds:F2}s\nSource unchanged: true\n{ProseTools.Voice(original.Text)}\n"+string.Join("\n",ProseTools.VoiceNotes(original.Text,rewritten.Text))+"\n"+string.Join("\n",findings.Take(12).Select(f=>f.Message+" -> "+string.Join(", ",f.Suggestions))));
            return;
        }
        if(args is [_, "--basalt-job-owner-live",var jobRoot,var marker]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var engine=await BasaltEngine.Start(jobRoot,8192,timeout.Token,mock:true);
            File.WriteAllText(marker,Environment.ProcessId.ToString());
            await Task.Delay(TimeSpan.FromMinutes(2),timeout.Token);
            return;
        }
        if(args.Contains("--mcp-loopback-live")){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));await McpLoopbackFixture.Check(timeout.Token);File.WriteAllText(Path.Combine(root,"mcp-loopback-live.txt"),"PASS: synthetic model responses, real loopback MCP transport, adaptive call and grounded evidence.");return;}
        if(args is [_, "--workflow-model-live",var workflowSettingsRoot,var workflowLiveModel]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));await WorkflowLiveCheck.Run(root,workflowSettingsRoot,workflowLiveModel,timeout.Token);return;
        }
        if(args is [_, "--basalt-api-live",var basaltRoot]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var basaltToken=timeout.Token;
            using var mock=await BasaltEngine.Start(basaltRoot,8192,basaltToken,mock:true);
            using(var borrowed=new BasaltStageProvider(basaltRoot,"Automatic",new OllamaClient(),mock)){
                for(int i=0;i<2;i++){
                    var stageReply=await BasaltStageProvider.GenerateOnSession(mock,"Test document evidence",128,null,true,basaltToken);
                    if(stageReply.FinishReason!="stop"||!stageReply.Text.Contains("BASALT_LOCALDESK_OK"))throw new IOException("Shared text-stage fixture failed.");
                }
            }
            await mock.RequireWorkflowIdle(basaltToken);
            var received=new System.Text.StringBuilder();
            var response=await mock.Chat([("user","Test")],128,"none",SamplingProfile.Preset("Deterministic"),t=>received.Append(t),basaltToken);
            if(!received.ToString().Contains("BASALT_LOCALDESK_OK")||response.Finish!="stop"||response.Text!=received.ToString())throw new IOException("Real Basalt server mock stream did not match.");
            var workflowText=await BasaltWorkflow.Ask(mock,"Test workflow routing",basaltToken,checkMemory:false);
            if(!workflowText.Contains("BASALT_LOCALDESK_OK"))throw new IOException("Basalt workflow mock response failed.");
            File.WriteAllText(Path.Combine(root,"basalt-api-live.txt"),"Authenticated loopback mock engine: passed\nUnauthenticated request denied: passed\nStreaming reply: "+response.Text+"\n"+response.Summary+"\nThis test does not run GPU model weights.");
            return;
        }
        if(args is [_, "--specialist-validation-live",var settingsRoot]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));await SpecialistLiveCheck.Run(root,settingsRoot,timeout.Token);return;
        }
        if(args is [_, "--basalt-tools-live", var toolRoot, var toolProfile]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(9));
            var token=timeout.Token;
            if(await ResourceReader.Residents(new OllamaClient().Http,token) is not {Count:0}||System.Diagnostics.Process.GetProcessesByName("basalt").Length!=0)throw new IOException("Other inference workload active.");
            await BasaltMemoryPolicy.RequireMeasured(toolProfile,16384,token);
            using var engine=await BasaltEngine.Start(toolRoot,16384,token,profile:toolProfile);
            if(ResourceReader.Ram() is not {} ready||ready.Total-ready.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Running reserve not met.");
            var fixture=Path.Combine(root,"basalt-live-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
            try{
                string toolMarker="FIXTURE_"+Guid.NewGuid().ToString("N");
                File.WriteAllText(Path.Combine(fixture,"sample.txt"),toolMarker);
                var toolEvents=new List<string>();
                string toolAnswer=await BasaltNativeTools.Run(fixture,"Use read_file to read sample.txt and return its exact contents, without extra text.",false,engine.Context,(m,t,c)=>engine.ToolTurn(m,t,false,c),(_,_)=>Task.FromResult(false),toolEvents.Add,token);
                if(!toolEvents.Any(e=>e.StartsWith("read_file | sample.txt",StringComparison.Ordinal))||!toolAnswer.Contains(toolMarker,StringComparison.Ordinal))throw new IOException("Live read tool result did not reach model.");
                File.WriteAllLines(Path.Combine(root,"basalt-tools-live.txt"),["PASS: isolated native read tool round trip",..toolEvents]);
            }finally{Directory.Delete(fixture,true);}
            return;
        }
        if(args.Length>=3&&args[1]=="--basalt-model-live"){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(9));var basaltToken=timeout.Token;
            string basaltModelRoot=args[2],profile=args.Length>=4?args[3]:"Balanced";
            if(await ResourceReader.Residents(new OllamaClient().Http,basaltToken) is not {Count:0})throw new IOException("Ollama not idle; no Basalt test started.");
            if(System.Diagnostics.Process.GetProcessesByName("basalt").Length!=0)throw new IOException("Existing Basalt process; no test started.");
            await BasaltMemoryPolicy.RequireMeasured(profile,16384,basaltToken);
            using var engine=await BasaltEngine.Start(basaltModelRoot,16384,basaltToken,profile:profile);
            if(ResourceReader.Ram() is not {} ready||ready.Total-ready.Used<BasaltMemoryPolicy.ReserveBytes)throw new IOException("Basalt test stopped at running RAM reserve.");
            var speeds=new List<GenerationSpeed>();
            var rows=new List<string>();
            var result=await engine.Chat([("user","Return exactly LOCALDESK_BASALT_READY.")],128,"none",SamplingProfile.Preset("Deterministic"),_=>{},basaltToken);
            if(result.Finish!="stop"||!result.Text.Contains("LOCALDESK_BASALT_READY"))throw new IOException("Real model smoke test failed: "+result.Text);
            rows.Add("Load seconds: "+engine.LoadSeconds.ToString("F2"));rows.Add("Marker: "+result.Text);rows.Add(result.Summary);
            var schema=System.Text.Json.Nodes.JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"integer"}},"required":["answer"],"additionalProperties":false}""")!.AsObject();
            var json=await engine.Chat([("user","Return the answer to 19 + 23 in JSON.")],128,"none",SamplingProfile.Preset("Deterministic"),_=>{},basaltToken,schema);
            rows.Add("JSON: "+json.Text+" "+json.Summary);
            var prose=await engine.Chat([("user","Write a concise 100-word explanation of why the sky appears blue. No headings.")],256,"none",SamplingProfile.Preset("Deterministic"),_=>{},basaltToken,report:speeds.Add);
            rows.Add("Prose: "+prose.Text+"\n"+prose.Summary);
            rows.Add("Profile: "+profile);
            if(ResourceReader.Ram() is {} ram)rows.Add($"Available RAM MiB: {(ram.Total-ram.Used)/1048576}");
            var final=speeds.LastOrDefault(x=>x.Finished);
            if(final==null||final.Estimated||final.Tokens<=0||final.TokensPerSecond<=0)throw new IOException("Actual Basalt speed report missing.");
            rows.Add($"Speed event: {final.TokensPerSecond:F1} tok/s, {final.Tokens} tokens, estimated={final.Estimated}");
            File.WriteAllLines(Path.Combine(root,"basalt-model-live.txt"),rows);
            if(System.Text.Json.Nodes.JsonNode.Parse(json.Text)?["answer"]?.GetValue<int>()!=42||json.Finish!="stop"||prose.Finish!="stop")throw new IOException("Real model benchmark needs attention.");
            return;
        }
        if(args.Contains("--chat-compile-live")){
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(2));var fence=new string((char)96,3);
            var good=await ChatAnswerChecks.Compile("Write C#",fence+"csharp\npublic static class Fixture { public static int Add(int a,int b)=>a+b; }\n"+fence,time.Token);
            var bad=await ChatAnswerChecks.Compile("Write C#",fence+"csharp\npublic static class Fixture { public static int Add(int a,int b)=>missing; }\n"+fence,time.Token);
            if(good?.Status!="Compiled"||bad?.Status!="Compiler errors")throw new IOException("Compiler fixture failed: "+good+" / "+bad);
            File.WriteAllText(Path.Combine(root,"chat-compile-live.txt"),good+"\n"+bad+"\nGenerated code never executed.");
            return;
        }
        if(args is [_, "--coding-suite-live",var modelTag]){
            if(modelTag!=LocalModel.Fast.Id&&modelTag!=LocalModel.Gemma.Id)throw new IOException("Unknown fixture model.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var client=new OllamaClient();var lines=new List<string>();
            var result=await CodingBenchmark.Run(client,modelTag,timeout.Token,line=>{lines.Add(line);File.WriteAllLines(Path.Combine(root,"coding-suite-"+modelTag.Replace(':','-')+".txt"),lines);});
            File.WriteAllText(Path.Combine(root,"coding-suite-"+modelTag.Replace(':','-')+".json"),System.Text.Json.JsonSerializer.Serialize(result));
            return;
        }
        if(args.Contains("--coding-regression-live")){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(7));
            var regressionModel=args.LastOrDefault(a=>a=="gemma4:12b"||a==LocalModel.Fast.Id)??LocalModel.Fast.Id;
            var client=new OllamaClient();await client.Connect(timeout.Token);
            int regressionContext=args.Contains("--context-16k")?16384:8192;
            var path=await CodingRegression.Run(client,regressionModel,regressionContext,root,timeout.Token,line=>File.AppendAllText(Path.Combine(root,"coding-regression-progress.txt"),regressionModel+": "+line+Environment.NewLine));
            File.WriteAllText(Path.Combine(root,"coding-regression-report-path.txt"),path);return;
        }
        if(args is [_, "--saved-linked-node-check",var reportPath]){
            var savedFile=new FileInfo(reportPath);if(!savedFile.Exists||savedFile.Length>4000000)throw new IOException("Saved regression report unavailable or too large.");
            var report=System.Text.Json.JsonSerializer.Deserialize<RegressionReport>(File.ReadAllText(reportPath))??throw new IOException("Invalid report.");
            string savedAnswer=report.Results.Single(c=>c.Task=="LRU cache").FinalAnswer??throw new IOException("No saved cache source.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            if(!LinkedNodeEvidence.Risks(ChatAnswerChecks.Sources(savedAnswer)).Any(r=>r.Id=="stale-linked-node"))throw new IOException("Saved cache defect was not detected.");
            var repaired=LinkedNodeEvidence.Propose(savedAnswer,out var action);
            var verified=await ChatAnswerChecks.Compile("Implement a C# LRU cache with xUnit tests.",repaired,timeout.Token,true);
            if(action.Length==0||LinkedNodeEvidence.Risks(ChatAnswerChecks.Sources(repaired)).Length!=0||verified?.Status!="Test code compiled"||!ChatAnswerChecks.Blocks(savedAnswer).Where(ChatAnswerChecks.IsTest).SequenceEqual(ChatAnswerChecks.Blocks(repaired).Where(ChatAnswerChecks.IsTest)))throw new IOException("Saved cache repair check failed: "+verified);
            var warnings=TestIntentEvidence.Findings("Implement a C# LRU cache with xUnit tests.",repaired);
            if(!warnings.Any(w=>w.Contains("only asserts collection count")))throw new IOException("Saved weak eviction assertion was not detected.");
            File.WriteAllText(Path.Combine(root,"saved-linked-node-check.txt"),"PASS: actual saved LRU source: typed stale node detected, narrow rewrite compiled with unchanged xUnit tests, weak eviction assertion detected. No generated code executed.");return;
        }
        if(args.Contains("--test-repair-compiler-live")){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));await DeterministicTestFixes.Check(timeout.Token);
            File.WriteAllText(Path.Combine(root,"test-repair-compiler-live.txt"),"PASS: targeted Task.WhenAll test repair; production unchanged; no generated code executed.");return;
        }
        if(args.Contains("--persistence-compiler-live")){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));await SafePersistenceRepair.Check(timeout.Token);
            File.WriteAllText(Path.Combine(root,"persistence-compiler-live.txt"),"PASS: exact same-directory replacement and rejection of unrelated path; compiler only, no generated code executed.");
            return;
        }
        if(args.Contains("--deterministic-compiler-live")){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));await DeterministicCompilerFixes.Check(timeout.Token);
            File.WriteAllText(Path.Combine(root,"deterministic-compiler-live.txt"),"PASS: missing LINQ import, local implicit error enum member, missing framework import and invalid Task<void>. Recompiled all fixtures; no generated code executed.");
            return;
        }
        if(args.Contains("--source-role-compiler-live")){
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(2));var f=new string((char)96,3);
            string prod=f+"csharp\nnamespace Demo { public class Scheduler { public void Run() {} } }\n"+f+"\n";
            string example=f+"csharp\nusing Demo;\nvar s=new Scheduler();\npublic class Handler {}\ns.Run();\n"+f+"\n";
            var check=await ChatAnswerChecks.Compile("Write C#",prod+example,time.Token);
            if(check?.Status!="Compiled"||check.Files!=1||!check.Detail.Contains("Usage/snippet blocks excluded"))throw new IOException("Mixed source classification failed: "+check);
            File.WriteAllText(Path.Combine(root,"source-role-compiler-live.txt"),check+"\nExample excluded; no generated code executed.");
            return;
        }
        if(args.Contains("--test-api-compiler-live")){
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(2));var f=new string((char)96,3);
            string prod=f+"csharp\npublic class Fixture { public static int Add(int a,int b)=>a+b; private int Hidden()=>0; }\n"+f+"\n";
            string test=f+"csharp\nusing Xunit; public class FixtureTests { [Fact] public void Test(){ Assert.Equal(3, Fixture.Add(1,2)); } }\n"+f;
            var valid=await ChatAnswerChecks.Compile("Write C#",prod+test,time.Token,true);
            var invalid=await ChatAnswerChecks.Compile("Write C#",prod+test.Replace("Fixture.Add(1,2)","new Fixture().Hidden()"),time.Token,true);
            if(valid?.Status!="Test code compiled"||invalid?.Status!="Test compiler errors"||invalid.ErrorCount<1)throw new IOException("Test assembly compile fixture failed: "+valid+" / "+invalid);
            File.WriteAllText(Path.Combine(root,"test-api-compiler-live.txt"),valid+"\n"+invalid+"\nNo generated code executed.");
            return;
        }
        if(args.Contains("--numbered-compiler-live")){
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(2));var f=new string((char)96,3);
            var draft=f+"csharp\nusing System;\npublic class Fixture {\n    private TimeSpan _delay;\n    public Fixture(TimeSpan delay = TimeSpan.FromSeconds(1)) {\n        _delay = delay;\n    }\n}\n"+f;
            var old=await ChatAnswerChecks.Compile("Write C#",draft,time.Token);
            var fixedDraft=NumberedCodeRepair.FixDefaults(draft,old);
            var check=await ChatAnswerChecks.Compile("Write C#",fixedDraft,time.Token);
            if(old?.ErrorCount!=1||check?.Status!="Compiled"||!NumberedCodeRepair.RemovesBlockingDefaults(old,check))throw new IOException("Real compiler default fix failed: "+old+" / "+check);
            File.WriteAllText(Path.Combine(root,"numbered-compiler-live.txt"),old+"\n"+check+"\nNo generated code executed.");
            return;
        }
        if(args is [_, "--manifest-audit-check", var manifestPath,var manifestName]){
            File.WriteAllText(Path.Combine(root,"manifest-audit-live.txt"),AttachmentAudit.Run(new FileAttachment{Name=manifestName,SourcePath=manifestPath,StoredPath=manifestPath,IsText=true},Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),CancellationToken.None));return;
        }
        if(args is [_, "--compare-kits",var earlierKit,var laterKit]){File.WriteAllText(Path.Combine(root,"kit-comparison.txt"),ReleaseReview.Compare(earlierKit,laterKit,CancellationToken.None));return;}
        if(args is [_, "--project-audit-check", var auditFolder]){
            File.WriteAllText(Path.Combine(root,"project-audit-live.txt"),ProjectAudit.Run(auditFolder,Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),CancellationToken.None));return;
        }
        if(args.Contains("--edit-run-checks")){ProjectEvidenceChecks.Run(root);return;}
        var image=args.SkipWhile(x=>x!="--image").Skip(1).FirstOrDefault();
        var model=args.Contains("--large")?LocalModel.Large.Id:LocalModel.Fast.Id;var context=args.Contains("--large")?32768:16384;
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(6));await ModelStorageChecks.Run(root,args.Contains("--storage-check-live"),ct.Token);await DashboardChecks.Run(root,ct.Token);await ContinuityChecks.Run(root,ct.Token);await ProficiencyChecks.Run(root,ct.Token);if(args is [_, "--proficiency-live", var sampleProject]){await ProficiencyChecks.Live(root,sampleProject,ct.Token);return;}if(args is [_, "--example-edits", var source]){await ProficiencyChecks.ExampleEdits(root,source,ct.Token);return;}await RunUpgradeChecks.Run(root,ct.Token);if(args.Contains("--review-live")){await RunUpgradeChecks.Live(root,ct.Token);return;}ProjectEvidenceChecks.Run(root);ProjectAudit.Check(root);EvidenceUpgradeChecks.Run();AttachmentAudit.Check(root);BasaltAuditAdvice.Check();ArchiveAdditionEvidence.Check(root);WorkspaceUpgradeChecks.Run(root);if(args.Contains("--comparison-check-live")){await WorkspaceUpgradeChecks.Live(root);return;}await ModelChecks.Run(ct.Token);await RecoveryChecks.Run(ct.Token);await ContextChecks.Run(ct.Token);if(args.Contains("--model-check-live")){await ModelChecks.Live(ct.Token);return;}Release13Checks.Run(root,ct.Token);SafeHistory.Check(root);SqlHistory.Check(root);PersistentVectors.Check(root);ExtraDocuments.Check(root,ct.Token);NativeLlama.Check(root);DeskMemory.Check(root);AutoRouting.Check();SamplingProfile.Check();ImageWorkflow.Check();WhisperLocal.Check(root);PiperVoice.Check();GpuTuning.Check();ProjectPlan.Check();PlanExecution.Check();ReleaseMaintenance.Check(root);BrowserProposal.Check();await ComfyModelFiles.Check(root,ct.Token);ReviewBrowser.Check();await Upgrade20Checks.Run(ct.Token);await PerformanceChecks.Run(root,ct.Token);PerformanceSummary.Check();AnswerReview.Check();SmartInference.Check();QualitySuite.Check();RepositoryCache.Check(root,ct.Token);MemoryLibrary.Check(root);PeerReview.Check();ScreenInteraction.Check();SemanticMemory.Check();DependencyHints.Check(root);ReplyBuffer.Check();TestSpecialist.Check();await AgentDiscussion.Check(ct.Token);await AdaptiveIntelligence.Check(ct.Token);LargeArchives.Check(root,ct.Token);RecommendedDefaults.Check(root);await SystemMessageChecks.Run(root,ct.Token);ArchiveInvestigation.Check(root,ct.Token);ArchiveBinary.Check(root,ct.Token);InvestigationQuality.Check();ArchiveProtocol.Check();EvidenceReport.Check();GroundedReport.SelfCheck();AnchorPacket.Check();ClaimGuard.SelfCheck();CollaborationEconomy.Check();SemanticAudit.Check();StageEconomy.Check();InvestigationMath.Check();FinalQuality.Check();DeskMath.Check();UniversalDocuments.Check(root,ct.Token);NativeSpecialists.Check();CreativeWriting.Check(root);WritingQuality.Check(root);WritingGates.Check();WritingReliability.Check();EvidenceIndex.Check();EvidenceReview.Check();ProseTools.Check();SkillLibrary.Check(root);BasaltEngine.Check();await BasaltMemoryPolicy.CheckRetry();BasaltAttachment.Check();await BasaltNativeTools.Check(root,ct.Token);GeneratedTestBundle.Check(root);await VerifiedModelLease.Check(root,ct.Token);OfficeText.Check(root);LocalMcp.CheckCatalog();CommandPalette.Check();EvidenceLibraryChecks.Run(root,ct.Token);IdleQueueGate.Check();PremiumWorkspaceMemoryCheck.Check(root);ProjectProfile.SelfCheck(root);EditPreviewUndo.SelfCheck(root);AnswerEvidenceChecks.Run(root,ct.Token);ModelStatusSnapshot.Check();await ChatContextInspector.Check(root,ct.Token);KnowledgeStudy.Check(root);ResearchNotebook.Check(root);await GroundedResearchTeam.Check(ct.Token);await ResearchWorkflow.Check(root,ct.Token);WorkflowRam.Check();BasaltWorkflow.Check();await StructuredWorkflowResponse.Check(ct.Token);ActivityOverview.Check();await McpPlanBatch.Check(ct.Token);McpCallJournal.Check(root);ResearchSearch.CheckBatch();InvestigationRouting.Check();InvestigationDiskCache.Check(root,ct.Token);RoleLearning.Check();await ArchiveTrust.Check(root,ct.Token);if(args.Contains("--checks-only"))return;var ollama=new OllamaClient();await ollama.Load(model,ct.Token,context);
        var chat=new Conversation{Project=root,Mode="agent",Model=model,ContextTokens=context,OutputTokens=2048};var message=new ChatMessage{Text="Describe the colored shapes on the left and right in one sentence. Do not use tools."};if(image!=null)message.Images.Add(image);chat.Messages.Add(message);
        var chatSpeeds=new List<GenerationSpeed>();ollama.Speed+=chatSpeeds.Add;
        var answer=new System.Text.StringBuilder();await ollama.Chat(chat,s=>answer.Append(s),ct.Token);var chatAnswer=answer.ToString();
        if(!chatSpeeds.Any(s=>s.Finished&&!s.Estimated&&s.Tokens>0&&s.TokensPerSecond>0))throw new Exception("Chat speed metrics missing.");
        if(image!=null&&(!chatAnswer.Contains("red",StringComparison.OrdinalIgnoreCase)||!chatAnswer.Contains("blue",StringComparison.OrdinalIgnoreCase)))throw new Exception("Chat image check failed: "+chatAnswer);
        var crowded=new Conversation{Model=model,ContextTokens=context,OutputTokens=256};crowded.Messages.Add(new ChatMessage{Text="The important verification code is COMPACT_KEEP_4729. Keep it for later."});for(var i=0;i<16;i++)crowded.Messages.Add(new ChatMessage{Role=i%2==0?"assistant":"user",Text="Old reference log "+i+": "+string.Concat(Enumerable.Repeat("unrelated historical detail. ",180))});crowded.Messages.Add(new ChatMessage{Text="What is the important verification code? Reply only with the code."});
        var compactAnswer=new System.Text.StringBuilder();await ollama.Chat(crowded,s=>compactAnswer.Append(s),ct.Token);if(!compactAnswer.ToString().Contains("COMPACT_KEEP_4729")||crowded.BridgeSummary.Length==0)throw new Exception("Live automatic compaction lost the verification code.");
        var visibleCount=crowded.Messages.Count;await new ContextCompaction(ollama){Chat=crowded}.Manual(ct.Token);if(crowded.Messages.Count!=visibleCount||crowded.CompactedMessageCount!=visibleCount)throw new Exception("Live manual compaction removed visible messages.");crowded.Messages.Add(new ChatMessage{Text="What is the important verification code?"});compactAnswer.Clear();await ollama.Chat(crowded,s=>compactAnswer.Append(s),ct.Token);if(!compactAnswer.ToString().Contains("COMPACT_KEEP_4729"))throw new Exception("Compacted notes were not reused by Chat.");
        var note=Path.Combine(root,"attachment-check.txt");File.WriteAllText(note,"The verification code is FILE_INPUT_OK.");var attached=AttachedFiles.Import(note,root,"attachment-test");
        var fileChat=new Conversation{Model=model,ContextTokens=context,OutputTokens=256,Messages=[new ChatMessage{Text="What is the verification code in the attached file? Reply with the code only.",Files=[attached]}]};
        var fileAnswer=new System.Text.StringBuilder();await ollama.Chat(fileChat,s=>fileAnswer.Append(s),ct.Token);if(!fileAnswer.ToString().Contains("FILE_INPUT_OK"))throw new Exception("Text file attachment was not delivered to the model.");
        var links=Artifacts.Find("Created `attachment-check.txt`. Missing `not-a-real-file.txt`.",root);if(links.Count!=1||links[0].Path!=note)throw new Exception("Artifact link validation failed.");
        using var bridge=new LocalBridge(ollama){ActiveCancellation=ct.Token,Model=model};bridge.Images[message.Marker]=message.Images;
        using(var helperClient=new HttpClient())
        {
            var helpers=new[]{
                "{\"messages\":[{\"role\":\"system\",\"content\":\"Reply with READY.\"}],\"stream\":false,\"max_tokens\":64}",
                "{\"messages\":[{\"role\":\"system\",\"content\":\"Briefly summarize the tool result.\"},{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"probe1\",\"type\":\"function\",\"function\":{\"name\":\"probe\",\"arguments\":\"{}\"}}]},{\"role\":\"tool\",\"tool_call_id\":\"probe1\",\"content\":\"The test file contains LOCALDESK_OK.\"}],\"stream\":false,\"max_tokens\":128}"
            };
            foreach(var helper in helpers){using var response=await helperClient.PostAsync(bridge.BaseUrl+"/chat/completions",new StringContent(helper,System.Text.Encoding.UTF8,"application/json"),ct.Token);if(!response.IsSuccessStatusCode)throw new Exception("Helper template test failed: "+await response.Content.ReadAsStringAsync(ct.Token));}
        }
        var agentSpeeds=new List<GenerationSpeed>();bridge.Speed+=agentSpeeds.Add;
        using var agent=new AgentClient();var events=new List<string>();answer.Clear();agent.Update+=(kind,text)=>{if(kind=="text")answer.Append(text);events.Add(kind+": "+text);};
        await agent.Start(chat,bridge,Path.Combine(root,"state"),ct.Token);
        await agent.Send(message.Text+(image==null?"":"\n[LocalDeskImage:"+message.Marker+"]"),ct.Token);
        var agentAnswer=answer.ToString();if(image!=null&&(!agentAnswer.Contains("red",StringComparison.OrdinalIgnoreCase)||!agentAnswer.Contains("blue",StringComparison.OrdinalIgnoreCase)))throw new Exception("Agent image check failed: "+agentAnswer);
        answer.Clear();await agent.Send("In the selected project, read sample.txt and replace its contents with exactly: LOCALDESK_OK. Make the file change now, then briefly confirm. Do not touch other files.",ct.Token);
        if(File.ReadAllText(Path.Combine(root,"sample.txt")).Trim()!="LOCALDESK_OK")throw new Exception("Project edit check failed.");
        if(!agentSpeeds.Any(s=>s.Finished&&s.Tokens>0&&s.TokensPerSecond>0))throw new Exception("Agent speed metrics missing.");
        var state=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root,"state","cline","sessions",agent.SessionId!,agent.SessionId+".json")));
        if(state?["model"]?.ToString()!=chat.Model)throw new Exception("Cline did not use the selected model identity.");
        agent.Dispose();using(var resumed=new AgentClient()){await resumed.Start(chat,bridge,Path.Combine(root,"state"),ct.Token);await resumed.Send("Read sample.txt and report its current contents. Do not change files.",ct.Token);}
        using(var ps=await ollama.Http.GetAsync("/api/ps",ct.Token))
        {
            var models=System.Text.Json.Nodes.JsonNode.Parse(await ps.Content.ReadAsStringAsync(ct.Token))?["models"]?.AsArray();
            if(!models!.Any(m=>m?["name"]?.ToString()==OllamaClient.RuntimeModel(chat.Model)&&m?["context_length"]?.GetValue<int>()==chat.ContextTokens))throw new Exception("Agent context does not match the configured limit.");
        }
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"self-test-results.json"),System.Text.Json.JsonSerializer.Serialize(new{chatImage=chatAnswer,agentImage=agentAnswer,projectEdit=true,chatSpeeds=chatSpeeds.Where(s=>s.Finished),agentSpeeds=agentSpeeds.Where(s=>s.Finished),agentSession=agent.SessionId,events},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    }
}








