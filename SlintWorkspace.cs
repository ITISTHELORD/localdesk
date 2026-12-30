using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
namespace LocalDesk;

internal sealed record ShellLine(string Role,string Text);
internal sealed record ShellRequest(string Area,string Project,string Title,string Model,
    string Draft,string Writing,ShellLine[] Messages);

public sealed partial class MainWindow
{
    ShellRequest? slintRequest;
    string? slintOutput;
    bool checkSlint;

    internal static MainWindow FromSlint(string id,bool fixture)
    {
        if(id.Length!=32||!id.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid workspace ID");
        var root=fixture ? Path.Combine(Environment.CurrentDirectory,"demo") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalDeskSlint");
        var exchange=Path.Combine(root,"bridge",id);
        var path=Path.Combine(exchange,"request.json");
        if(new FileInfo(path).Length>12*1024*1024)throw new IOException("Request too large");
        var request=JsonSerializer.Deserialize<ShellRequest>(File.ReadAllText(path))??throw new InvalidDataException();
        var store=new ChatStore(Path.Combine(root,"workspaces"));
        var win=new MainWindow(fixture,new OllamaClient(),store) {
            slintRequest=request, slintOutput=Path.Combine(exchange,"result.json"),
            checkSlint=fixture,ShowInTaskbar=!fixture,ShowActivated=!fixture,
            Title="LocalDesk 2.4.1   /   Advanced workspace"
        };
        win.Closed+=(_,_)=>win.ExportSlintResult();
        return win;
    }

    void ExportSlintResult()
    {
        if(slintOutput==null||slintRequest==null)return;
        try{
            var input=slintRequest;
            var chat=handoffChat;
            var appended=chat==null?Array.Empty<ShellLine>():chat.Messages.Skip(startingCount)
                .Where(m=>m.Role is "user" or "assistant").Select(m=>new ShellLine(m.Role,m.Text)).ToArray();
            var writing=(input.Area=="studio"&&writerPage!=null)?writerPage.Brief.Text??"":"";
            var result=new { Area=input.Area, Messages=appended,
                Writing=writing!=input.Writing?writing:"", Chat=chat?.Id??"",
                Draft=chat?.Draft??"", Check=slintVerified };
            File.WriteAllText(slintOutput+".tmp",JsonSerializer.Serialize(result));
            File.Move(slintOutput+".tmp",slintOutput,true);
        }catch(Exception e){System.Diagnostics.Trace.WriteLine(e.Message);}
    }
    Conversation? handoffChat;
    int startingCount;
    bool slintVerified;
    async Task BeginFromSlint()
    {
        if(slintRequest==null)return;
        var req=slintRequest;
        try{
            bool attached=req.Area is "agent" or "continue" or "project" or "search" or "research" or "specialist" or "mcp" or "documents" or "sources" or "studio" or "compare";
            if(attached){
                var folder=string.IsNullOrEmpty(req.Project)?"":Path.GetFullPath(req.Project);
                if(folder!=""&&!Directory.Exists(folder))throw new IOException("Project unavailable. Reopen it from LocalDesk.");
                var chat=new Conversation {
                    Title=string.IsNullOrWhiteSpace(req.Title)?"LocalDesk task":req.Title,
                    Project=folder,
                    Mode=req.Area is "agent" or "project" or "mcp" or "specialist"?"agent":"chat",
                    ReviewBeforeChanges=true, AllowWebSearch=false, AutoRoute=false,
                    Model=string.IsNullOrWhiteSpace(req.Model)?preferences.DefaultModel??LocalModel.Fast.Id:req.Model,
                    Draft=req.Draft??""
                };
                foreach(var line in req.Messages.TakeLast(100))
                    if(line.Role is "user" or "assistant")
                        chat.Messages.Add(new ChatMessage{Role=line.Role,Text=line.Text});
                startingCount=chat.Messages.Count;
                handoffChat=chat;
                store.Chats.Insert(0,chat);store.Save();Show(chat);RefreshHistory();
            }
            if(checkSlint){
                slintVerified=handoffChat!=null && current==handoffChat && current.Mode=="agent" &&
                    current.ReviewBeforeChanges && !current.AllowWebSearch && input.Text==req.Draft &&
                    current.Messages.Count==req.Messages.Length && current.Project==req.Project;
                current.Messages.Add(new ChatMessage{Role="assistant",Text="Workspace round trip verified."});
                Dispatcher.UIThread.Post(Close);return;
            }
            if(req.Area is "agent" or "continue" or "studio" or "compare" or "models" or "basalt" or "specialist"){
                await RefreshModels();
                StartResidency();
            }
            switch(req.Area){
                case "agent":case "continue":
                    status.Text="Draft ready. Review it and press Send when ready. Close this workspace to return replies to LocalDesk.";input.Focus();break;
                case "studio":
                    await ShowWriterWorkspace();
                    if(writerPage!=null&&req.Writing.Length>0)writerPage.Brief.Text=req.Writing;
                    break;
                case "compare":await CompareModels();break;
                case "commands":await ShowCommands();break;
                case "settings":await Preferences();break;
                case "models":await ManageModels();break;
                case "llama":await ShowNativeLlama();break;
                case "basalt":await ShowBasalt();break;
                case "quality":await ShowQualityBenchmark();break;
                case "storage":await ShowModelStatusPanel();break;
                case "project":await ShowProjectProfile();break;
                case "search":await ShowProjectSearch();break;
                case "research":await ShowResearchWorkflow();break;
                case "notebook":await ShowResearchNotebook();break;
                case "documents":await AskDocuments();break;
                case "sources":await ShowSources();break;
                case "prompts":await ShowPromptLibrary();break;
                case "specialist":await ShowSpecialists();break;
                case "queue":ShowQueue();break;
                case "voice":await ShowVoiceConversation();break;
                case "images":await ShowComfyWorkspace();break;
                case "skills":await ShowSkillLibrary();break;
                case "mcp":await ShowProjectTools();break;
                case "recovery":await ShowUnifiedActivitySection("Recovery");break;
                case "resources":await ShowPerformanceCenter();break;
                case "continuity":await ShowManuscriptContinuity();break;
                default:await ShowFeatureHub();break;
            }
        }catch(Exception ex){
            status.Text="Workspace could not open. "+ex.Message;
            if(checkSlint)Dispatcher.UIThread.Post(Close);
        }
    }
}