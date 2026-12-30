using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace LocalDesk;

public sealed partial class MainWindow
{
    bool IsBuildProject(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            WorkspaceScope.HasReparsePoint(path) || (!ProjectEvidence.IsCargo(path) && !new[] { ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)))
            return false;
        var relative = Path.GetRelativePath(current.Project, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    async Task ChooseBuildCheck()
    {
        if (busy) return;
        if(current.BranchFolder!=null){status.Text="Automatic builds are disabled in project branches.";return;}
        CommitProject();
        var dialog = new Window { Title = "Build check", Width = 600, Height = 425,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("#1C232B") };
        var content = new StackPanel { Margin = new Avalonia.Thickness(22), Spacing = 12 };
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
        label.Text = current.BuildProject is { } path && IsBuildProject(path)
            ? "After agent work, check " + Path.GetRelativePath(current.Project, path) + (ProjectEvidence.IsCargo(path) ? " with cargo check --locked --offline." : " with dotnet build -c Release.")
            : "Choose Cargo.toml for an offline Rust check, or a .NET project or solution for a Release build. Only enable builds on trusted projects. Build scripts can run code.";
        content.Children.Add(label);
        var repair=new CheckBox{Content="Automatically request up to two repairs on failure in this chat",IsChecked=current.AutoRepairBuild};
        repair.IsCheckedChanged+=(_,_)=>{current.AutoRepairBuild=repair.IsChecked==true;Save();};
        content.Children.Add(repair);
        content.Children.Add(EvidenceText("Edit and build approvals still apply. The selected build check is saved for this project."));
        string cargoRoot=Path.Combine(current.Project,"Cargo.toml");
        if(IsBuildProject(cargoRoot))content.Children.Add(Button("Use this folder’s Cargo.toml",(_,_)=>{
            current.BuildProject=cargoRoot;RememberBuildTarget();Save();dialog.Close();
        }));
        content.Children.Add(Button("Choose Cargo.toml, project or solution…", async (_, _) =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select a Rust or .NET build target",
                FileTypeFilter = [new FilePickerFileType("Cargo manifest or .NET project or solution") { Patterns = ["Cargo.toml", "*.csproj", "*.fsproj", "*.vbproj", "*.sln", "*.slnx"] }]
            });
            if (files.Count == 0) return;
            var file = files[0].Path.LocalPath;
            if (!IsBuildProject(file))
            {
                label.Text = "Choose Cargo.toml or a .NET project or solution in the selected folder.";
                return;
            }
            current.BuildProject = file;
            RememberBuildTarget();
            Save();
            dialog.Close();
        }));
        content.Children.Add(Button("Turn off build check", (_, _) =>
        {
            current.BuildProject = null;current.AutoRepairBuild=false;
            RememberBuildTarget();
            Save();
            dialog.Close();
        }));
        content.Children.Add(Button("Close", (_, _) => dialog.Close()));
        dialog.Content = content;
        await dialog.ShowDialog(this);
    }

    Button? RestoreButton(ChatMessage message){
        if(message.PauseReason==null||message.ProjectUsed is not {} folder)return null;
        var index=current.Messages.IndexOf(message);
        var user=current.Messages.Take(index).LastOrDefault(m=>m.Role=="user");
            if(user!=null&&index==current.Messages.Count-1&&message.ReadOnlyAudit&&!message.ExpectedEdits&&
               message.IntelligenceRoute?.Contains("project tools",StringComparison.OrdinalIgnoreCase)==true){
                return Button("Restore request",(_,_)=>{
                    if(busy||sendingRequest)return;
                    if(current.Mode!="agent"||!current.Project.Equals(folder,StringComparison.OrdinalIgnoreCase)){
                        status.Text="Open the original project to restore this request.";return;
                    }
                    if(!string.IsNullOrWhiteSpace(input.Text)&&input.Text.Trim()!=user.Text.Trim()){
                        status.Text="Keep or clear the current draft before restoring this request.";return;
                    }
                    input.Text=user.Text;input.CaretIndex=input.Text.Length;CaptureDraft();input.Focus();
                    status.Text=qwenExcerpts.Count==0?"Request restored. Add any references you need before sending.":"Request restored with the current attachments. Send when ready.";
                });
            }
        return null;
    }
    void AddEvidence(StackPanel body, ChatMessage message, WrapPanel? actions=null)
    {
        if (message.ProjectUsed is not { } folder) return;
        if (message.BuildCheck is { } build)
            foreach (var exe in build.Executables.Where(File.Exists))
                (actions?.Children??body.Children).Add(EvidenceLink("Build output · " + Path.GetFileName(exe), exe));
        if (message.EvidenceNote is { } note) body.Children.Add(EvidenceText(note));
        if (message.PauseReason is { } reason)
        {
            body.Children.Add(EvidenceText(reason));
            var index = current.Messages.IndexOf(message);
            var user = current.Messages.Take(index).LastOrDefault(m => m.Role == "user");
            if(RestoreButton(message) is {} restore)
                (actions?.Children??body.Children).Add(restore);
            else if (user != null && index == current.Messages.Count - 1)
                (actions?.Children??body.Children).Add(Button("Resume from here", async (_, _) =>
                {
                    if (busy) return;
                    CommitProject();
                    if (current.Mode != "agent" || !string.Equals(current.Project, folder, StringComparison.OrdinalIgnoreCase))
                    {
                        status.Text = "Switch back to Project agent and restore " + folder + " to resume.";
                        return;
                    }
                    if(RunJournal.Load(store.Root,current.Id)?.Reply==message.Marker)await ResumeSaved();
                    else await Send(user,message);
                }));
        }
    }

    static TextBlock EvidenceText(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    Button EvidenceLink(string title, string path, Window? owner = null)
    {
        if (AttachedFiles.HasTextExtension(path) || AttachedFiles.IsImage(path)) return PreviewLink(title,path,owner);
        var link = Button(title, (_, _) => RevealFile(path));
        ToolTip.SetTip(link, path);
        EnableFileDrag(link, path);
        return link;
    }
}
