using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LocalDesk;

public sealed partial class MainWindow
{
    async Task ReviewResults(ChatMessage message,bool preferDock=false)
    {
        if (busy) return;
        if(preferDock&&ShowPremiumDock("Review results",BuildResultReview(message,this),"Run status and verification"))return;
        var dialog = UtilityWindow("Review results", 890, 680);
        dialog.Content = new ScrollViewer { Content = BuildResultReview(message,dialog) };
        await dialog.ShowDialog(this);
    }

    StackPanel BuildResultReview(ChatMessage message,Window owner)
    {
        var panel = new StackPanel { Margin = new Thickness(23), Spacing = 12 };
        var presentation=PremiumResultPresentation.Create(message);
        var state=presentation?.Status??(message.Successful?"Completed":"Needs attention");
        panel.Children.Add(new TextBlock { Text = state, FontWeight = FontWeight.SemiBold, FontSize = 23,
            Foreground = Brush(state=="Needs attention"?"#E8C585":"#A8E6BC") });
        if (message.ProjectUsed is { } workspace) panel.Children.Add(EvidenceText(workspace));
        var summary = message.ProjectUsed == null ? message.Summary : RunReport.Create(message);
        if (!string.IsNullOrWhiteSpace(summary)) panel.Children.Add(RenderMarkdown(summary, 14));
        AddRunHandoffActions(panel,message,owner);
        if (message.ProjectUsed != null)
        {
            panel.Children.Add(new TextBlock { Text = "Independent checks", FontSize = 18, FontWeight = FontWeight.SemiBold });
            if(message.AcceptanceCriteria.Length>0)
            {
                panel.Children.Add(EvidenceText("Requested acceptance criteria"));
                panel.Children.Add(ChatText(message.AcceptanceCriteria,13));
            }
            panel.Children.Add(EvidenceText(RunReport.Checks(message)));
            if (message.BuildCheck is { } build && File.Exists(build.LogPath)) panel.Children.Add(EvidenceLink("View build log", build.LogPath, owner));
            if (message.Focused is { } focused)
            {
                panel.Children.Add(EvidenceText(focused.Summary));
                if (focused.LogPath is { } log && File.Exists(log)) panel.Children.Add(EvidenceLink("View focused check log", log, owner));
            }
            if (message.PauseReason is { } paused) panel.Children.Add(EvidenceText(paused));
            if (message.EvidenceNote is { } scope) panel.Children.Add(EvidenceText(scope));
            if (message.RepairAttempts > 0) panel.Children.Add(EvidenceText($"Repair attempts · {message.RepairAttempts} / {Verification.MaxRepairs}"));
            panel.Children.Add(new TextBlock { Text = $"Verified changes ({message.VerifiedFiles.Count})", FontSize = 18, FontWeight = FontWeight.SemiBold });
            foreach (var file in message.VerifiedFiles)
            {
                var row = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 4) };
                var relative = Path.GetRelativePath(message.ProjectUsed, file.Path);
                var name = relative.StartsWith("..", StringComparison.Ordinal) ? file.Path : relative;
                string DescribeChange() => (file.Undone ? "Undone · " : "") + file.Change + " · " + name;
                var label = EvidenceText(DescribeChange());
                row.Children.Add(label);
                if(file.ArchiveMatch!=null)row.Children.Add(EvidenceText("Matches original archive entry: "+file.ArchiveMatch+" (not proof of implementation)."));
                var actions = new WrapPanel { Orientation = Orientation.Horizontal };
                if (file.BeforeSnapshot != null || file.AfterSnapshot != null)
                    actions.Children.Add(Button("Open diff", async (_, _) => { await ReviewChange(file, owner); label.Text = DescribeChange(); }));
                else if (file.Diff != null)
                    row.Children.Add(new Expander { Header = "Diff preview", Content = ChatText(file.Diff, 12) });
                if (File.Exists(file.Path))
                {
                    actions.Children.Add(EvidenceLink("Preview file", file.Path, owner));
                    if (AttachedFiles.HasTextExtension(file.Path)) actions.Children.Add(Button("Open in editor", (_, _) => OpenSourceEditor(file.Path)));
                }
                foreach (var button in actions.Children) button.Margin = new Thickness(0, 0, 7, 0);
                if (actions.Children.Count > 0) row.Children.Add(actions);
                panel.Children.Add(new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8), Background = Brush("#252E38"), Child = row });
            }
        }

        var outputs = message.Artifacts.Select(file => file.Path).Concat(message.BuildCheck?.Executables ?? [])
            .Where(File.Exists).Except(message.VerifiedFiles.Select(file => file.Path), StringComparer.OrdinalIgnoreCase).ToList();
        if (outputs.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Outputs and referenced files", FontSize = 18, FontWeight = FontWeight.SemiBold });
            foreach (var path in outputs) panel.Children.Add(EvidenceLink(Path.GetFileName(path), path, owner));
        }
        return panel;
    }

    void OpenSourceEditor(string path)
    {
        if (!File.Exists(path)) { status.Text = "The file is no longer available."; return; }
        var editor = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe")
        }.FirstOrDefault(File.Exists) ?? Path.Combine(Environment.SystemDirectory, "notepad.exe");
        try { Process.Start(new ProcessStartInfo(editor) { ArgumentList = { path }, UseShellExecute = false }); }
        catch (Exception error) { status.Text = "Could not open the editor. " + error.Message; }
    }
}
