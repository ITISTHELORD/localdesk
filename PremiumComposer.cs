using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LocalDesk;

public sealed partial class MainWindow
{
    TextBlock? composerRequestedModel;
    Button? composerReview;
    bool reviewingComposer;

    Control BuildPremiumComposerHeader()
    {
        composerRequestedModel=new TextBlock {
            Name="ComposerRequestedModel",
            FontSize=11, FontWeight=FontWeight.SemiBold, VerticalAlignment=VerticalAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis, MaxWidth=335
        };
        var badge=new Border {
            Background=Brush("#263544"), BorderBrush=Brush("#42596A"), BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(8), Padding=new Thickness(8,3), Margin=new Thickness(0,0,6,3), Child=composerRequestedModel
        };
        composerReview=Button("Review before sending...",async(_,_)=>await ShowPremiumComposerReview());
        composerReview.Name="ComposerReview";
        composerReview.FontSize=11;
        composerReview.Padding=new Thickness(8,3);
        composerReview.Margin=new Thickness(0,0,0,3);
        ToolTip.SetTip(composerReview,"Inspect draft scope, approvals, and available context. Does not send or approve anything.");
        var strip=new WrapPanel{Orientation=Orientation.Horizontal, Children={badge,composerReview}};
        RefreshPremiumComposer();
        return strip;
    }

    // Only the requested/default tag is shown here. Actual inference can differ;
    // measured backend and completed reply provenance belong to their own views.
    string ComposerRequestedLabel()
    {
        if(QwenProjectDraft)return ProjectModelLabel+(current.GlimmerProject&&current.DFlash24?" · DFlash auto":"")+(current.UsePi24?" · Pi":" · Project");
        if(beforeQwen!=null)return ShownModel(current);
        var requested=ShownModel(current);
        return "Requested: "+requested+(!current.PreferBasalt&&current.AutoRoute?" (auto selection may change this)":"");
    }

    void RefreshPremiumComposer()
    {
        if(composerRequestedModel!=null){
            string requested=ComposerRequestedLabel();
            composerRequestedModel.Text=requested;
            ToolTip.SetTip(composerRequestedModel,requested+"\nA requested model is not a loaded model. Use Model and performance for the active backend.");
        }
        if(composerReview!=null)composerReview.IsEnabled=!busy&&!sendingRequest&&!reviewingComposer;
    }

    void RestorePremiumComposerFocus(Conversation owner)
    {
        Dispatcher.UIThread.Post(()=>{
            if(ReferenceEquals(current,owner)&&!closingWorkspace&&CanEditDraft)
                input.Focus(NavigationMethod.Tab);
        },DispatcherPriority.Background);
    }

    void AddPremiumDraftAttachment(Control preview,Action remove)
    {
        var owner=current;
        string label="attachment";
        if(preview is Button existing)
        {
            label=existing.Content as string??"image";
            if(existing.Content is Image picture)
            {
                if(ToolTip.GetTip(existing) is string imagePath&&!string.IsNullOrWhiteSpace(Path.GetFileName(imagePath)))label=Path.GetFileName(imagePath);
                picture.Width=30;
                picture.Height=24;
            }
            else if(existing.Content is string original)
            {
                existing.Content=new TextBlock{Text=original,MaxWidth=190,TextTrimming=TextTrimming.CharacterEllipsis};
            }
            AutomationProperties.SetName(existing,"Preview "+label);
            existing.FontSize=11;
            existing.Padding=new Thickness(5,2);
            existing.Margin=new Thickness(0);
        }
        var chip=new Border {
            Background=Brush("#283747"), BorderBrush=Brush("#425365"), BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(8), Padding=new Thickness(2), Margin=new Thickness(0,0,5,4), MaxWidth=248
        };
        var removeButton=Button("×",(_,_)=>{
            if(!CanEditDraft||!ReferenceEquals(current,owner)||!attachments.Children.Contains(chip))return;
            remove();
            attachments.Children.Remove(chip);
            CaptureDraft();
            PersistWorkspace(includeChats:true);
            RestorePremiumComposerFocus(owner);
        });
        AutomationProperties.SetName(removeButton,"Remove "+label+" from draft");
        ToolTip.SetTip(removeButton,"Remove "+label+" from this draft. The original is not deleted.");
        removeButton.FontSize=14;
        removeButton.Width=26;
        removeButton.Padding=new Thickness(4,1);
        removeButton.Margin=new Thickness(2,0,0,0);
        chip.Child=new StackPanel{Orientation=Orientation.Horizontal,Children={preview,removeButton}};
        attachments.Children.Add(chip);
    }

    string ComposerPermissionSummary(Conversation chat)
    {
        if(trustedToolChats.Contains(chat.Id))
            return "This chat has an existing allow-all approval until it is revoked or LocalDesk closes. It can include commands, edits, and network actions.";
        var lines=new List<string>{
            chat.AllowWebSearch&&chat.BranchFolder==null
              ? "Web searches can use this chat's existing approval. This does not allow other network actions automatically."
              : "No remembered web-search approval for this draft.",
            "Unapproved tools will still ask for review when required."
        };
        if(chat.BranchFolder!=null)lines.Add("Isolated project branch: original-project permission presets are not inherited here.");
        else if(chat.Mode=="agent"&&Projects.Find(chat.Project) is {} p)
        {
            if(p.ApproveProjectEdits)lines.Add("The selected project's existing preset can approve supported edits.");
            if(p.ApproveConfiguredChecks)lines.Add("The selected project's existing preset can approve configured checks.");
            if((p.ApproveProjectEdits||p.ApproveConfiguredChecks)&&p.LimitPresetScope)
                lines.Add("The saved project profile limits those exemptions to its selected folders and actions.");
        }
        return string.Join("\n",lines);
    }

    async Task ShowPremiumComposerReview()
    {
        if(busy||sendingRequest||reviewingComposer)return;
        var owner=current;reviewingComposer=true;RefreshPremiumComposer();
        try
        {
            var dialog=UtilityWindow("Review before sending",700,560);
            int folders=pendingFiles.Count(f=>f.IsFolder);
        int files=pendingFiles.Count-folders+qwenExcerpts.Count;
            var inspect=Button("Inspect draft context...",(_,_)=>dialog.Close(true));
            var close=Button("Back to draft",(_,_)=>dialog.Close(false));
            var panel=new StackPanel{Spacing=10,Margin=new Thickness(22),Children={
                EvidenceText("This review does not send the draft, load a model, run a tool, or change permissions."),
                EvidenceText(ComposerRequestedLabel()),
                EvidenceText(owner.Mode=="agent"
                    ? "Project agent. Working folder: "+(string.IsNullOrWhiteSpace(owner.Project)?"not selected":owner.Project)
                    : "Chat. No Project agent is selected for this draft."),
                EvidenceText($"Draft attachments: {files} file(s), {folders} read-only folder reference(s), {pendingImages.Count} image(s)."),
                EvidenceText(ComposerPermissionSummary(owner)),
                EvidenceText("Draft context is previewed locally where supported. Routing, compaction, or tool selection can still change the actual request."),
                new WrapPanel{Children={inspect,close}}
            }};
            dialog.Content=new ScrollViewer{Content=panel};
            dialog.Opened+=(_,_)=>inspect.Focus(NavigationMethod.Tab);
            var view=await dialog.ShowDialog<bool>(this);
            if(view&&ReferenceEquals(current,owner)&&!busy&&!sendingRequest)
                await ShowDraftContextInspector();
        }
        finally
        {
            reviewingComposer=false;RefreshPremiumComposer();RestorePremiumComposerFocus(owner);
        }
    }
}
