using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
namespace LocalDesk;
public sealed partial class MainWindow
{
    const int InitialVisibleMessages=36;
    const int OlderMessageBatch=36;
    int firstVisibleMessage;
    Button? olderMessages;
    readonly TextBlock inferenceOverview=new(){FontSize=12,Foreground=Brush("#AFC9BA"),TextWrapping=TextWrapping.Wrap};
    readonly ComboBox quickEffort=new(){ItemsSource=SmartInference.Modes,MinWidth=112};
    readonly Button quickRoute=Button("Auto model: off",null);
    readonly TextBlock libraryOverview=new(){FontSize=11,Foreground=Brush("#A2AAA7"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10,4,0,2)};
    void RenderRecentMessages()
    {
        olderMessages=null;firstVisibleMessage=Math.Max(0,current.Messages.Count-InitialVisibleMessages); if(GetPremiumView(current) is {Follow:false} view)firstVisibleMessage=Math.Clamp(view.FirstVisible,Math.Max(0,current.Messages.Count-180),firstVisibleMessage);
        if(firstVisibleMessage>0)
        {
            olderMessages=Button($"Load earlier messages ({firstVisibleMessage:N0})",(_,_)=>LoadEarlierMessages());
            olderMessages.HorizontalAlignment=HorizontalAlignment.Center;messages.Children.Add(olderMessages);
        }
        foreach(var m in current.Messages.Skip(firstVisibleMessage))AddMessage(m);
    }
    void LoadEarlierMessages()
    {
        if(busy||sendingRequest||firstVisibleMessage<=0||olderMessages==null)return;
        var last=firstVisibleMessage;firstVisibleMessage=Math.Max(0,last-OlderMessageBatch);
        var priorActive=activeMessage;var priorStreaming=streaming;
        var offset=scroller.Offset.Y;var extent=scroller.Extent.Height;
        followChat=false;
        int insertion=1;
        foreach(var m in current.Messages.Skip(firstVisibleMessage).Take(last-firstVisibleMessage))
        {
            AddMessage(m);var card=messages.Children[^1];messages.Children.RemoveAt(messages.Children.Count-1);messages.Children.Insert(insertion++,card);
        }
        activeMessage=priorActive;streaming=priorStreaming;
        if(firstVisibleMessage==0){messages.Children.Remove(olderMessages);olderMessages=null;}
        else olderMessages.Content=$"Load earlier messages ({firstVisibleMessage:N0})";
        Dispatcher.UIThread.Post(()=>{followChat=false;scroller.Offset=new Vector(0,Math.Max(0,offset+scroller.Extent.Height-extent));},DispatcherPriority.Background);
    }
    void RefreshInferenceOverview()
    {
        if (unloadButton != null) unloadButton.IsEnabled = CanUnload;
        writerPage?.UpdateStage();
        var before=changing;changing=true;
        quickEffort.SelectedItem=SmartInference.Modes.Contains(current.EffortMode)?current.EffortMode:"Manual";
        quickRoute.Content=current.AutoRoute?"Auto model: on":"Auto model: off";
        quickRoute.IsEnabled=!busy&&!sendingRequest&&current.Messages.Count==0&&current.AgentSession==null&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;
        quickEffort.IsEnabled=!busy&&!sendingRequest;
        inferenceOverview.Text=$"{current.ContextTokens:N0} context · {current.OutputTokens:N0} output · {(basaltChat==current.Id?(basaltEngine?.Running==true?$"Basalt · {basaltEngine.ResourceProfile} ({basaltEngine.Context:N0})":"Basalt · reload on demand"):ollama.NativeStreaming?"llama.cpp":ollama.Compatible?"Compatible API":"Ollama")}";
        libraryOverview.Text=$"{store.Chats.Count:N0} conversations · {installedModels.Count:N0} models";
        changing=before; RefreshPremiumComposer();
    }
    Control BuildInferenceToolbar()
    {
        quickEffort.SelectionChanged+=(_,_)=>{if(changing||busy||sendingRequest||quickEffort.SelectedItem is not string effort)return;current.EffortMode=effort;Save();RefreshInferenceOverview();};
        quickRoute.Click+=async(_,_)=>{await ToggleAutomaticRouting();RefreshInferenceOverview();};
        ToolTip.SetTip(quickEffort,"Reasoning effort for this chat");
        ToolTip.SetTip(quickRoute,"Automatically choose a model on the first request");
        var toolbar=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var c in new Control[]{quickEffort,quickRoute})
        {c.Margin=new Thickness(0,0,4,2);toolbar.Children.Add(c);}
        return new Border{Background=Brush("#1C2732"),BorderBrush=Brush("#354454"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(5,3),Child=new StackPanel{Spacing=3,Children={toolbar,inferenceOverview}}};
    }
    void AddPlainReply(StackPanel body,ChatMessage message)
    {
        if(message.ArchiveCompletion is {} completion)body.Children.Add(new TextBlock{Text="Investigation · "+completion,FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brush(completion=="Evidence checked"?"#AFC9BA":"#E8C585")});
        if(message.WritingQualityStatus is {} writingStatus)body.Children.Add(new TextBlock{Text="Writing quality: "+writingStatus,FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brush(writingStatus=="Checks passed"?"#AFC9BA":"#E8C585")});
        if(message.AnswerQualityStatus is {} quality)body.Children.Add(new TextBlock{Text="Answer quality: "+quality,FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brush(quality=="Needs attention"?"#E8C585":"#AFC9BA")});
        if(!message.Successful)body.Children.Add(new TextBlock{Text="Incomplete response · "+(message.PauseReason??"Review before relying on it"),FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brush("#E8C585")});
        var answer=string.IsNullOrWhiteSpace(message.Text)?message.Summary??"":message.Text;
        body.Children.Add(RenderMarkdown(answer,ChatTextSize));
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        void Action(string label,EventHandler<Avalonia.Interactivity.RoutedEventArgs> execute){var b=Button(label,execute,"#253340");b.Padding=new Thickness(7,3);b.Margin=new Thickness(0,0,4,2);b.FontSize=12;actions.Children.Add(b);}
        Action("Copy",async(_,_)=>{try{if(Clipboard is {} clipboard){await clipboard.SetTextAsync(answer);status.Text="Response copied.";}}catch(Exception e){status.Text=e.Message;}});
        Action("Read aloud",(_,_)=>ReadAloud(answer));
        Action("Branch",async(_,_)=>await BranchChat(message));
        var index=current.Messages.IndexOf(message);
        if(index>0&&current.Messages[index-1].Role=="user")Action("Try another model",async(_,_)=>await Handoff(message));
        if(message.ArchiveCoverage.Count>0)Action("Archive evidence",async(_,_)=>await ShowArchiveEvidence(message));
        if(message.IntelligenceRoute!=null)Action("Intelligence · "+message.IntelligenceRoute,async(_,_)=>await ShowIntelligenceTrace(message));
        if(message.AnswerRequirements.Count>0||message.CodeVerification!=null||message.ReviewDiagnostics.Count>0)Action("Review details",async(_,_)=>{
            var dlg=UtilityWindow("Answer requirements and verification",760,600);
            var rows=new StackPanel{Margin=new Thickness(20),Spacing=8};
            rows.Children.Add(EvidenceText(message.AnswerQualityStatus??"Coverage review"));
            foreach(var r in message.AnswerRequirements)rows.Children.Add(EvidenceText(r.Status+" — "+r.Description+" "+r.Detail));
            if(message.CodeVerification is {} check)rows.Children.Add(EvidenceText(check.Status+": "+check.Detail));
            if(message.TestVerification is {} testCheck)rows.Children.Add(EvidenceText(testCheck.Status+": "+testCheck.Detail));
            foreach(var d in message.ReviewDiagnostics)rows.Children.Add(EvidenceText(d));
            rows.Children.Add(EvidenceText("Compiler checks never execute generated code. Test behavior requires an approved isolated project run."));
            if(message.CodeVerification is {TestBlocks:>0}){
                var exported=EvidenceText("Export separate production and xUnit projects for a manually configured disposable offline VM. LocalDesk has no validated execution sandbox; compile-only verification. No restore or execution on this PC.");
                rows.Children.Add(exported);
                rows.Children.Add(Button("Prepare isolated test bundle",(_,_)=>{
                    try{var folder=GeneratedTestBundle.Export(store.Root,message.Text);exported.Text="Source-only test bundle saved: "+folder+" (not executed).";}
                    catch(Exception ex){exported.Text=ex.Message;}
                }));
            }
            rows.Children.Add(Button("Close",(_,_)=>dlg.Close()));dlg.Content=new ScrollViewer{Content=rows};await dlg.ShowDialog(this);
        });
        if(message.Diagnostics!=null)Action("Diagnostics",async(_,_)=>await ShowDiagnostics(message.Diagnostics));
        if(message.Artifacts.Count>0)Action("Review files",async(_,_)=>await ReviewResults(message));
        var copy=actions.Children[0];
        actions.Children.RemoveAt(0);actions.MaxWidth=365;
        var more=Popup("More  ▾",actions,"Read aloud, branch or review this reply");
        more.Padding=new Thickness(7,3);more.FontSize=12;
        body.Children.Add(new WrapPanel{Children={copy,more}});
        foreach(var file in message.Artifacts.Where(a=>File.Exists(a.Path)))body.Children.Add(PreviewLink("Preview · "+file.Name,file.Path));
    }
    internal void CheckPremiumWorkspace()
    {
        NewChat();
        var chat=current;
        for(int i=0;i<100;i++)chat.Messages.Add(new ChatMessage{Role=i%2==0?"user":"assistant",Text="Fixture message "+i});
        Show(chat);
        if(messageCards.Count!=InitialVisibleMessages||firstVisibleMessage!=64||olderMessages==null)throw new Exception("Long chat was not rendered in bounded batches.");
        LoadEarlierMessages();
        if(messageCards.Count!=72||firstVisibleMessage!=28||chat.Messages.Count!=100)throw new Exception("Earlier message loading lost history.");
        LoadEarlierMessages();
        if(messageCards.Count!=100||olderMessages!=null||chat.Messages.Count!=100)throw new Exception("Earlier messages were not restored.");
        NewChat();
        var finished=new ChatMessage{Role="assistant",Text="A full completed answer",Summary="A full completed answer",Successful=true};current.Messages.Add(finished);Show(current);
        var body=(StackPanel)((Border)messageCards[finished.Marker]).Child!;
        if(body.Children.OfType<Expander>().Any()||!body.Children.OfType<WrapPanel>().Any(p=>p.Children.OfType<Button>().Any(b=>Equals(b.Content,"Copy"))))throw new Exception("Completed plain reply did not render with streamlined actions.");
        NewChat();quickEffort.SelectedItem="Adaptive";
        if(current.EffortMode!="Adaptive"||new ChatStore(store.Root).Chats.Single(c=>c.Id==current.Id).EffortMode!="Adaptive")throw new Exception("Quick reasoning control was not saved.");
        quickEffort.SelectedItem=AdaptiveIntelligence.Mode;
        if(current.EffortMode!=AdaptiveIntelligence.Mode||new ChatStore(store.Root).Chats.Single(c=>c.Id==current.Id).EffortMode!=AdaptiveIntelligence.Mode)throw new Exception("Intelligent mode was not saved.");
    }
}
