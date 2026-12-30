using System.Text;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia.Threading;
namespace LocalDesk;

public sealed partial class MainWindow
{
    sealed record MobileReview(string Id,string Chat,string Name,string Details,Func<bool,bool> Decide);
    MobileReview? phoneReview;
    bool phoneRunning;
    string phoneResult="";
    string phoneBuild="";
    string phoneBuildChat="";
    string phoneGpu="Checking GPU…";
    long phoneGpuAt;
    static string Cut(string? value,int n)=>value==null?"":value.Length>n?value[..n]+"…":value;
    static string Tail(string? value,int n)=>value==null?"":value.Length>n?"…"+value[^n..]:value;
    static string Field(JsonObject o,string key)=>o[key]?.ToString()??"";
    string PhoneKey(string folder)=>phoneProjects.FirstOrDefault(x=>string.Equals(Path.TrimEndingDirectorySeparator(folder),x.Value,StringComparison.OrdinalIgnoreCase)).Key??"";
    bool PhoneCanSee(Conversation c)=>c.Mode!="agent"||PhoneKey(c.Project)!="";
    bool PhoneBusy=>busy||sendingRequest||phoneRunning||runningPlan||voiceConversationActive||closingWorkspace||writerPage?.Running==true||drainingQueue;
    MobileReview BeginPhoneReview(string name,string args,Func<bool,bool> decide){
        return phoneReview=new(PhoneId(),current.Id,name,args,decide);
    }
    void EndPhoneReview(MobileReview review){if(phoneReview==review)phoneReview=null;}
    async Task RefreshPhoneGpu(){
        try{
            using var timeout=new CancellationTokenSource(4500);
            var devices=await ResourceReader.Gpus(timeout.Token);
            phoneGpu=devices.Count>0?string.Join(" · ",devices.Select(x=>$"{x.Name}  ·  "+(x.Load is int percent?percent+"% GPU  ·  ":"")+$"{x.UsedMiB/1024d:F1} / {x.TotalMiB/1024d:F1} GiB VRAM")):"GPU reading unavailable";
        }catch{phoneGpu="GPU reading unavailable";}
    }
    object PhoneState(){
        if(Environment.TickCount64-phoneGpuAt>8000||phoneGpuAt==0){phoneGpuAt=Environment.TickCount64;_=RefreshPhoneGpu();}
        var ram=ResourceReader.Ram();
        var c=current;bool shown=PhoneCanSee(c);
        var last=shown?c.Messages.LastOrDefault(m=>m.Role=="assistant"):null;
        var review=shown&&phoneReview?.Chat==c.Id?phoneReview:null;
        var models=installedModels.Select(m=>new{id=m.Id,name=m.Name}).ToList();
        if(Qwen4BasaltPreset.Available())models.Add(new{id=QwenProjectSession.Id,name="Qwen4 35B · project preview"});
        if(shown&&c.QwenProject&&c.NanoProject)models.Add(new{id=NanoSession.Id,name="Mistral 5 Nano (desktop)"});
        if(shown&&c.QwenProject&&c.GlimmerProject)models.Add(new{id=ProjectEngine.ModelId(c),name=c.OraProject?"Glimmer Ora (desktop)":"Glimmer STQ (desktop)"});
        var chatRows=store.Chats.Where(x=>PhoneCanSee(x)&&!session.Pending.Contains(x.Id)).OrderByDescending(x=>x.Updated).Take(120)
            .Select(x=>new{x.Id,title=Cut(x.Title,90),x.Mode,project=PhoneKey(x.Project)}).ToArray();
        return new{
            id=c.Id,shown,title=shown?c.Title:"Private desktop project",mode=shown?c.Mode:"private",
            model=c.QwenProject?ProjectEngine.ModelId(c):c.Model,models,project=PhoneKey(c.Project),
            chats=chatRows,roots=phoneProjects.Select(x=>new{id=x.Key,name=Path.GetFileName(x.Value)}).ToArray(),
            busy=PhoneBusy,phase=shown?(requestStreaming?miniPhase:PhoneBusy?"Working":"Ready"):"On PC",
            status=shown?(status.Text=="Connecting to local models…"&&models.Count>0?"Local models ready":Cut(status.Text,420)):"Share this folder from the PC to see it here.",
            note=phoneResult,stats=shown?projectMeter?.Label:null,speed=shown?speed.Text:"",
            gpu=phoneGpu,ram=ram is {} r?$"{r.Used/1073741824d:F1} / {r.Total/1073741824d:F1} GiB RAM":"RAM unavailable",
            residency=Cut(residencyText.Text,240),alerts=mobile?.PushStatus,queueEnabled,
            queue=session.Pending.Select(id=>store.Chats.FirstOrDefault(x=>x.Id==id)).OfType<Conversation>()
                .Where(PhoneCanSee).Select(x=>new{x.Id,title=Cut(x.Title,72)}).ToArray(),
            running=session.Running!=null,canResume=shown&&!PhoneBusy&&c.Mode=="agent"&&!c.QwenProject&&RunJournal.Load(store.Root,c.Id)!=null,
            messages=shown?c.Messages.TakeLast(22).Select(m=>new{m.Role,text=Tail(m.Text,18000),summary=m.SummaryFromRun?Cut(m.Summary,2200):"",m.Marker}).ToArray():null,
            activity=shown?c.Activity.TakeLast(28).Reverse().Select(a=>new{at=a.Time.ToString("HH:mm:ss"),a.Kind,text=Cut(a.Text,640)}).ToArray():null,
            changed=last?.VerifiedFiles.Take(45).Select(x=>new{path=Path.GetFileName(x.Path),x.Change,diff=Cut(x.Diff,1800)}).ToArray(),
            check=last?.BuildCheck?.ExitCode,repairs=last?.RepairAttempts,problem=last?.PauseReason,
            configured=shown&&c.BuildProject!=null?Path.GetFileName(c.BuildProject):"",auto=c.AutoRepairBuild,
            log=shown&&phoneBuildChat==c.Id?phoneBuild:"",
            review=review==null?null:new{review.Id,review.Name,details=Cut(review.Details,90000),full=review.Details.Length<=90000},
            exercises=WriterWorkspace.Exercises.Select(x=>x.Name).ToArray(),locked=c.WriterModel!=null,
            draft=shown&&HasDraft,canUnload=CanUnload,desktopReview=approvalWindow!=null&&review==null
        };
    }
    static string PhoneText(string s,int max=48000){
        if(string.IsNullOrWhiteSpace(s)||s.Length>max||s.Contains('\0'))throw new PhoneError("Enter text up to "+max+" characters.");
        return s;
    }
    string PhoneRoot(string id){
        if(!phoneProjects.TryGetValue(id,out var root)||!Directory.Exists(root)||WorkspaceScope.HasReparsePoint(root))
            throw new PhoneError("Share this project in the PC companion panel first.");
        return root;
    }
    static bool PhoneHidden(string item)=>BasaltNativeTools.Sensitive(item)||Regex.IsMatch(item,@"(^|[._-])(api[-_]?key|oauth|secrets?|session|accounts?|cookies?|auth|key|vault|credentials?)([._-]|$)",RegexOptions.IgnoreCase);
    internal static object PhoneFiles(string root,string relative){
        var parts=relative.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
        if(relative.Length>800||Path.IsPathRooted(relative)||relative.Contains(':')||parts.Length>32||
            parts.Any(s=>PhoneHidden(s)||s.Trim()!=s||s.EndsWith('.')||s.Any(char.IsControl)))throw new PhoneError("Path outside the shared source folder.");
        string file=Path.GetFullPath(relative.Length==0?".":relative,root);
        if(WorkspaceScope.RelativeFile(root,file)==null||WorkspaceScope.HasReparsePoint(file))throw new PhoneError("Linked paths are unavailable.");
        static bool Source(string path)=>Path.GetExtension(path).ToLowerInvariant() is
            ".rs" or ".slint" or ".cs" or ".cpp" or ".c" or ".h" or ".hpp" or ".ts" or ".js" or ".jsx" or ".mjs" or ".tsx" or ".kt" or ".swift" or ".py" or ".ps1" or ".html" or ".css" or ".md" or ".txt" or ".json" or ".toml" or ".xml" or ".csproj" or ".sln" or ".xaml" or ".axaml" or ".yml" or ".yaml" or ".go" or ".java" or ".gd" or ".shader" or ".sql" or ".vue";
        if(Directory.Exists(file)){
            var entries=Directory.EnumerateFileSystemEntries(file).Take(1800).Where(f=>!PhoneHidden(Path.GetFileName(f))&&
               !WorkspaceScope.HasReparsePoint(f)&&(File.GetAttributes(f)&(FileAttributes.Hidden|FileAttributes.System))==0&&(Directory.Exists(f)||Source(f)))
               .Select(f=>new{name=Path.GetFileName(f),folder=Directory.Exists(f)}).OrderByDescending(x=>x.folder).ThenBy(x=>x.name).Take(500).ToArray();
            return new{entries};
        }
        if(!Source(file)||!File.Exists(file)||(File.GetAttributes(file)&(FileAttributes.Hidden|FileAttributes.System))!=0)throw new PhoneError("Only ordinary source and text files are available.");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var b=new byte[Math.Min(stream.Length,192*1024)];
        int read=stream.ReadAtLeast(b,b.Length,false);
        if(b.Contains((byte)0))throw new PhoneError("Binary files are unavailable.");
        return new{text=Encoding.UTF8.GetString(b,0,read),clipped=stream.Length>read};
    }
    bool ModelAllowed(string id)=>installedModels.Any(x=>x.Id==id);
    Conversation PhoneCreate(string rootId,string modelId,string draft,bool queue){
        string root=rootId.Length==0?"":PhoneRoot(rootId);
        bool qwen=modelId==QwenProjectSession.Id&&root!=""&&Qwen4BasaltPreset.Available();
        if(!qwen&&!ModelAllowed(modelId))throw new PhoneError("Select an installed model. Qwen4 preview needs a project.");
        var profile=ProfileFor(qwen?current.Model:modelId,root!="");
        var c=new Conversation{Title=queue?Cut(draft,45):root==""?"New chat":Path.GetFileName(root),
            Model=qwen?current.Model:modelId,Mode=root==""?"chat":"agent",Project=root,Draft=draft,FromPhone=true,
            QwenProject=qwen,AutoRoute=false,EffortMode="Manual",TimeLimitMinutes=root==""?0:15,
            ContextTokens=profile.Context,OutputTokens=profile.Output,Thinking=profile.Thinking,CollaborationMode="Off",
            UseRepositoryContext=root!="",BuildProject=root==""?null:Projects.Find(root)?.BuildTarget};
        if(queue&&string.Equals(root,current.Project,StringComparison.OrdinalIgnoreCase)){c.BuildProject=current.BuildProject;c.AutoRepairBuild=current.AutoRepairBuild;}
        store.Chats.Add(c);store.Save(c);return c;
    }
    void PhoneShow(Conversation c){
        if(c==current)return;
        CaptureDraft();store.Save(current);
        Show(c);RefreshHistory();
    }
    void PhoneStart(Func<Task> action){
        phoneRunning=true;phoneResult="";
        async Task Run(){
            try{await action();}
            catch(Exception e){phoneResult=Cut(e.Message,300);if(mobile!=null)_=mobile.Push("LocalDesk needs attention");}
            finally{phoneRunning=false;}
        }
        _=Run();
    }
    string PhoneTarget(string target){
        var root=PhoneRoot(PhoneKey(current.Project));
        if(target.Length>550||Path.IsPathRooted(target)||target.Contains(':')||target.Split('/','\\').Any(x=>PhoneHidden(x)))
            throw new PhoneError("Choose a local build manifest.");
        var path=Path.GetFullPath(target,root);
        if(!IsBuildProject(path))throw new PhoneError("Select Cargo.toml or a .NET project in Files.");
        return path;
    }
    async Task PhoneCheck(string target){
        var id=current.Id;phoneBuildChat=id;phoneBuild="Checking…";
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        cancellation=limit;SetBusy(true);
        try{
            string log=Path.Combine(store.Root,"build-checks",id,PhoneId()+".log");
            var result=await ProjectEvidence.Build(target,current.Project,log,limit.Token);
            phoneBuild=result.ExitCode==0?"Check passed":"Check failed · "+await Verification.Errors(log,limit.Token);
            phoneBuild=Cut(phoneBuild,5000);
            RememberBuild(result);AddActivity("check",phoneBuild);
            if(mobile!=null)_=mobile.Push(result.ExitCode==0?"Build check passed":"Build check failed");
        }catch(OperationCanceledException){phoneBuild="Check stopped.";}
        catch(Exception e){phoneBuild=Cut(e.Message,300);if(mobile!=null)_=mobile.Push("Build check needs attention");}
        finally{cancellation=null;SetBusy(false);}
    }
    sealed partial class WriterPage
    {
        internal string PhoneRevision()=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Brief.Text??"")+"\0"+Exercise.SelectedIndex+"\0"+Folder.Text)));
        internal object PhoneDraft()=>new{text=Brief.Text??"",revision=PhoneRevision(),exercise=Exercise.SelectedIndex,recovering=Recovery.IsChecked==true};
        internal void PhoneSave(string revision,string text,int task){
            if(PhoneRevision()!=revision||Running)throw new PhoneError("The manuscript changed on the PC. Copy your text, then reload.");
            if(text.Length>120000||task<0||task>=WriterWorkspace.Exercises.Length)throw new PhoneError("Choose a writing task and keep the draft under 120,000 characters.");
            Exercise.SelectedIndex=task;Brief.Text=text;Recovery.IsChecked=true;dirty=true;SaveRecovery();
            if(dirty)throw new PhoneError("Could not save your manuscript. Review recovery settings on the PC.");
        }
    }
    object PhoneRequest(JsonObject j){
        string Get(string key)=>Field(j,key);
        var op=Get("op");string text=Get("text"),modelId=Get("model"),rootId=Get("root");
        object Ok(string message="")=>new{ok=true,message};
        if(op=="state")return PhoneState();
        if(op=="stop"){
            queueEnabled=false;RefreshQueue();writerPage?.Cancel();
            if(busy||requestStreaming||sendingRequest||cancellation!=null)Stop();
            pendingToolReview?.TrySetResult(false);
            return Ok("Stop requested. Queue paused.");
        }
        if(op=="files")return PhoneFiles(PhoneRoot(rootId),Get("path"));
        if(op=="review"){
            if(phoneReview is not {} p||p.Id!=Get("id")||p.Chat!=current.Id||!PhoneCanSee(current))throw new PhoneError("This request is no longer pending.");
            bool allow=Get("choice")=="yes";
            if(allow&&p.Details.Length>90000)throw new PhoneError("Review long requests on the PC.");
            if(!p.Decide(allow))throw new PhoneError("Already answered on the PC.");
            EndPhoneReview(p);AddActivity("review",allow?"iPhone · approved once":"iPhone · declined");
            return Ok(allow?"Approved once":"Declined");
        }
        if(op=="pause"){queueEnabled=false;RefreshQueue();return Ok("Paused after this job.");}
        if(op=="remove"){
            string id=Get("id");
            if(!store.Chats.Any(x=>x.Id==id&&PhoneCanSee(x))||!session.Pending.Remove(id))throw new PhoneError("Job already started.");
            PersistWorkspace();RefreshQueue();return Ok("Removed from queue. Draft retained.");
        }
        if(op=="writer")return (writerPage??=new WriterPage(this)).PhoneDraft();
        if(op=="saveWriter"){
            if(!int.TryParse(Get("task"),out int task))throw new PhoneError("Select a writing task.");
            (writerPage??=new WriterPage(this)).PhoneSave(Get("revision"),text,task);
            return writerPage.PhoneDraft();
        }
        if(op=="queue"){
            if(!WriterLocal||closingWorkspace)throw new PhoneError("Use local Ollama on the PC.");
            if(session.Pending.Count>=40)throw new PhoneError("Queue full.");
            var job=PhoneCreate(rootId,modelId,PhoneText(text),true);
            session.Pending.Add(job.Id);PersistWorkspace(true);RefreshHistory();RefreshQueue();ScheduleQueue();
            return Ok("Queued as a separate task.");
        }
        if(op=="start"){
            if(session.Pending.Count==0||session.Pending.Any(id=>!store.Chats.Any(x=>x.Id==id&&PhoneCanSee(x))))throw new PhoneError("Queue is empty or contains an unshared project.");
            if(!WriterLocal||beforeQwen!=null)throw new PhoneError("Use local Ollama first.");
            queueEnabled=true;RefreshQueue();ScheduleQueue();return Ok("Queue enabled.");
        }
        if(PhoneBusy||approvalWindow!=null||dictation!=null)throw new PhoneError("A task is running. Queue another task or wait.");
        if(op=="unload"){PhoneStart(async()=>phoneResult=await UnloadModel());return Ok("Unloading…");}
        if(!WriterLocal)throw new PhoneError("Connect LocalDesk to local Ollama on the PC first.");
        if(op=="new"){PhoneShow(PhoneCreate(rootId,modelId,"",false));return Ok();}
        if(op=="open"){
            var next=store.Chats.FirstOrDefault(x=>x.Id==Get("id")&&PhoneCanSee(x)&&!session.Pending.Contains(x.Id))??throw new PhoneError("Chat is unavailable.");
            PhoneShow(next);return Ok();
        }
        if(op=="write"){
            var page=writerPage??=new WriterPage(this);
            if(page.PhoneRevision()!=Get("revision")||page.Brief.Text!=text)throw new PhoneError("Save your current manuscript first.");
            if(!ModelAllowed(modelId)||modelId==QwenProjectSession.Id)throw new PhoneError("Select a local chat model.");
            var exercise=WriterWorkspace.Exercises[Math.Max(0,page.Exercise.SelectedIndex)];
            var chat=PhoneCreate("",modelId,"",false);
            if(WriterWorkspace.Models.Any(x=>x.Id==modelId)){chat.WriterModel=modelId;chat.WriterScope="";chat.ContextTokens=Math.Clamp(chat.ContextTokens,4096,8192);chat.OutputTokens=Math.Clamp(chat.OutputTokens,256,2048);}
            chat.Title="Writing · "+exercise.Name;
            PhoneShow(chat);input.Text=WriterWorkspace.Prompt(exercise,PhoneText(text));PhoneStart(()=>Send());return Ok();
        }
        if(Get("chat")!=current.Id||!PhoneCanSee(current))throw new PhoneError("Chat changed. Refresh first.");
        if(current.Mode=="agent"&&(!string.Equals(project.Text,current.Project,StringComparison.OrdinalIgnoreCase)||PhoneRoot(PhoneKey(current.Project))!=current.Project))throw new PhoneError("Reselect this project from your phone.");
        if(op=="model"){
            if(current.WriterModel!=null)throw new PhoneError("Create a new writing chat to change its model.");
            if(!ModelAllowed(modelId)&&!(modelId==QwenProjectSession.Id&&current.Mode=="agent"&&Qwen4BasaltPreset.Available()))throw new PhoneError("Choose a compatible installed model.");
            current.AutoRoute=false;PhoneStart(()=>SwitchModel(modelId));return Ok("Model selection sent.");
        }
        if(op=="resume"){if(current.Mode!="agent"||current.QwenProject||HasDraft)throw new PhoneError("Resume on the PC.");current.FromPhone=true;PhoneStart(()=>ResumeSaved());return Ok();}
        if(op=="send"){
            if(current.QwenProject&&current.NanoProject)throw new PhoneError("Nano runs from the desktop. Choose a mobile project model or open a new chat.");
            if(HasDraft)throw new PhoneError("The PC has a draft. Open a new chat to preserve it.");
            current.FromPhone=true;current.AutoRoute=false;
            input.Text=PhoneText(text);phoneBuild="";PhoneStart(()=>Send());return Ok();
        }
        if(current.Mode!="agent"||current.BranchFolder!=null)throw new PhoneError("Select a shared project chat.");
        if(op=="auto"){
            if(current.BuildProject==null||!IsBuildProject(current.BuildProject))throw new PhoneError("Choose a build manifest first.");
            current.AutoRepairBuild=Get("auto")=="yes";Save();return Ok("Repair settings updated.");
        }
        if(op=="setup"){
            string target=Get("target");current.BuildProject=target==""?null:PhoneTarget(target);
            current.AutoRepairBuild=current.BuildProject!=null&&Get("auto")=="yes";
            RememberBuildTarget();Save();return Ok("Build settings saved.");
        }
        if(op=="check"){
            if(current.BuildProject==null||!IsBuildProject(current.BuildProject))throw new PhoneError("Choose a build manifest first.");
            var target=PhoneTarget(Path.GetRelativePath(current.Project,current.BuildProject));
            PhoneStart(()=>PhoneCheck(target));return Ok("Running check…");
        }
        if(op=="log"){
            var log=current.Messages.LastOrDefault(x=>x.BuildCheck!=null)?.BuildCheck?.LogPath;
            if(log==null||!File.Exists(log)||WorkspaceScope.RelativeFile(Path.Combine(store.Root,"build-checks"),log)==null||WorkspaceScope.HasReparsePoint(log))throw new PhoneError("No previous agent build log.");
            using var file=File.OpenRead(log);file.Seek(Math.Max(0,file.Length-14000),SeekOrigin.Begin);
            using var reader=new StreamReader(file);return new{text=reader.ReadToEnd()};
        }
        throw new PhoneError("Unknown action.");
    }
}