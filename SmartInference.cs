using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
internal static class SmartInference
{
    internal static readonly string[] Modes=["Manual","Adaptive","Fast","Thorough","Intelligent"];
    internal static bool Complex(string prompt,bool agent,bool attachments)=>agent||attachments||prompt.Length>650||
        Regex.IsMatch(prompt,@"\b(debug|refactor|implement|architecture|architect|prove|derive|analy[sz]e|compare|reason|audit|optim[isz]e|diagnose|calculate|design|plan|evaluate|verify|explain why)\b",RegexOptions.IgnoreCase);
    internal static bool Think(string mode,bool manual,bool supported,string prompt,bool agent,bool attachments)
        =>supported&&(mode switch{"Fast"=>false,"Thorough"=>true,"Adaptive"=>Complex(prompt,agent,attachments),"Intelligent"=>AdaptiveIntelligence.Decide(prompt,agent,attachments,false,false).Route!="Fast",_=>manual});
    internal static int FirstContext(string mode,int maximum,int output,string prompt,bool agent,bool attachments)
    {
        if(mode!="Adaptive"||agent||attachments||Complex(prompt,agent,attachments))return maximum;
        var needed=(long)output+1024+Math.Max(2048,(long)prompt.Length/2+512);
        return new[]{4096,8192,16384,32768,65536,131072,262144}.FirstOrDefault(n=>n>=needed&&n<=maximum,maximum);
    }
    internal static void Check()
    {
        if(Think("Adaptive",true,true,"Hello",false,false)||!Think("Adaptive",false,true,"Debug this issue",false,false)||
           Think("Thorough",true,false,"Test",true,true)||!Think("Manual",true,true,"Hi",false,false)||
           FirstContext("Adaptive",32768,1024,"Hello",false,false)!=4096||
           FirstContext("Adaptive",32768,8192,"Hello",false,false)!=16384||
           FirstContext("Adaptive",32768,1024,"Hi",false,true)!=32768)throw new Exception("Adaptive inference checks failed.");
    }
}
public sealed partial class MainWindow
{
    async Task ShowSmartInference()
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Intelligent inference",700,510);
        var mode=new ComboBox{ItemsSource=SmartInference.Modes,SelectedItem=SmartInference.Modes.Contains(current.EffortMode)?current.EffortMode:"Manual"};
        var remember=new CheckBox{Content="Use selected effort for new chats",IsChecked=preferences.DefaultEffortMode==current.EffortMode};
        var note=EvidenceText("Manual follows the Thinking toggle. Adaptive uses reasoning for complex or project requests, and may choose a smaller context on the first simple text-only chat request. Fast skips supported thinking; Thorough enables it. Intelligent adds bounded escalation and optional specialist teams (see Adaptive intelligence policy). Existing context is never reduced mid-chat, and the configured output limit is preserved. These are heuristics, not an intelligence score.");
        var routing=new ComboBox{ItemsSource=new[]{"Balanced","Speed","Quality"},SelectedItem=preferences.RoutingStrategy};
        var escalate=new CheckBox{Content="Retry an empty reply once using a different reasoning setting",IsChecked=current.EscalateChat};
        var save=Button("Apply",(_,_)=>{current.EffortMode=mode.SelectedItem as string??"Manual";current.EscalateChat=escalate.IsChecked==true;preferences.RoutingStrategy=routing.SelectedItem as string??"Balanced";preferences.Save(store.Root);if(remember.IsChecked==true){preferences.DefaultEffortMode=current.EffortMode;preferences.Save(store.Root);}Save();dlg.Close();});
        dlg.Content=new StackPanel{Margin=new Thickness(22),Spacing=12,Children={note,mode,remember,escalate,EvidenceText("Automatic model selection strategy"),routing,save,Button("Cancel",(_,_)=>dlg.Close())}};
        await dlg.ShowDialog(this);
    }
    void AllocateFirstContext(string prompt)
    {
        if(current.Messages.Count!=0||current.AgentSession!=null||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)return;
        int target=SmartInference.FirstContext(current.EffortMode,current.ContextTokens,current.OutputTokens,prompt,current.Mode=="agent",pendingImages.Count>0||pendingFiles.Count>0);
        if(target>=current.ContextTokens)return;
        CaptureDraft();current.ContextTokens=target;loadedModel=null;Show(current);Save();
        AddActivity("inference",$"Adaptive first-request context: {target:N0} tokens; output limit unchanged. Increase context manually for longer follow-ups.");
    }
}
