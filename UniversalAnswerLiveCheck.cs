using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateUniversalAnswerCheck(string directory,IClassicDesktopStyleApplicationLifetime app,bool staged=false){
        string root=Path.Combine(directory,"universal-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        new DeskSettings{RunNotifications=false,LoadModelAtStartup=false,WorkingFolder=root,
            AutoRouteNewChats=false,AutomaticModelHandoff=false,DefaultEffortMode="Manual",IntelligentTeams=false}.Save(root);
        var w=new MainWindow(true,new OllamaClient(),new ChatStore(root)){ShowInTaskbar=false};
        w.Opened+=async(_,_)=>{
            string report=Path.Combine(directory,"universal-answer-live.json");
            try{
                w.NewChat();var chat=w.current;
                chat.Mode="chat";chat.Model=LocalModel.Fast.Id;chat.ContextTokens=16384;chat.OutputTokens=staged?4096:1536;chat.TimeLimitMinutes=3;
                chat.EffortMode="Intelligent";chat.PreferBasalt=false;
                const string q="Write a complete self-contained C# static class Fixture with an Add(int a, int b) method returning their sum. Include error handling for overflow and unit tests in separate fenced C# code blocks.";
                chat.Messages.Add(new ChatMessage{Text=q});chat.Messages.Add(new ChatMessage{Role="assistant",Text=new string('x',33000),Successful=true});
                w.Show(chat);w.input.Text=q.TrimEnd('.');
                await w.Send();
                var result=chat.Messages.Last();
                bool preserved=chat.Messages.Count==4&&chat.Messages[1].Text.Length==33000&&chat.ContextTokens==16384&&chat.OutputTokens==(staged?4096:1536);
                bool passed=preserved&&result.Successful&&result.IntelligenceRoute=="Verified code"&&result.Generation is {Finished:true,Tokens:>0}&&result.AnswerRequirements.Count>=2&&result.CodeVerification!=null&&chat.Activity.Any(a=>a.Text.Contains("Standalone repeated prompt"));
                if(staged)passed=passed&&result.CodeVerification?.Status=="Compiled"&&result.TestVerification?.Status=="Test code compiled"&&result.IntelligenceSteps.Any(s=>s.Stage=="Separate unit tests");
                chat.PreferBasalt=true;chat.BasaltContext=16384;chat.BasaltEffort="low";w.Save();
                var reloaded=new ChatStore(root).Chats.First(c=>c.Id==chat.Id);
                w.Show(reloaded);
                bool persisted=reloaded.PreferBasalt&&w.basaltChat==chat.Id&&w.basaltEffort=="low"&&reloaded.Messages.Last().Generation!=null;
                File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=passed&&persisted,Preserved=preserved,Persisted=persisted,result.Successful,result.IntelligenceRoute,result.Generation,result.CodeVerification,result.TestVerification,result.IntelligenceSteps,result.AnswerRequirements,result.AnswerQualityStatus,result.Diagnostics,result.PauseReason,Activity=chat.Activity},new JsonSerializerOptions{WriteIndented=true}));
                app.Shutdown(passed&&persisted?0:1);
            }catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return w;
    }
}
