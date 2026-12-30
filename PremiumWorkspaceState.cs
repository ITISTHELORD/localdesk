using Avalonia;
using Avalonia.Threading;

namespace LocalDesk;

public sealed record ChatViewBookmark(double OffsetY,bool Follow,int FirstVisible,string? Anchor,double AnchorY,long TouchedUtcTicks);

public sealed partial class MainWindow
{
    bool restoringPremiumView;
    long premiumViewGeneration;
    readonly DispatcherTimer viewSaveTimer=new(){Interval=TimeSpan.FromMilliseconds(850)};

    void ConfigurePremiumWorkspaceMemory()
    {
        viewSaveTimer.Tick+=(_,_)=>{viewSaveTimer.Stop();RememberPremiumView();PersistWorkspace();};
        Closed+=(_,_)=>viewSaveTimer.Stop();
    }

    void RecordPremiumScroll()
    {
        if(restoringPremiumView||changing||closingWorkspace||busy)return;
        viewSaveTimer.Stop();viewSaveTimer.Start();
    }

    void RememberPremiumView()
    {
        if(restoringPremiumView||session==null||!store.Chats.Contains(current)||!double.IsFinite(scroller.Offset.Y))return;
        if(!followChat&&scroller.Viewport.Height<=0)return;
        string? anchor=null;double anchorY=0;
        if(!followChat)
        {
            foreach(var pair in messageCards)
            {
                if(pair.Value.TranslatePoint(new Point(0,0),scroller) is not {} p||
                   p.Y+pair.Value.Bounds.Height<=0||p.Y>=scroller.Viewport.Height)continue;
                if(anchor==null||p.Y<anchorY){anchor=pair.Key;anchorY=p.Y;}
            }
        }
        session.ChatViews[current.Id]=new(Math.Clamp(scroller.Offset.Y,0,1e7),followChat,firstVisibleMessage,anchor,anchorY,DateTime.UtcNow.Ticks);
        foreach(var old in session.ChatViews.OrderByDescending(row=>row.Value?.TouchedUtcTicks??0).Skip(120).Select(row=>row.Key).ToArray())
            session.ChatViews.Remove(old);
    }

    void PreparePremiumChatView(Conversation incoming)
    {
        viewSaveTimer.Stop();RememberPremiumView();
        if(!ReferenceEquals(current,incoming))ClosePremiumDock();
        restoringPremiumView=true; ++premiumViewGeneration; scrollQueued=false;
        followChat=false;
    }

    ChatViewBookmark? GetPremiumView(Conversation chat)
    {
        if(!session.ChatViews.TryGetValue(chat.Id,out var b)||b==null||!double.IsFinite(b.OffsetY)||b.OffsetY<0||
           !double.IsFinite(b.AnchorY)||b.FirstVisible<0)return null;
        return b;
    }

    void RestorePremiumChatView(Conversation chat)
    {
        var b=GetPremiumView(chat); var generation=premiumViewGeneration;
        Dispatcher.UIThread.Post(()=>{
            if(!ReferenceEquals(current,chat)||generation!=premiumViewGeneration)return;
            if(b==null||b.Follow)
            {
                restoringPremiumView=false;
                FollowLatest();
                return;
            }
            double max=Math.Max(0,scroller.Extent.Height-scroller.Viewport.Height);
            scroller.Offset=new Vector(0,Math.Clamp(b.OffsetY,0,max));
            followChat=false;jumpToLatest.IsVisible=true;
            Dispatcher.UIThread.Post(()=>{
                if(!ReferenceEquals(current,chat)||generation!=premiumViewGeneration)return;
                double y=b.OffsetY;
                if(b.Anchor!=null&&messageCards.TryGetValue(b.Anchor,out var view)&&
                    view.TranslatePoint(new Point(0,0),scroller) is {} p&&double.IsFinite(p.Y))
                {
                    var anchored=scroller.Offset.Y+p.Y-b.AnchorY;
                    if(Math.Abs(anchored-b.OffsetY)<=Math.Max(600,b.OffsetY*.35))y=anchored;
                }
                var settledMax=Math.Max(0,scroller.Extent.Height-scroller.Viewport.Height);
                scroller.Offset=new Vector(0,Math.Clamp(y,0,settledMax));
                followChat=false;jumpToLatest.IsVisible=true;restoringPremiumView=false;
            },DispatcherPriority.Background);
        },DispatcherPriority.Background);
    }

    internal async Task CheckPremiumWorkspaceViewUi()
    {
        var kept=current; var viewed=NewConversation();
        try
        {
            for(int i=0;i<45;i++)
                viewed.Messages.Add(new ChatMessage{Role=i%2==0?"user":"assistant",Text=$"Workspace viewport fixture {i}\n\n"+string.Join(" ",Enumerable.Repeat("scroll evidence",34))});
            store.Save(viewed);Show(viewed);
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            var extent=Math.Max(0,scroller.Extent.Height-scroller.Viewport.Height);
            if(extent<300)throw new IOException("Workspace scroll fixture needs overflow.");
            followChat=false;scroller.Offset=new Vector(0,Math.Min(420,extent/2));RememberPremiumView();
            var expected=scroller.Offset.Y; if(GetPremiumView(viewed) is not {Follow:false})throw new IOException("Fixture could not persist a non-following bookmark.");
            if(expected<120)throw new IOException("Workspace scroll fixture could not set the position.");
            Show(kept);
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            Show(viewed);
            await Task.Delay(60); await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            if(followChat||Math.Abs(scroller.Offset.Y-expected)>36)
                throw new IOException($"Chat viewport did not resume: expected {expected:F1}, got {scroller.Offset.Y:F1}.");
        }
        finally
        {
            Show(kept); store.Chats.Remove(viewed); session.ChatViews.Remove(viewed.Id); store.Save();RefreshHistory();
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        }
    }

    static string? PremiumProjectKey(string folder)
    {
        if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder))return null;
        try{return PersistentVectors.Hash(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant());}
        catch(Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    void RememberPremiumProject()
    {
        var key=PremiumProjectKey(current.Project);
        if(key==null||current.BranchFolder!=null||drainingQueue||runningPlan||session.Running!=null)return;
        if(!session.ProjectChats.ContainsKey(key)&&session.ProjectChats.Count>=120)
        {
            string? old=session.ProjectChats.Keys.FirstOrDefault();
            if(old!=null)session.ProjectChats.Remove(old);
        }
        session.ProjectChats[key]=current.Id;
    }
    Conversation? ResumableProjectChat(string folder)
    {
        var key=PremiumProjectKey(folder);
        if(key==null)return null;
        bool Match(Conversation c)=>c.BranchFolder==null&&PremiumProjectKey(c.Project)==key;
        if(session.ProjectChats.TryGetValue(key,out var id)&&store.Chats.FirstOrDefault(c=>c.Id==id&&Match(c)) is {} remembered)return remembered;
        return store.Chats.Where(Match).OrderByDescending(c=>c.Updated).FirstOrDefault();
    }
}

internal static class PremiumWorkspaceMemoryCheck
{
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"workspace-view-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try{
            File.WriteAllText(Path.Combine(dir,"workspace.json"),"{\"ChatId\":\"example\",\"ActivityWidth\":300}");
            var session=WorkspaceSession.Load(dir);
            if(session.ChatViews.Count!=0||session.ProjectChats.Count!=0||session.ChatId!="example")
                throw new IOException("Workspace view defaults mismatch.");
            session.ChatViews["example"]=new(247.5,false,12,"answer2",-18,DateTime.UtcNow.Ticks);
            session.ProjectChats["project-hash"]="example";
            session.DockWidth=418;
            session.Save(dir);
            var next=WorkspaceSession.Load(dir);
            if(!next.ChatViews.TryGetValue("example",out var restored)||restored.OffsetY!=247.5||
               restored.Anchor!="answer2"||restored.AnchorY!=-18||restored.FirstVisible!=12||restored.Follow||
               next.ProjectChats["project-hash"]!="example"||next.DockWidth!=418||next.ActivityWidth!=300)
                throw new IOException("Workspace view did not round-trip.");
        }finally{Directory.Delete(dir,true);}
    }
}
