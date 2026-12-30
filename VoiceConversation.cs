using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
public sealed partial class MainWindow
{
    bool voiceConversationActive,voiceConversationContinue;
    async Task ShowVoiceConversation()
    {
        if(busy||sendingRequest||voiceConversationActive||current.Mode!="chat"||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)return;
        if(!preferences.UsePiperVoice||!current.SpeakReplies){status.Text="Enable Piper and spoken replies in Offline voice settings first.";return;}
        if(!string.IsNullOrWhiteSpace(input.Text)||pendingFiles.Count>0||pendingImages.Count>0){status.Text="Finish the current draft before starting voice conversation.";return;}
        var dialog=UtilityWindow("Start voice conversation",650,330);
        dialog.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={EvidenceText("Starts a foreground microphone session. Recording stops after speech followed by silence, or after a short timeout. Review every transcript before sending. After the spoken reply finishes, another recording starts. Close the recording window to end the session. No background listening."),Button("Start voice conversation",(_,_)=>dialog.Close(true)),Button("Cancel",(_,_)=>dialog.Close(false))}};
        if(!await dialog.ShowDialog<bool>(this))return;
        var chat=current;voiceConversationActive=true;StopReading();
        try{
            for(int turn=0;turn<20;turn++)
            {
                if(closingWorkspace||busy||sendingRequest||!ReferenceEquals(chat,current))break;
                voiceConversationContinue=false;await ShowWhisper();
                if(!voiceConversationContinue||closingWorkspace||manuallyStopped)break;
                var wait=System.Diagnostics.Stopwatch.StartNew();
                while(piperPlayback!=null&&wait.Elapsed<TimeSpan.FromMinutes(5)&&!closingWorkspace)await Task.Delay(150);
                if(piperPlayback!=null||closingWorkspace||!ReferenceEquals(chat,current))break;
            }
        }finally{voiceConversationActive=false;voiceConversationContinue=false;ScheduleQueue();}
    }
}
