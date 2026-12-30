using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateBasaltFallbackCheck(string directory,string settingsRoot,IClassicDesktopStyleApplicationLifetime app){
        string root=Path.Combine(directory,"fallback-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source=DeskSettings.Load(settingsRoot);
        // Only model-fit settings; no real chat data or user prompts enter the fixture.
        var settings=new DeskSettings{Benchmarks=source.Benchmarks,QualityBenchmarks=source.QualityBenchmarks,
            ModelRamGiB=source.ModelRamGiB,ModelVramGiB=source.ModelVramGiB,
            RunNotifications=false,LoadModelAtStartup=false,WorkingFolder=root,
            BasaltResourcePolicy="Automatic",AutoRouteNewChats=false,AutomaticModelHandoff=false,
            DefaultEffortMode="Manual",IntelligentTeams=false};
        settings.Save(root);
        var w=new MainWindow(true,new OllamaClient(),new ChatStore(root)){ShowInTaskbar=false};
        w.Opened+=async(_,_)=>{
            string report=Path.Combine(directory,"basalt-fallback-live.json");
            try{
                w.NewChat();var chat=w.current;
                chat.Mode="chat";chat.Model=LocalModel.Fast.Id;chat.ContextTokens=61440;chat.OutputTokens=21504;chat.TimeLimitMinutes=3;
                const string q="Write exactly the token LOCALDESK_FALLBACK_4729, with no punctuation or explanation. This is a standalone local inference reliability benchmark; the output must contain only that token.";
                chat.Messages.Add(new ChatMessage{Text=q});
                chat.Messages.Add(new ChatMessage{Role="assistant",Text=new string('x',33000),Successful=true});
                w.Show(chat);
                w.basaltChat=chat.Id;w.basaltLastFailure="Synthetic KV allocation failure for fallback validation.";
                w.basaltRetryAfter=DateTime.UtcNow.AddMinutes(5);
                w.input.Text=q.TrimEnd('.');
                await w.Send();
                var result=chat.Messages.Last();
                bool preserved=chat.Messages.Count==4&&chat.Messages[1].Text.Length==33000&&chat.ContextTokens==61440&&chat.OutputTokens==21504&&chat.TimeLimitMinutes==3;
                bool passed=preserved&&result.Successful&&result.IntelligenceRoute=="Basalt automatic fallback"&&result.Text.Trim()=="LOCALDESK_FALLBACK_4729"&&chat.Activity.Any(a=>a.Text.Contains("Standalone repeated prompt"));
                File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=passed,Preserved=preserved,result.Text,result.Successful,result.IntelligenceRoute,result.RunModel,result.Generation,result.Diagnostics,result.PauseReason,Activity=chat.Activity},new JsonSerializerOptions{WriteIndented=true}));
                app.Shutdown(passed?0:1);
            }catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return w;
    }
}
