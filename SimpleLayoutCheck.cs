using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CheckSimpleLayout(string directory,IClassicDesktopStyleApplicationLifetime app){
        var root=Path.Combine(directory,Guid.NewGuid().ToString("N"));
        var data=new ChatStore(root);
        new DeskSettings{WorkingFolder=root,RunNotifications=false,StartInAgent=false}.Save(root);
        var w=new MainWindow(true,new OllamaClient(new WorkspaceCheckModel()),data){ShowInTaskbar=false,ShowActivated=false,Width=1250,Height=800};
        w.Opened+=async(_,_)=>{
            try{
                await Task.Delay(400);
                void SaveFrame(string id){
                    w.UpdateLayout();
                    using var png=new RenderTargetBitmap(new PixelSize((int)w.ClientSize.Width,(int)w.ClientSize.Height));
                    png.Render((Visual)w.Content!);png.Save(Path.Combine(directory,id+".png"),new PngBitmapEncoderOptions());
                }
                Require(!w.ActivityPanel.IsVisible,"Unexpected activity pane");
                SaveFrame("start");
                var folder=Directory.CreateDirectory(Path.Combine(directory,"LocalWeather"+Guid.NewGuid().ToString("N")[..4])).FullName;
                var chat=w.current;
                chat.Title="Compare the forecast views";
                chat.Project=folder;chat.Mode="agent";chat.QwenProject=true;
                chat.Messages.Add(new(){Text="Compare the daily and weekly views in the weather app."});
                chat.Messages.Add(new(){Role="assistant",Text="The daily view shows hourly changes. The weekly view uses a compact forecast card for each day.\n\nBoth use the same temperature formatter in **Forecast.cs**.",Summary="Read only",ReadOnlyAudit=true,Successful=true,ProjectUsed=folder,RunModel=Qwen4BasaltPreset.Alias});
                chat.Messages.Add(new(){Text="Which one uses the smaller cards?"});
                chat.Messages.Add(new(){Role="assistant",Text="The weekly view uses the smaller cards.",Summary="Read only",ReadOnlyAudit=true,Successful=true,ProjectUsed=folder,RunModel=Qwen4BasaltPreset.Alias});
                w.RefreshHistory();w.Show(chat);w.input.Text="What else do they share?";
                w.status.Text="Ready";
                await Task.Delay(240);
                SaveFrame("chat");
                Require(w.scopeHint.Text=="Read-only request","Read-only hint");
                w.input.Text="Update the heading in README.md";
                await Task.Delay(130);
                Require(w.scopeHint.Text=="Edit in copy","Edit hint");
                foreach(var button in new[]{w.toolsMenu,w.composeMenu,w.folderMenu}){
                    var flyout=(Flyout)button.Flyout!;
                    flyout.ShowAt(button);await Task.Delay(150);
                    Require(flyout.IsOpen&&((Control)flyout.Content!).Bounds.Width>50,"Menu failed "+button.Content);
                    flyout.Hide();await Task.Delay(125);
                }
                w.Width=1080;w.Height=650;w.ToggleActivity();await Task.Delay(300);SaveFrame("small");
                Require(w.ActivityPanel.IsVisible&&w.send.Bounds.Width>60&&w.input.Bounds.Width>320,"Small layout blocked composer");
                w.ToggleActivity();w.SetBusy(true);
                Require(w.stop.IsVisible&&!w.send.IsVisible,"Stop unavailable");
                w.SetBusy(false);
                File.WriteAllText(Path.Combine(folder,"README.md"),"# Example");
                var extra=Enumerable.Range(1,8).Select(i=>Path.Combine(folder,$"View{i}.txt")).ToArray();
                foreach(var f in extra)File.WriteAllText(f,"Forecast "+Path.GetFileName(f));
                w.AttachQwenFiles(extra);
                Require(w.qwenExcerpts.Count==8,"Dropped reference limit");
                var samples=await w.PrepareAttachedFiles("Which forecast files?",w.qwenExcerpts.ToArray(),CancellationToken.None);
                Require(samples.Files.Length==8&&samples.Files.All(e=>e.Preview.Contains("Forecast")),"Reference preparation");
                if(NanoSession.Available()){
                    await w.SwitchModel(NanoSession.Id);
                    Require(w.current.QwenProject&&w.current.NanoProject&&!w.current.GlimmerProject&&
                        ((LocalModel?)w.model.SelectedItem)?.Id==NanoSession.Id&&w.qwenExcerpts.Count==8,"Nano selection or attachments lost");
                }
                w.sendingRequest=true;await w.BeginWorkCopy();w.sendingRequest=false;await Task.Delay(300);
                Require(w.qwenExcerpts.Count==8,"Dropped references lost");
                w.ClearQwenExcerpts();await Task.Delay(100);
                Require(w.current.AutonomousCopy&&w.current.QwenProject&&w.current.Project!=folder&&w.current.Messages.Count==4&&
                    w.input.Text=="Update the heading in README.md"&&w.compareCopy.IsVisible&&w.compareCopy.IsEnabled&&
                    File.ReadAllText(Path.Combine(w.current.Project,"README.md"))=="# Example","Copy, draft or history was lost");
                SaveFrame("copy");
                if(NanoSession.Available()){
                    Require(w.current.NanoProject&&w.current.UseRepositoryContext&&ProjectEngine.Alias(w.current)==NanoSession.Alias,"Nano copy routing failed");
                    var restored=System.Text.Json.JsonSerializer.Deserialize<Conversation>(System.Text.Json.JsonSerializer.Serialize(w.current))!;
                    Require(restored.QwenProject&&restored.AutonomousCopy&&ProjectEngine.ModelId(restored)==NanoSession.Id&&
                        ((LocalModel?)w.model.SelectedItem)?.Id==NanoSession.Id,"Nano selection did not persist");
                    await Task.Delay(150);SaveFrame("nano");
                    await w.SwitchModel(QwenProjectSession.Id);
                    Require(!w.current.NanoProject&&!w.current.GlimmerProject&&ProjectEngine.ModelId(w.current)==QwenProjectSession.Id,"Nano to Qwen failed");
                    await w.SwitchModel(NanoSession.Id);
                }
                if(GlimmerBasalt24.Available()){
                    await w.SwitchModel(GlimmerBasalt24.Id);await Task.Delay(150);
                    Require(w.current.GlimmerProject&&!w.current.OraProject&&ProjectRuntime24.Context(w.current)==65536&&((LocalModel?)w.model.SelectedItem)?.Id==GlimmerBasalt24.Id,"STQ selection failed");
                    w.current.UsePi24=true;w.current.DFlash24=true;w.Save();
                    var c24=System.Text.Json.JsonSerializer.Deserialize<Conversation>(System.Text.Json.JsonSerializer.Serialize(w.current))!;
                    Require(c24.UsePi24&&c24.DFlash24&&ProjectEngine.ModelId(c24)==GlimmerBasalt24.Id,"Workflow preferences lost");
                    w.current.UsePi24=false;w.current.DFlash24=false;
                }
                if(GlimmerSession.Available()){
                    await w.SwitchModel(GlimmerSession.Id);await Task.Delay(150);
                    Require(!w.current.NanoProject&&w.current.GlimmerProject&&w.current.OraProject&&w.current.QwenProject&&((LocalModel?)w.model.SelectedItem)?.Id==GlimmerSession.Id,"Glimmer selection lost");
                    w.current.LastCopyBuild=new CopyBuildNote("Forecast.csproj",0,2,["Forecast.cs"],["CS0029"],DateTimeOffset.Now);
                    w.BeginSpeed();w.UpdateSpeed(new(21,210,false,true));w.UpdateSpeed(new(25,250,false,true));w.status.Text="Build passed · Forecast.csproj";await Task.Delay(130);SaveFrame("glimmer");
                    if(Qwen4BasaltPreset.Available()){await w.SwitchModel(QwenProjectSession.Id);Require(!w.current.GlimmerProject,"Switch back to Qwen failed");}
                }
                await w.CheckRetryUi(SaveFrame,folder);
            if(GlimmerSession.Available()&&PiProject.Available){
                var earlier=w.current;
                w.preferences.DefaultOraWorkflow=true;
                w.preferences.Save(root);
                Require(DeskSettings.Load(root).DefaultOraWorkflow,"Ora preference not saved");
                w.NewChat();
                var fresh=w.current;
                Require(fresh!=earlier&&fresh.Mode=="agent"&&fresh.UsePi24&&fresh.DFlash24&&fresh.QwenProject&&fresh.GlimmerProject&&fresh.OraProject&&!fresh.AutoRoute&&
                    ((LocalModel?)w.model.SelectedItem)?.Id==GlimmerSession.Id&&fresh.Project.Length==0,"New chat did not select Ora/DFlash/Pi");
                Require(w.ShownModel(fresh)=="Glimmer Ora"&&w.ComposerRequestedLabel().StartsWith("Glimmer Ora"),"Command centre model fallback");
                Require(DesktopWorkflow.ModelName(new(){Mode="agent",QwenProject=true,GlimmerProject=true})=="Glimmer STQ"&&
                    DesktopWorkflow.ModelName(new(){Mode="agent",QwenProject=true,NanoProject=true})=="Mistral 5 Nano"&&
                    DesktopWorkflow.ModelName(new(){Mode="agent",QwenProject=true})=="Qwen4 35B","Project label selection");
                Require(new ChatStore(root).Chats.Single(c=>c.Id==fresh.Id).DFlash24,"New chat preferences were not saved");
                var copySource=new Conversation{Project=folder};
                DesktopWorkflow.Apply(copySource);
                var replica=WorkingCopy.Create(copySource,root,CancellationToken.None);
                Require(replica.OraProject&&replica.UsePi24&&replica.DFlash24&&replica.AutonomousCopy,"Copy lost Ora workflow");
                w.fixtureSession=new((h,edits,n)=>{
                    var pending=w.current.Messages.Last();
                    var panel=(StackPanel)((Border)w.messageCards[pending.Marker]).Child!;
                    Require(((TextBlock)panel.Children.First()).Text!.Contains("Glimmer Ora")&&!edits,"Wrong live reply label");
                    return new("Confirmed",[]);
                });
                w.input.Text="What is ten minus three?";
                await w.Send();
                var msg=fresh.Messages.Last();
                Require(w.fixtureSession.Calls==1&&msg.Successful&&msg.RunModel==GlimmerSession.Alias&&!msg.UsedDFlash&&msg.ProjectUsed==null,"No-folder reply failed "+w.status.Text);
                w.fixtureSession=null;
                w.Show(earlier);w.Show(fresh);
                var panel=(StackPanel)((Border)w.messageCards[msg.Marker]).Child!;
                Require(((TextBlock)panel.Children.First()).Text!.Contains("Glimmer Ora"),"Wrong restored reply header");
                SaveFrame("defaults");
                Require(DesktopWorkflow.Heading(new(){Role="assistant",RunModel=GlimmerSession.Alias,UsedDFlash=true,UsedPi=true}).EndsWith("DFlash · Pi"),"Missing active flags");
                Require(DesktopWorkflow.Heading(new(){Role="assistant",RunModel=GlimmerBasalt24.Alias}).Contains("Glimmer STQ"),"Missing STQ");
                var explicitChoice=w.NewConversation(new SavedProject{Folder=folder,Model=LocalModel.Fast.Id});
                Require(!explicitChoice.QwenProject,"Saved project override lost");
                File.WriteAllText(Path.Combine(directory,"defaults-result.txt"),"PASS defaults, folderless chat, live and restored labels, copy settings, explicit project model");
            }
            var graph=KreaTurbo.Create("fixture",1024,768,406002933);
            Require(ComfyWorkspaceClient.ParseWorkflow(graph.ToJsonString()).Count==9,"Krea workflow missing nodes");
            File.WriteAllText(Path.Combine(directory,"krea-check.json"),graph.ToJsonString());
                File.WriteAllText(Path.Combine(directory,"simple-result.txt"),"PASS automatic steps, progress, multi-file restore, legacy resume, changed file stop, fresh question, clarification, search scope, exact CRLF correction, "+(NanoSession.Available()?"Nano picker, persistence, Qwen switch, ":"")+"working copy transfer, review, draft, history, composer, project scope, 3 menus, activity, Stop and narrow layout");
                app.Shutdown(0);
            }catch(Exception e){File.WriteAllText(Path.Combine(directory,"simple-result.txt"),e.ToString());app.Shutdown(1);}
        };
        return w;
    }
}