using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LocalDesk;

internal static class AnswerEvidenceChecks
{
    internal static void Run(string root,CancellationToken ct)
    {
        var isolated=Path.Combine(root,"answer-evidence-"+Guid.NewGuid().ToString("N"));
        var data=Directory.CreateDirectory(Path.Combine(isolated,"data")).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(isolated,"chapters")).FullName;
        var other=Directory.CreateDirectory(Path.Combine(isolated,"outside")).FullName;
        string Ch(int n)=>Path.Combine(folder,$"Chapter {n}.txt");
        void Require(bool ok,string message){if(!ok)throw new IOException("Answer evidence: "+message);}
        try{
            for(int i=1;i<=6;i++)File.WriteAllText(Ch(i),i==1?"\nWe named the ship Lir.":i==3?"She read the name Llyr on its hull.":$"Chapter {i}. Lirion was a place, not a ship.");
            var unapproved=Path.Combine(other,"Chapter 1.txt");File.WriteAllText(unapproved,"Unapproved scope.");
            var db=new EvidenceLibrary(data,isolated);db.Add(folder);db.Refresh(folder,ct);
            var anchors=new EvidenceIndex([UniversalDocuments.Read(Ch(1),ct)]);
            var original=anchors.Search("Lir").Single().Reference;
            var exact=AnswerEvidence.Resolve(original,[unapproved,Ch(1)],ct);
            Require(exact.Status=="Verified passage"&&exact.Passage?.Text=="We named the ship Lir."&&exact.Path==Ch(1),"saved exact excerpt did not resolve");
            Require(AnswerEvidence.Resolve(original with{Id="E0000000000000000"},[Ch(1)],ct).Status=="Unverified","spoofed passage ID accepted");
            Require(AnswerEvidence.Resolve(original,[Ch(3)],ct).Status=="Unverified","missing document path should not trigger a broad scan");
            var p=ManuscriptContinuity.Compare(db,folder,"Chapter 1.txt","Chapter 3.txt","Lir","Llyr",ct);
            Require(p.Earlier.Excerpts.Single() is { Line:2,Text:"We named the ship Lir." }&&
                p.Later.Excerpts.Single() is { Line:1,Text:"She read the name Llyr on its hull." },"wrong cross-chapter exact citations");
            Require(ManuscriptContinuity.Compare(db,folder,"Chapter 1.txt","Chapter 2.txt","Lir","",ct).Later.Matches==0,"partial name matched a different entity");
            Require(ManuscriptContinuity.Compare(db,folder,"Chapter 1.txt",@"..\outside\Chapter 1.txt","Lir","",ct).Later.Status.StartsWith("Unavailable"),"comparison left enrolled scope");
            Require(File.ReadAllText(Ch(1))=="\nWe named the ship Lir."&&File.ReadAllText(Ch(3))=="She read the name Llyr on its hull.","read-only comparison modified originals");
            File.WriteAllText(Ch(1),"The ship's name changed.");
            Require(AnswerEvidence.Resolve(original,[Ch(1)],ct).Status=="Stale","changed original falsely verified");
            bool stale=false;try{db.VerifySource(p.Earlier.Excerpts.Single(),ct);}catch(IOException){stale=true;}
            Require(stale,"changed chapter still opened an old citation");
            File.Delete(Ch(3));
            Require(ManuscriptContinuity.Compare(db,folder,"Chapter 1.txt","Chapter 3.txt","Lir","Llyr",ct).Later.Status.StartsWith("Unavailable"),"deleted chapter reported as an ordinary no-match");
        }finally{Directory.Delete(isolated,true);}
        File.WriteAllText(Path.Combine(root,"answer-evidence-result.txt"),
            "PASS: exact historical citation with duplicate names, spoofed ID denial, stale hash, read-only six-chapter comparison, exact later variant, no partial-name match, out-of-scope denial, deleted chapter status.");
    }
}

public sealed partial class MainWindow
{
    async Task CheckManuscriptContinuity()
    {
        var fixture=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(store.Root)!,"continuity-check-"+Guid.NewGuid().ToString("N"))).FullName;
        var a=Path.Combine(fixture,"Chapter 1.txt");var b=Path.Combine(fixture,"Chapter 3.txt");
        File.WriteAllText(a,"\nThe ship was called Lir.");File.WriteAllText(b,"The sailor read Llyr on the hull.");
        var db=new EvidenceLibrary(store.Root,preferences.Folder);db.Add(fixture);db.Refresh(fixture,CancellationToken.None);
        async Task Wait(Func<bool> ok,string context){
            for(int i=0;i<100;i++){
                await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                if(ok())return;
                await Task.Delay(50);
            }
            throw new IOException("Answer evidence UI: "+context);
        }
        try{
            var visible=ShowManuscriptContinuity();
            await Wait(()=>OwnedWindows.Any(w=>w.Title=="Manuscript continuity"),"continuity window missing");
            var dialog=OwnedWindows.Single(w=>w.Title=="Manuscript continuity");
            var contents=(StackPanel)((ScrollViewer)dialog.Content!).Content!;
            var selectors=contents.Children.OfType<Grid>().First();
            var inputs=selectors.Children.OfType<StackPanel>().SelectMany(c=>c.Children).OfType<TextBox>().ToArray();
            var compare=contents.Children.OfType<Button>().Single();
            await Wait(()=>compare.IsEnabled,"chapters did not populate");
            inputs[0].Text="Lir";inputs[1].Text="Llyr";
            compare.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            var columns=contents.Children.OfType<Grid>().Last();
            await Wait(()=>columns.Children.Count==2,"no side-by-side results");
            var hits=columns.Children.OfType<StackPanel>().Select(c=>c.Children.OfType<Expander>().Single()).ToArray();
            if(hits[0].Header is not string h1||!h1.Contains("Chapter 1.txt | line 2")||hits[1].Header is not string h2||!h2.Contains("Chapter 3.txt | line 1"))
                throw new IOException("Wrong continuity excerpts.");
            ((StackPanel)hits[1].Content!).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Wait(()=>dialog.OwnedWindows.Any(w=>w.Title=="Cited passage"),"continuity citation not verified");
            dialog.OwnedWindows.Single(w=>w.Title=="Cited passage").Close();dialog.Close();await visible;
            await CheckDockedAnswerEvidence(a,Wait);
        }finally{db.Remove(fixture);Directory.Delete(fixture,true);}
    }
    async Task CheckDockedAnswerEvidence(string source,Func<Func<bool>,string,Task> wait)
    {
        if(premiumDockRoot==null)throw new IOException("Workspace details dock not installed.");
        var previous=current;double oldWidth=Width,oldMinimum=MinWidth,oldDock=PremiumDockWidth;
        var oldActivity=preferences.ShowActivity;
        try{
            Width=1440;
            await wait(()=>premiumDockRoot.Bounds.Width>1300,"wide workspace not arranged");
            ToggleActivity(true);
            NewChat();
            for(int i=0;i<34;i++)current.Messages.Add(new ChatMessage{
                Role=i%2==0?"user":"assistant",
                Text=$"Fixture row {i}. "+string.Concat(Enumerable.Repeat("Long text checks the workspace's visual scroll anchor. ",12))});
            var reference=new EvidenceIndex([UniversalDocuments.Read(source,CancellationToken.None)]).Search("Lir").Single().Reference;
            var msg=new ChatMessage {Role="assistant",Text="The ship is called Lir.",DocumentEvidence=[reference],DocumentSources=[source],EvidenceNote="One complete document."};
            current.Messages.Add(msg);Show(current);
            await wait(()=>scroller.Extent.Height>scroller.Viewport.Height*2,"scroll fixture not arranged");
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            scroller.Offset=new Avalonia.Vector(0,Math.Max(20,(scroller.Extent.Height-scroller.Viewport.Height)*0.45));followChat=false;
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            var anchor=CapturePremiumChatAnchor();
            if(anchor.First==null||anchor.Follow)throw new IOException("Scrolled reader position not established.");
            var part=((StackPanel)((Border)messageCards[msg.Marker]).Child!).Children.OfType<Expander>().Single(x=>Equals(x.Header,"Answer evidence and coverage"));
            var citation=((StackPanel)part.Content!).Children.OfType<Button>().Single();
            void Click()=>citation.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Click();
            await wait(()=>premiumDockTitle?.Text=="Answer citation | Verified passage"&&IsPremiumDockVisible,"chat citation did not verify in the dock");
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            var checkedText=((StackPanel)premiumDockScroll!.Content!).Children.OfType<SelectableTextBlock>().Single().Text;
            if(checkedText!="The ship was called Lir."||OwnedWindows.Any(w=>w.Title?.StartsWith("Answer citation")==true))
                throw new IOException("Dock did not show the exact excerpt beside the chat.");
            var p=anchor.First.TranslatePoint(new Avalonia.Point(0,0),scroller);
            if(p==null||Math.Abs(p.Value.Y-anchor.ScreenY)>30||followChat)
                throw new IOException($"Dock moved the reader: Y before {anchor.ScreenY:F1}, after {p?.Y:F1}; offset before {anchor.Offset.Y:F1}, after {scroller.Offset.Y:F1}; follow={followChat}.");
            var before=PremiumDockWidth;
            StepPremiumDock(-40);
            if(PremiumDockWidth>=before)throw new IOException("Dock did not resize.");
            Width=1080;
            await wait(()=>premiumDockRoot.Bounds.Width<1120&&premiumActivityState!=null,"narrow workspace did not preserve the chat's minimum width");
            if(ActivityPanel.IsVisible||!preferences.ShowActivity)throw new IOException("Temporary dock layout changed the saved Activity preference.");
            ClosePremiumDock();
            if(!ActivityPanel.IsVisible||premiumDockRoot.ColumnDefinitions.Count!=2)throw new IOException("Closing the dock did not restore Activity and the base layout.");

            File.WriteAllText(source,"Name changed after this answer.");
            Click();
            await wait(()=>premiumDockTitle?.Text=="Answer citation | Stale"&&IsPremiumDockVisible,"changed original did not show Stale in the dock");
            if(((StackPanel)premiumDockScroll.Content!).Children.OfType<SelectableTextBlock>().Any())throw new IOException("Stale citation displayed historical text as current.");

            MinWidth=780;Width=840;
            await wait(()=>premiumDockRoot.Bounds.Width<940&&!CanShowPremiumDock&&!IsPremiumDockVisible,"very narrow window did not collapse the dock");
            Click();
            await wait(()=>OwnedWindows.Any(w=>w.Title=="Answer citation | Stale"),"narrow-window accessible citation dialog missing");
            OwnedWindows.Single(w=>w.Title=="Answer citation | Stale").Close();
            File.WriteAllText(Path.Combine(store.Root,"premium-dock-ui-result.txt"),
                "PASS: exact citation dock, scroll anchor, step resize, temporary Activity suppression and restore, stale protection, and narrow modal fallback.");
        }finally{
            ClosePremiumDock();Width=oldWidth;MinWidth=oldMinimum;RestorePremiumDockWidth(oldDock);
            ToggleActivity(oldActivity);Show(previous);
        }
    }
}

