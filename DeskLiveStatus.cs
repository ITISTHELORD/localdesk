using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Text.Json;

namespace LocalDesk;

public sealed partial class MainWindow
{
    readonly TextBlock residencyText=new(){Text="Checking model memory…",FontSize=12,TextWrapping=TextWrapping.Wrap,MaxLines=3,
        TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(5,0)};
    readonly DispatcherTimer residentClock=new(){Interval=TimeSpan.FromSeconds(12)};
    bool checkingResidency,residencyEnabled;
    int residencyEpoch;
    string? qwenProjectStage;
    void SetProjectModelStage(string? phase){
        qwenProjectStage=phase;
        residencyEpoch++;
        if(phase!=null)SetResidency(phase);
        else if(current.QwenProject&&current.Mode=="agent")SetResidency(ProjectModelLabel+" · loads on send");
    }
    string? releaseNote;
    bool lastReleaseIdle;
    static string Allocation(ResidentMemory row)=>row.VramBytes is {} v && v>=0 && row.Bytes>=v
        ?$"{(row.Bytes-v)/1073741824d:F1} GiB RAM · {v/1073741824d:F1} GiB VRAM"
        :row.Bytes>0?$"{row.Bytes/1073741824d:F1} GiB allocated":"Allocation unavailable";
    void SetResidency(string text,string? note=null){
        residencyText.Text=text;
        ToolTip.SetTip(residencyText,note??text);
        Avalonia.Automation.AutomationProperties.SetName(residencyText,note??text);
    }
    void StartResidency(){
        residencyEnabled=true;residentClock.Tick+=async(_,_)=>{if(IsActive&&WindowState!=WindowState.Minimized)await ReadResidency();};
        residentClock.Start();QueueResidencyRefresh();
        Activated+=(_,_)=>QueueResidencyRefresh();
        Closed+=(_,_)=>{residencyEnabled=false;residentClock.Stop();};
    }
    void QueueResidencyRefresh(){
        if(residencyEnabled&&!closingWorkspace)Dispatcher.UIThread.Post(async()=>await ReadResidency(),DispatcherPriority.Background);
    }
    async Task ReadResidency(){
        if(checkingResidency||closingWorkspace)return;
        if(qwenProjectStage!=null){SetResidency(qwenProjectStage);return;}
        checkingResidency=true;int version=residencyEpoch;
        var native=nativeServer;var basalt=basaltEngine;var http=ollama.Http;
        string label,details;
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if(native!=null && native.IsRunning){
                string name=QwenBalanced?Qwen4BasaltPreset.EverydayLabel:Qwen4Fast&&QwenSessionContext==Qwen4BasaltPreset.LongContext?Qwen4BasaltPreset.LongLabel:Qwen4Fast?(beforeQwen?.Performance==true?$"Qwen4 · Performance {native.PerformanceGiB} GiB":"Qwen4 · Basalt Fast"):beforeQwen!=null?"Qwen4 · llama.cpp":native.DisplayModel+" · llama.cpp";
                string state;
                using var health=await http.GetAsync("/health",timeout.Token);
                health.EnsureSuccessStatusCode();
                using var json=JsonDocument.Parse(await health.Content.ReadAsStringAsync(timeout.Token));
                if(json.RootElement.TryGetProperty("loaded",out var loaded)&&loaded.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state=loaded.GetBoolean()?"Loaded":"Weights unloaded";
                else state=Qwen4Fast?"Runner ready · residency unreported":"Runner ready";
                label=name+"\n"+state+"\n"+native.ProcessMemoryLabel;details=label;
            }else if(basalt!=null&&basalt.Running){
                await basalt.RefreshHealth(timeout.Token);label=basalt.Model+" · Basalt\n"+basalt.HealthStatus+"\n"+basalt.ProcessMemoryLabel;
                details=label;
            }else if(!WriterLocal){
                label="External model connection";details="Model residency is unavailable on this connection.";
            }else{
                var rows=await ModelUnload.Residents(ollama,timeout.Token);
                string Name(ResidentMemory r)=>installedModels.FirstOrDefault(m=>OllamaClient.RuntimeModel(m.Id)==r.Name)?.Name??r.Name;
                if(rows.Count==0){
                    if(current.QwenProject&&current.Mode=="agent"){
                        label=ProjectModelLabel+" · loads on send";
                        details="Project mode loads "+ProjectModelLabel+" for each request and releases it afterwards.";
                    }else{
                        label=lastReleaseIdle&&releaseNote!=null?"Unloaded · Ollama idle":"Ollama · idle";
                        details=releaseNote??"No models resident.";
                    }
                }else{
                    var selected=rows.FirstOrDefault(r=>r.Name==OllamaClient.RuntimeModel(current.Model))??rows[0];
                    label=Name(selected)+" · Ollama"+(rows.Count>1?$" (+{rows.Count-1})":"")+"\n"+Allocation(selected);
                    details=string.Join("\n",rows.Select(r=>Name(r)+" · "+Allocation(r)));
                    lastReleaseIdle=false;
                }
            }
        }catch(Exception e){label="Model memory unavailable";details=AdaptiveIntelligence.ClipReason(e.Message);}
        finally{checkingResidency=false;}
        if(!closingWorkspace && version==residencyEpoch&&native==nativeServer&&basalt==basaltEngine&&http==ollama.Http)
            SetResidency(label,details);
    }

    readonly StackPanel agentStrip=new(){Spacing=3,IsVisible=false};
    readonly TextBlock agentPhase=new(){FontSize=14,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap,MaxLines=2};
    readonly TextBlock agentRecent=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,MaxLines=2};
    readonly WrapPanel approvalActions=new(){ItemSpacing=8};
    readonly DispatcherTimer agentClock=new(){Interval=TimeSpan.FromSeconds(1)};
    TaskCompletionSource<bool>? pendingToolReview;
    string? requestedTool,lastToolName,completedTool;
    long toolAt,completedAt;
    readonly Dictionary<string,string> openTools=[];
    void ObserveComposerTool(string id,string name,string phase){
        if(!requestStreaming||current.Mode!="agent")return;
        if(phase is "completed" or "failed" or "cancelled"){
            openTools.Remove(id);
            if(phase=="completed"){completedTool=RunReport.Excerpt(name,110);completedAt=Environment.TickCount64;}
        }else openTools[id]=RunReport.Excerpt(name,110);
        lastToolName=openTools.Count==0?null:string.Join(" + ",openTools.Values.Take(2));
        if(openTools.Count==0&&phase is "completed" or "failed" or "cancelled")SetMiniPhase("Waiting for agent");
        toolAt=Environment.TickCount64;RecordRunProgress();RefreshAgentStrip();
    }
    void ConfigureAgentStrip(){
        agentStrip.Children.Add(agentPhase);agentStrip.Children.Add(projectStats);agentStrip.Children.Add(agentRecent);agentStrip.Children.Add(approvalActions);
        approvalActions.Children.Add(Button("Review request",(_,_)=>pendingToolReview?.TrySetResult(true),"#284345"));
        approvalActions.Children.Add(Button("Decline",(_,_)=>pendingToolReview?.TrySetResult(false)));
        agentClock.Tick+=(_,_)=>RefreshAgentStrip();
        Closed+=(_,_)=>agentClock.Stop();
    }
    static string Age(long tick){
        var seconds=Math.Max(0,(Environment.TickCount64-tick)/1000);
        return seconds<60?$"{seconds}s ago":$"{seconds/60}m {seconds%60}s ago";
    }
    void RefreshAgentStrip(){
        bool visible=current.Mode=="agent"&&(sendingRequest||requestStreaming||activeCheckpoint!=null)||pendingToolReview!=null;
        if(QwenProjectDraft&&!current.FromPhone&&pendingToolReview==null&&requestStreaming&&activeMessage?.Work!=null)visible=false;
        agentStrip.IsVisible=visible;
        if(!visible){agentClock.Stop();return;}
        if(!agentClock.IsEnabled)agentClock.Start();
        RefreshProjectStats();
        bool waiting=pendingToolReview!=null;
        agentPhase.Text=waiting?"Approval needed · "+requestedTool:openTools.Count>0?"Running a tool":miniPhase;
        if(!waiting&&lastToolName!=null)agentPhase.Text+=" · "+lastToolName;
        long last=Math.Max(toolAt,lastRunProgress);
        string progress=last>0?"Last activity "+Age(last):"Starting run";
        if(!waiting&&last>0&&Environment.TickCount64-last>=180000)progress+=" · no recent activity";
        agentRecent.Text=completedTool==null?progress:"Completed "+completedTool+" · "+Age(completedAt)+"  |  "+progress;
        approvalActions.IsVisible=waiting;
    }
    readonly SemaphoreSlim toolReviewQueue=new(1,1);
    Task<ToolApproval> ReviewToolAtComposer(Window dialog,string name,CancellationToken ct)=>ReviewToolAtComposer(dialog,new ToolProposal(name,"{}"),ct);
    async Task<ToolApproval> ReviewToolAtComposer(Window dialog,ToolProposal proposal,CancellationToken ct){
        var chat=current;
        try{await toolReviewQueue.WaitAsync(ct);}
        catch(OperationCanceledException){return ToolApproval.Decline;}
        try{
            if(closingWorkspace||chat!=current||ct.IsCancellationRequested)return ToolApproval.Decline;
            return await PresentToolReview(dialog,proposal,ct);
        }finally{toolReviewQueue.Release();}
    }
    async Task<ToolApproval> PresentToolReview(Window dialog,ToolProposal proposal,CancellationToken ct){
        var name=proposal.Name;
        if(current.Mode!="agent"||!requestStreaming)return await ShowOriginal();
        var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingToolReview=gate;requestedTool=name;approvalWindow=dialog;UpdateRunState();
        using var reg=ct.Register(()=>gate.TrySetResult(false));
        bool approvedRemotely=false;
        var pending=BeginPhoneReview(name,proposal.Arguments,yes=>{
            if(ct.IsCancellationRequested||closingWorkspace||chatChanged()||gate.Task.IsCompleted)return false;
            approvedRemotely=yes;return gate.TrySetResult(yes);
        });
        bool chatChanged()=>pendingToolReview!=gate || approvalWindow!=dialog;
        try{
            NotifyRun(current,activeMessage,"Action needs approval",name);
            if(!await gate.Task||ct.IsCancellationRequested||closingWorkspace)return ToolApproval.Decline;
                    if(approvedRemotely)return ToolApproval.Once;
        }finally{EndPhoneReview(pending);pendingToolReview=null;requestedTool=null;approvalWindow=null;UpdateRunState();}
        return await ShowOriginal();
        async Task<ToolApproval> ShowOriginal(){
            if(ct.IsCancellationRequested||closingWorkspace)return ToolApproval.Decline;
            using var close=ct.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close(ToolApproval.Decline);}));
            return await ShowRunApproval<ToolApproval>(dialog);
        }
    }
}
