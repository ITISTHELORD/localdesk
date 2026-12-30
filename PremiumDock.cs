using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LocalDesk;

public sealed partial class MainWindow
{
    const double PremiumDockMinimum=260,PremiumDockMaximum=640,PremiumDockGutter=6;
    Grid? premiumDockRoot;
    Border? premiumDockFrame,premiumDockGrip;
    ScrollViewer? premiumDockScroll;
    TextBlock? premiumDockTitle,premiumDockCaption;
    Button? premiumDockWider,premiumDockNarrower;
    double premiumDockWidth=360;
    double premiumDragX,premiumDragWidth;
    bool premiumDragging;
    int premiumDockRequest,premiumLayoutGeneration;
    PremiumChatAnchor? premiumDragAnchor;
    PremiumActivityState? premiumActivityState;

    sealed record PremiumActivityState(
        GridLength Split,GridLength Width,double Minimum,bool Visible,bool SplitVisible);
    sealed record PremiumChatAnchor(string ChatId,Control? First,double ScreenY,Vector Offset,bool Follow);

    internal double PremiumDockWidth=>premiumDockWidth;
    internal bool IsPremiumDockVisible=>premiumDockFrame?.Parent!=null;
    internal bool CanShowPremiumDock=>premiumDockRoot!=null&&PremiumFreeWidth()>=PremiumDockMinimum;
    internal void RestorePremiumDockWidth(double width)
    {
        premiumDockWidth=double.IsFinite(width)?Math.Clamp(width,PremiumDockMinimum,PremiumDockMaximum):360;
        if(IsPremiumDockVisible)RefreshPremiumDockLayout();
    }

    void InitializePremiumDock(Grid root)
    {
        if(premiumDockRoot!=null)return;
        if(root.ColumnDefinitions.Count!=2)throw new InvalidOperationException("The details panel needs the sidebar and workspace grid.");
        premiumDockRoot=root;
        root.PropertyChanged+=(_,e)=>{if(e.Property==BoundsProperty&&IsPremiumDockVisible)RefreshPremiumDockLayout();};
    }

    double PremiumFreeWidth()
    {
        if(premiumDockRoot==null)return 0;
        var sidebar=premiumDockRoot.ColumnDefinitions[0].Width;
        var sidebarWidth=sidebar.IsAbsolute?sidebar.Value:220;
        var chatMin=workspace.ColumnDefinitions.Count>0?Math.Max(470,workspace.ColumnDefinitions[0].MinWidth):470;
        return Math.Max(0,premiumDockRoot.Bounds.Width-sidebarWidth-chatMin-PremiumDockGutter-14);
    }

    double ActivityFootprint()
    {
        if(ActivityPanel==null||workspace.ColumnDefinitions.Count!=3||!preferences.ShowActivity)return 0;
        var width=premiumActivityState?.Width??workspace.ColumnDefinitions[2].Width;
        var split=premiumActivityState?.Split??workspace.ColumnDefinitions[1].Width;
        return (width.IsAbsolute?Math.Max(220,width.Value):lastActivityWidth)+(split.IsAbsolute?split.Value:5);
    }

    double MaximumDockWidth()
    {
        double free=PremiumFreeWidth(),activity=ActivityFootprint();
        return Math.Min(PremiumDockMaximum,free-activity>=PremiumDockMinimum?free-activity:free);
    }

    void SetPremiumActivitySuppressed(bool suppress)
    {
        if(ActivityPanel==null||ActivitySplitter==null||workspace.ColumnDefinitions.Count!=3)return;
        if(suppress&&premiumActivityState==null&&ActivityPanel.IsVisible)
        {
            premiumActivityState=new(workspace.ColumnDefinitions[1].Width,workspace.ColumnDefinitions[2].Width,
                workspace.ColumnDefinitions[2].MinWidth,ActivityPanel.IsVisible,ActivitySplitter.IsVisible);
            ActivityPanel.IsVisible=ActivitySplitter.IsVisible=false;
            workspace.ColumnDefinitions[1].Width=new GridLength(0);
            workspace.ColumnDefinitions[2].MinWidth=0;
            workspace.ColumnDefinitions[2].Width=new GridLength(0);
            ToolTip.SetTip(ActivityToggle,"Activity is hidden temporarily to keep the chat readable alongside details.");
        }
        else if(!suppress&&premiumActivityState is {} saved)
        {
            premiumActivityState=null;
            workspace.ColumnDefinitions[1].Width=saved.Split;
            workspace.ColumnDefinitions[2].MinWidth=saved.Minimum;
            workspace.ColumnDefinitions[2].Width=saved.Width;
            ActivityPanel.IsVisible=saved.Visible;
            ActivitySplitter.IsVisible=saved.SplitVisible;
            ToolTip.SetTip(ActivityToggle,null);
        }
    }

    // Call after ToggleActivity has applied the user's explicit preference to the existing pane.
    void PremiumDockActivityPreferenceChanged()
    {
        premiumActivityState=null;
        if(ActivityToggle!=null)ToolTip.SetTip(ActivityToggle,null);
        RefreshPremiumDockLayout();
    }

    void RefreshPremiumDockLayout()
    {
        if(!IsPremiumDockVisible||premiumDockRoot==null)return;
        if(!CanShowPremiumDock){ClosePremiumDock();return;}
        var anchor=CapturePremiumChatAnchor();
        if(ApplyPremiumWidth()&&!premiumDragging)RestorePremiumChatAnchor(anchor);
    }

    bool ApplyPremiumWidth()
    {
        if(premiumDockRoot==null||!IsPremiumDockVisible||premiumDockRoot.ColumnDefinitions.Count!=4)return false;
        var free=PremiumFreeWidth();var act=ActivityFootprint();
        var suppress=act>0&&free-act<PremiumDockMinimum;
        var activityChanged=suppress!=(premiumActivityState!=null);
        SetPremiumActivitySuppressed(suppress);
        double max=Math.Max(PremiumDockMinimum,MaximumDockWidth());
        double width=Math.Clamp(premiumDockWidth,PremiumDockMinimum,max);
        var col=premiumDockRoot.ColumnDefinitions[3];
        bool changed=activityChanged||!col.Width.IsAbsolute||Math.Abs(col.Width.Value-width)>.01;
        if(changed)col.Width=new GridLength(width);
        if(premiumDockWider!=null)premiumDockWider.IsEnabled=width+1<max;
        if(premiumDockNarrower!=null)premiumDockNarrower.IsEnabled=width-1>PremiumDockMinimum;
        return changed;
    }

    int BeginPremiumDockRequest()=>++premiumDockRequest;
    bool IsPremiumDockRequestCurrent(int request)=>request==premiumDockRequest&&!closingWorkspace;

    // Accepts a fresh, unattached control. A narrow or not-yet-mounted window can use its existing dialog instead.
    internal bool ShowPremiumDock(string title,Control content,string? caption=null)
    {
        if(!CanShowPremiumDock||premiumDockRoot==null||content.Parent!=null)return false;
        ++premiumDockRequest;
        var anchor=CapturePremiumChatAnchor();
        EnsurePremiumDockVisual();
        var opening=!IsPremiumDockVisible;
        if(!IsPremiumDockVisible)
        {
            premiumDockRoot.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(PremiumDockGutter)));
            premiumDockRoot.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(PremiumDockMinimum)));
            Grid.SetColumn(premiumDockGrip!,2);premiumDockRoot.Children.Add(premiumDockGrip!);
            Grid.SetColumn(premiumDockFrame!,3);premiumDockRoot.Children.Add(premiumDockFrame!);
        }
        premiumDockTitle!.Text=title;
        premiumDockCaption!.Text=caption??"";
        premiumDockCaption.IsVisible=!string.IsNullOrWhiteSpace(caption);
        premiumDockScroll!.Content=content;
        premiumDockScroll.Offset=new Vector(0,0);
        if(ApplyPremiumWidth()||opening)RestorePremiumChatAnchor(anchor);
        return true;
    }

    internal void ClosePremiumDock()
    {
        ++premiumDockRequest;
        if(!IsPremiumDockVisible||premiumDockRoot==null)return;
        var anchor=CapturePremiumChatAnchor();
        premiumDragging=false;premiumDragAnchor=null;
        premiumDockScroll!.Content=null;
        premiumDockRoot.Children.Remove(premiumDockFrame!);
        premiumDockRoot.Children.Remove(premiumDockGrip!);
        premiumDockRoot.ColumnDefinitions.RemoveAt(3);
        premiumDockRoot.ColumnDefinitions.RemoveAt(2);
        SetPremiumActivitySuppressed(false);
        RestorePremiumChatAnchor(anchor);
    }

    void EnsurePremiumDockVisual()
    {
        if(premiumDockFrame!=null)return;
        premiumDockTitle=new TextBlock{Name="PremiumDockTitle",FontSize=17,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap};
        premiumDockCaption=new TextBlock{FontSize=12,Foreground=Brush("#AFC9BA"),TextWrapping=TextWrapping.Wrap};
        premiumDockWider=Button("+",(_,_)=>StepPremiumDock(40));
        premiumDockNarrower=Button("−",(_,_)=>StepPremiumDock(-40));
        var close=Button("Close",(_,_)=>ClosePremiumDock());
        AutomationProperties.SetName(premiumDockWider,"Widen details panel");
        AutomationProperties.SetName(premiumDockNarrower,"Narrow details panel");
        AutomationProperties.SetName(close,"Close details panel");
        ToolTip.SetTip(premiumDockWider,"Widen details panel");
        ToolTip.SetTip(premiumDockNarrower,"Narrow details panel");
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=4,
            Children={premiumDockNarrower,premiumDockWider,close}};
        var header=new StackPanel{Margin=new Thickness(10,8,10,7),Spacing=4,Children={actions,premiumDockTitle,premiumDockCaption}};
        premiumDockScroll=new ScrollViewer{Name="PremiumDockBody",Margin=new Thickness(10,0,10,10),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var rows=new Grid{RowDefinitions=new RowDefinitions("Auto,*")};
        rows.Children.Add(header);Grid.SetRow(premiumDockScroll,1);rows.Children.Add(premiumDockScroll);
        premiumDockFrame=new Border{Name="PremiumDockFrame",Background=Brush("#1C2732"),BorderBrush=Brush("#354454"),
            BorderThickness=new Thickness(1,0,0,0),Child=rows};
        AutomationProperties.SetName(premiumDockFrame,"Workspace details panel");
        premiumDockFrame.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){ClosePremiumDock();e.Handled=true;}};
        premiumDockGrip=new Border{Name="PremiumDockGrip",Background=Brush("#293540"),Cursor=new Cursor(StandardCursorType.SizeWestEast)};
        ToolTip.SetTip(premiumDockGrip,"Drag left or right to resize details");
        premiumDockGrip.PointerPressed+=(_,e)=>{
            if(premiumDockRoot==null||!e.GetCurrentPoint(premiumDockGrip).Properties.IsLeftButtonPressed)return;
            premiumDragX=e.GetPosition(premiumDockRoot).X;
            premiumDragWidth=premiumDockRoot.ColumnDefinitions[3].Width.Value;
            premiumDragAnchor=CapturePremiumChatAnchor();
            premiumDragging=true;
            e.Pointer.Capture(premiumDockGrip);e.Handled=true;
        };
        premiumDockGrip.PointerMoved+=(_,e)=>{
            if(!premiumDragging||premiumDockRoot==null)return;
            premiumDockWidth=Math.Clamp(premiumDragWidth+premiumDragX-e.GetPosition(premiumDockRoot).X,
                PremiumDockMinimum,Math.Max(PremiumDockMinimum,MaximumDockWidth()));
            ApplyPremiumWidth();e.Handled=true;
        };
        premiumDockGrip.PointerReleased+=(_,e)=>{if(premiumDragging){FinishPremiumDrag();e.Pointer.Capture(null);e.Handled=true;}};
        premiumDockGrip.PointerCaptureLost+=(_,_)=>FinishPremiumDrag();
    }

    void StepPremiumDock(double delta)
    {
        if(!IsPremiumDockVisible||premiumDockRoot==null)return;
        var anchor=CapturePremiumChatAnchor();
        var currentWidth=premiumDockRoot.ColumnDefinitions[3].Width.Value;
        premiumDockWidth=Math.Clamp(currentWidth+delta,PremiumDockMinimum,Math.Max(PremiumDockMinimum,MaximumDockWidth()));
        ApplyPremiumWidth();
        RestorePremiumChatAnchor(anchor);
        PersistWorkspace();
    }

    void FinishPremiumDrag()
    {
        if(!premiumDragging)return;
        premiumDragging=false;
        if(premiumDragAnchor is {} anchor)RestorePremiumChatAnchor(anchor);
        premiumDragAnchor=null;
        PersistWorkspace();
    }

    PremiumChatAnchor CapturePremiumChatAnchor()
    {
        var offset=scroller.Offset;
        Control? first=null;double screen=0;
        foreach(var child in messages.Children)
        {
            if(child.TranslatePoint(new Point(0,0),scroller) is not {} p||child.Bounds.Height<=0)continue;
            if(p.Y+child.Bounds.Height<=0||p.Y>=scroller.Bounds.Height)continue;
            first=child;screen=p.Y;break;
        }
        return new(current.Id,first,screen,offset,followChat);
    }

    void RestorePremiumChatAnchor(PremiumChatAnchor anchor)
    {
        int generation=++premiumLayoutGeneration;
        Dispatcher.UIThread.Post(()=>{
            if(generation!=premiumLayoutGeneration||current.Id!=anchor.ChatId||closingWorkspace)return;
            if(anchor.Follow){FollowLatest();return;}
            var y=anchor.Offset.Y;
            if(anchor.First?.TranslatePoint(new Point(0,0),scroller) is {} p)y=scroller.Offset.Y+p.Y-anchor.ScreenY;
            scroller.Offset=new Vector(anchor.Offset.X,Math.Max(0,y));
            followChat=false;jumpToLatest.IsVisible=true;
        },DispatcherPriority.Background);
    }
}

