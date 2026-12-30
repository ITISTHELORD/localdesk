namespace LocalDesk;
internal static class RecommendedDefaults
{
    internal const int Version=1;
    internal static void Apply(DeskSettings s)
    {
        s.DefaultEffortMode="Intelligent";s.AutoRouteNewChats=true;s.AutomaticModelHandoff=true;
        s.IntelligentTeams=true;s.RoutingStrategy="Balanced";
        s.DefaultCollaborationMode="Collaborative";s.DefaultPeerReview=true;s.DefaultTestReview=true;
        s.DefaultEscalateRepair=true;s.DefaultEscalateChat=true;
        s.RecommendedDefaultsVersion=Version;
    }
    internal static void ApplyChat(Conversation chat,DeskSettings s,IReadOnlyCollection<LocalModel> installed,bool local,bool catalogKnown)
    {
        chat.EffortMode=SmartInference.Modes.Contains(s.DefaultEffortMode)?s.DefaultEffortMode:"Manual";
        chat.AutoRoute=local&&s.AutoRouteNewChats&&chat.Messages.Count==0&&chat.AgentSession==null;
        chat.EscalateRepair=s.DefaultEscalateRepair;chat.EscalateChat=s.DefaultEscalateChat;
        bool Available(string tag)=>!catalogKnown||installed.Any(m=>m.Id==tag);
        chat.PeerReviewerModel=local&&s.DefaultPeerReview&&Available(LocalModel.Gemma.Id)?LocalModel.Gemma.Id:null;
        chat.TestSpecialistModel=local&&s.DefaultTestReview&&Available(LocalModel.Fast.Id)?LocalModel.Fast.Id:null;
        chat.CollaborationMode=local&&(chat.PeerReviewerModel!=null||chat.TestSpecialistModel!=null)&&AgentDiscussion.Modes.Contains(s.DefaultCollaborationMode)?s.DefaultCollaborationMode:"Off";
    }
    internal static void Check(string root)
    {
        var folder=Path.Combine(root,"recommended-defaults-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"settings.json");
        File.WriteAllText(path,"""{"DefaultEffortMode":"Manual","AutoRouteNewChats":false,"AutomaticModelHandoff":false,"ModelKeepAliveMinutes":17,"Profiles":{"qwen3.5:9b-q5km":{"Context":65536,"Output":19456,"Thinking":true}}}""");
        var settings=DeskSettings.Load(folder);
        if(settings.DefaultEffortMode!="Intelligent"||!settings.AutoRouteNewChats||!settings.AutomaticModelHandoff||settings.DefaultCollaborationMode!="Collaborative"||settings.ModelKeepAliveMinutes!=17||settings.Profiles[LocalModel.Fast.Id].Context!=65536||!File.Exists(path+".before-recommended-defaults"))throw new Exception("Recommended defaults migration failed.");
        var chat=new Conversation();ApplyChat(chat,settings,[LocalModel.Fast,LocalModel.Gemma],true,true);
        if(chat.EffortMode!="Intelligent"||!chat.AutoRoute||chat.PeerReviewerModel!=LocalModel.Gemma.Id||chat.TestSpecialistModel!=LocalModel.Fast.Id||!chat.EscalateRepair||chat.CollaborationMode!="Collaborative")throw new Exception("Recommended new chat defaults failed.");
        ApplyChat(chat,settings,[LocalModel.Fast],true,true);if(chat.PeerReviewerModel!=null||chat.TestSpecialistModel!=LocalModel.Fast.Id)throw new Exception("Unavailable reviewer was selected.");
        ApplyChat(chat,settings,[],false,true);if(chat.AutoRoute||chat.PeerReviewerModel!=null||chat.TestSpecialistModel!=null||chat.CollaborationMode!="Off")throw new Exception("Local defaults applied to remote endpoint.");
        settings.AutoRouteNewChats=false;settings.AutomaticModelHandoff=false;settings.DefaultEffortMode="Manual";settings.DefaultCollaborationMode="Off";settings.Save(folder);
        settings=DeskSettings.Load(folder);if(settings.AutoRouteNewChats||settings.AutomaticModelHandoff||settings.DefaultEffortMode!="Manual"||settings.DefaultCollaborationMode!="Off")throw new Exception("User overrides did not persist.");
    }
}
