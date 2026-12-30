using Avalonia;
using Avalonia.Controls;

namespace LocalDesk;
public sealed partial class MainWindow
{
    async Task ShowPremiumModelDetails()
    {
        if(busy||sendingRequest)return;
        var scoped=current;
        var status=EvidenceText("Checking the selected and loaded model...");
        var detail=EvidenceText("");
        var content=new StackPanel{Spacing=8,Margin=new Thickness(10),Children={status,detail}};
        bool refreshing=false;
        async Task Read(){
            if(refreshing||!ReferenceEquals(current,scoped))return;
            refreshing=true;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            try{
                var snapshot=await ReadModelStatus(timeout.Token);
                if(!ReferenceEquals(current,scoped))return;
                status.Text=$"Requested: {snapshot.Requested}\nLoaded: {snapshot.Loaded}\nLast reply: {snapshot.Last}";
                detail.Text=$"{snapshot.Readiness}\n{snapshot.Pin}";
            }
            catch(Exception e) when (e is IOException or InvalidOperationException or HttpRequestException or OperationCanceledException){
                status.Text="Model status is temporarily unavailable.";detail.Text="";
            }finally{refreshing=false;}
        }
        content.Children.Add(Button("Refresh status",async(_,_)=>await Read()));
        content.Children.Add(Button("Open performance controls",async(_,_)=>{ClosePremiumDock();await ShowModelStatusPanel();}));
        if(!ShowPremiumDock("Model details",content,"Requested and running models")){await ShowModelStatusPanel();return;}
        await Read();
    }
}