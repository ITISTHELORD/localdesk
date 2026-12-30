using System.Text;

namespace LocalDesk;

internal static class RunReport
{
    internal static string Checks(ChatMessage reply)
    {
        if(reply.ReadOnlyAudit)return "Read-only source evidence inspection; no build or test execution";
        var checks = new List<string>();
        if (reply.BuildCheck is { } build)
            checks.Add(build.ExitCode == 0 ? "Build passed" : $"Build failed (exit {build.ExitCode})");
        if (reply.Focused is { } focused)
            checks.Add(focused.Passed ? "Focused check passed" : "Focused check failed");
        return checks.Count == 0 ? "No independent build or focused check recorded" : string.Join(" · ", checks);
    }

    internal static string Create(ChatMessage reply, string? request = null)
    {
        var report = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(request))
            report.AppendLine("Request: " + Excerpt(request, 360));
        report.AppendLine(reply.Successful ? "Run finished." : "The run needs attention.");
        if (reply.RunModel is { Length: > 0 } model) report.AppendLine("- Model: " + LocalModel.FromTag(model).Name);
        if(reply.ReadOnlyAudit&&string.IsNullOrEmpty(reply.RunModel))report.AppendLine("- Backend: LocalDesk native audit (no model inference result).");
        if(reply.ReadOnlyAudit&&!string.IsNullOrEmpty(reply.IntelligenceRoute))report.AppendLine("- Route: "+reply.IntelligenceRoute+".");
        report.AppendLine("- Checks: " + Checks(reply) + ".");
        if(reply.PeerReviewRequired)report.AppendLine("- Code review: "+(reply.PeerReviewVerdict??"unavailable")+".");
        if(reply.TestReviewRequired)report.AppendLine("- Test review: "+(reply.TestReviewVerdict??"unavailable")+".");
        if(reply.CollaborationState!=null)report.AppendLine("- Agent discussion: "+reply.CollaborationState+".");
        if (reply.Focused is { Summary.Length: > 0 } focus) report.AppendLine("- " + Excerpt(focus.Summary, 440));
        if (reply.PauseReason is { Length: > 0 } reason) report.AppendLine("- Stopped: " + Excerpt(reason, 500));
        if (reply.EvidenceNote is { Length: > 0 } evidence) report.AppendLine("- " + Excerpt(evidence, 500));

        var changes = reply.VerifiedFiles.Where(file => !file.Undone).ToList();
        if (changes.Count == 0) report.AppendLine(reply.ReadOnlyAudit?"- No project files written or extracted by this audit.":"- No file changes were verified.");
        else
        {
            int copies=changes.Count(f=>f.ArchiveMatch!=null);
            report.AppendLine($"\nVerified filesystem changes ({changes.Count}):");
            if(copies>0)report.AppendLine($"- {copies} additions exactly match ZIP entries; these are not proof of implementation.");
            if(copies==0&&request!=null&&ProjectAudit.IsAudit(request)&&changes.Any(f=>f.Change=="Added"))report.AppendLine("- Historical audit recorded file additions; additions alone do not establish that recommendations were implemented.");
            foreach (var file in changes.Take(8))
            {
                var relative = reply.ProjectUsed is { } project ? WorkspaceScope.RelativeFile(project, file.Path) : null;
                report.AppendLine($"- {file.Change} · {relative ?? file.Path}");
            }
            if (changes.Count > 8) report.AppendLine($"- {changes.Count - 8} more in Review results");
        }
        if (reply.RepairAttempts > 0) report.AppendLine($"\nRepair attempts: {reply.RepairAttempts}.");
        if (reply.AcceptanceCriteria.Length > 0) report.AppendLine("\nRequested criteria: " + Excerpt(reply.AcceptanceCriteria, 360));
        return report.ToString().TrimEnd();
    }

    internal static string Excerpt(string value, int limit)
    {
        var line = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= limit ? line : line[..(limit - 1)] + "…";
    }
}
