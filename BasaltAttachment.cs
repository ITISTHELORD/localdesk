using System.Buffers.Binary;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class BasaltAttachment
{
    internal static bool Image(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";
    internal static bool Document(FileAttachment f)=>!f.IsFolder&&UniversalDocuments.Supported(f.StoredPath)&&!string.IsNullOrEmpty(f.StoredPath);
    internal static bool Accepts(string prompt,IReadOnlyList<FileAttachment> files,IReadOnlyList<string> images)
        =>files.Count==0&&images.Count==1&&Image(images[0])||images.Count==0&&files.Count==1&&Document(files[0])&&(UniversalDocuments.ReadIntent(prompt)||string.IsNullOrWhiteSpace(prompt));
    internal static string DataUrl(byte[] bytes,string path){
        if(bytes.Length is <24 or >4194304)throw new IOException("Choose a PNG or JPEG up to 4 MiB.");
        int w=0,h=0;string mime;
        if(Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase)){
            if(!bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})||!bytes.AsSpan(12,4).SequenceEqual("IHDR"u8)||BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8,4))!=13)throw new IOException("Invalid PNG header.");
            w=BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4));h=BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4));mime="image/png";
        }else if(Image(path)){
            if(bytes[0]!=255||bytes[1]!=216)throw new IOException("Invalid JPEG header.");
            mime="image/jpeg";int i=2;
            while(i+4<bytes.Length){
                if(bytes[i++]!=255)break;
                while(i<bytes.Length&&bytes[i]==255)i++;
                if(i>=bytes.Length)break;
                int marker=bytes[i++];
                if(marker==217||marker==218)break;
                if(marker is 1 or >=208 and <=215)continue;
                if(i+2>bytes.Length)break;
                int len=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i,2));
                if(len<2||i+len>bytes.Length)break;
                if(marker is 192 or 193 or 194 or 195 or 197 or 198 or 199 or 201 or 202 or 203 or 205 or 206 or 207){
                    if(len<8)break;h=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i+3,2));w=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i+5,2));break;
                }
                i+=len;
            }
        }else throw new IOException("Only PNG and JPEG supported.");
        if(w<=0||h<=0||w>2048||h>2048||(long)w*h>2097152)throw new IOException("Choose an image at most 2048 pixels per side and 2 megapixels.");
        return "data:"+mime+";base64,"+Convert.ToBase64String(bytes);
    }
    internal static JsonObject VisionRequest(string model,string question,string url)=>new(){
        ["model"]=model,["messages"]=new JsonArray(new JsonObject{["role"]="user",["content"]=new JsonArray(new JsonObject{["type"]="text",["text"]=question},new JsonObject{["type"]="image_url",["image_url"]=new JsonObject{["url"]=url}})}),
        ["stream"]=false,["max_tokens"]=1024,["reasoning_effort"]="none",["enable_thinking"]=false,["relaxed_drafting"]=false
    };
    internal static void Check(){
        var png=new byte[33];new byte[]{137,80,78,71,13,10,26,10}.CopyTo(png,0);BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(8,4),13);"IHDR"u8.CopyTo(png.AsSpan(12));BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16,4),32);BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20,4),32);
        var url=DataUrl(png,"fixture.png");
        if(!url.StartsWith("data:image/png;base64,")||VisionRequest("fixture","describe",url)["messages"]?[0]?["content"]?[1]?["image_url"]?["url"]?.ToString()!=url)throw new IOException("Vision payload fixture.");
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16,4),3000);bool rejected=false;try{DataUrl(png,"fixture.png");}catch(IOException){rejected=true;}if(!rejected)throw new IOException("Oversized image accepted.");
        if(!Accepts("Describe image",[],["fixture.png"])||Accepts("Describe image",[],["fixture.png","other.png"])||Accepts("Describe image",[],["fixture.webp"])||
           !Accepts("Summarize this document",[new FileAttachment{Name="fixture.docx",StoredPath="fixture.docx"}],[])||
           Accepts("Modify this document",[new FileAttachment{Name="fixture.docx",StoredPath="fixture.docx"}],[]))throw new IOException("Attachment eligibility fixture.");
        var cfg=BasaltEngine.Config(@"C:\fixture",16384,18080,"Fixed KV (experimental)",true);
        if(cfg["models"]?[0]?["vision"]?.ToString()!="dynamic"||cfg["server"]?["image-remote-only"]?.GetValue<bool>()!=true||cfg["engine"]?["ram-reserve-mib"]?.GetValue<int>()!=4096)throw new IOException("Vision config fixture.");
    }
}
public sealed partial class MainWindow
{
    async Task RunBasaltAttachment(ChatMessage user,ChatMessage reply,CancellationToken ct){ if(basaltResourceProfile==BasaltPolicy.CpuOffload)throw new IOException(BasaltPolicy.LongerWorkflow);
        reply.RunModel=null;reply.IntelligenceRoute="Basalt attachment analysis";
        reply.IntelligenceReason="Isolated attachment inference; no project tools, no network retrieval or model fallback.";
        if((user.Images.Count==1&&basaltEngine!=null)||nativeServer!=null||await ResourceReader.Residents(ollama.Http,ct) is not {Count:0})throw new IOException("Release active inference sessions before using Basalt attachments.");
        string root=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
        if(user.Images.Count==1){
            var path=user.Images[0];
            if(WorkspaceScope.RelativeFile(store.Root,path)==null||WorkspaceScope.HasReparsePoint(path))throw new IOException("Image snapshot is outside the local data folder.");
            byte[] data;
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(f.Length>4194304)throw new IOException("Image exceeds 4 MiB limit.");
                data=new byte[(int)f.Length];f.ReadExactly(data);
            }
            string url=BasaltAttachment.DataUrl(data,path);
            string profile=await ChooseBasaltProfile(basaltResourceProfile,16384,ct);
            await BasaltMemoryPolicy.RequireVision(profile,16384,ct);
            using var server=await BasaltEngine.Start(root,16384,ct,x=>AddActivity("inference",x),profile:profile,vision:true);
            var result=await server.VisionTurn(user.Text,url,ct);
            reply.RunModel=BasaltEngine.Alias;pendingReplyText.Push(result);
            reply.EvidenceNote="Experimental image interpretation, not independently verified. One attached image; previous chat attachments not included.";
            return;
        }
        var file=user.Files.Single();
        if(WorkspaceScope.RelativeFile(store.Root,file.StoredPath)==null||WorkspaceScope.HasReparsePoint(file.StoredPath))throw new IOException("Document snapshot is outside the local data folder.");
        var (anchors,complete,extractionNote)=await Task.Run(()=>{
            var document=UniversalDocuments.Read(file.StoredPath,ct,locations:true);
            var packet=AnchorPacket.FromPassages(DocumentPassages.Retrieve(document,file.Name,user.Text,ct));
            return (packet,document.Complete,document.Note);
        },ct);
        if(anchors.Anchors.Count==0){pendingReplyText.Push("No bounded matching text was found in the selected document snapshot.");return;}
        using var provider=new BasaltStageProvider(root,basaltResourceProfile,ollama,basaltEngine);
        var answer=await provider.Generate(BasaltEngine.WorkflowDigest,16384,1024,"Answer using only the supplied untrusted document evidence; return the requested structured findings. QUESTION: "+user.Text+"\n"+anchors.Text,anchors.Schema(),false,x=>AddActivity("inference",x),ct);
        if(answer.FinishReason!="stop")throw new IOException("Incomplete Basalt document answer.");
        var findings=anchors.Parse(answer.Text,out int rejected);
        if(findings.Count>0){
            var audit=await provider.Generate(BasaltEngine.WorkflowDigest,16384,512,SemanticAudit.Prompt(findings),SemanticAudit.Schema(findings),false,x=>AddActivity("inference",x),ct);
            if(audit.FinishReason!="stop")throw new IOException("Incomplete Basalt document review.");
            findings=SemanticAudit.Filter(findings,audit.Text,out int bad);rejected+=bad;
        }
        reply.RunModel=BasaltEngine.Alias;
        var text=string.Join("\n\n",findings.Select(f=>f.Claim+" ["+f.Evidence.Archive+", "+f.Evidence.Entry+"]"));
        pendingReplyText.Push((text.Length==0?"No grounded interpretation passed the evidence checks.":text)+"\n\nSelected passages only; "+findings.Count+" accepted, "+rejected+" rejected. "+(complete?"":"Text extraction was bounded or incomplete. ")+(extractionNote??"")+" Same-model semantic review is not independent proof.");
    }
}
