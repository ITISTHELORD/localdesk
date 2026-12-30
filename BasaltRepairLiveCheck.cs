using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateBasaltRepairCheck(string fixture,string directory,IClassicDesktopStyleApplicationLifetime app){
        string root=Path.Combine(directory,"repair-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var input=JsonSerializer.Deserialize<RepairFixture>(File.ReadAllText(fixture))??throw new IOException("Fixture missing.");
        var settings=input.Settings;
        settings.RunNotifications=false;settings.LoadModelAtStartup=false;settings.ServerOrigin=null;settings.CompatibleServer=false;settings.WorkingFolder=root;
        settings.Save(root);
        var w=new MainWindow(true,new OllamaClient(),new ChatStore(root)){ShowInTaskbar=false};
        w.Opened+=async(_,_)=>{
            string report=Path.Combine(directory,"basalt-targeted-live.json");
            try{
                using var time=new CancellationTokenSource(TimeSpan.FromMinutes(4));
                var before=ChatAnswerChecks.Coverage(input.Question,input.Draft);
                var compile=await ChatAnswerChecks.Compile(input.Question,input.Draft,time.Token);
                var message=new ChatMessage{Role="assistant",RunModel=BasaltEngine.Alias};
                var result=await w.ReviewBasaltDraft(input.Question,input.Draft,5461,message,time.Token);
                File.WriteAllText(report,JsonSerializer.Serialize(new{Before=before,BeforeCompile=compile,After=message.AnswerRequirements,AfterCompile=message.CodeVerification,message.AnswerQualityStatus,message.ReviewDiagnostics,message.IntelligenceSteps,Answer=result,Activity=w.current.Activity},new JsonSerializerOptions{WriteIndented=true}));
                app.Shutdown(0);
            }catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return w;
    }
    sealed record RepairFixture(string Question,string Draft,DeskSettings Settings);
}
