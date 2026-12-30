using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalDesk;

internal sealed partial class AgentStall
{
    string? previousFile;
    int largestPrefix;
    int redundantReads;

    internal static bool IsIdle(TimeSpan quiet, int approvals, int runningTools) =>
        approvals == 0 && runningTools == 0 && quiet >= TimeSpan.FromMinutes(5);

    internal static string WithLastAction(string reason, string? last) =>
        reason + (string.IsNullOrWhiteSpace(last) ? "" : " Last completed action: " + (last.Length > 260 ? last[..260] + "…" : last));

    [GeneratedRegex("""^Get-Content\s+(?:-(?:LiteralPath|Path)\s+)?(?:'(?<path>[^']+)'|"(?<path>[^"$]+)"|(?<path>[^\s|;&]+))(?:(?:\s+-Encoding\s+(?<encoding>\w+))|(?:\s+-ErrorAction\s+SilentlyContinue)|(?:\s+-TotalCount\s+(?<limit>\d+)))*$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadPrefix();

    [GeneratedRegex("""^(?:powershell|pwsh)(?:\.exe)?(?:\s+-NoProfile)?\s+-Command\s+"(?<body>.+)"$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShellWrapper();

    internal string? Observe(string name, JsonObject arguments)
    {
        string? path = null;
        int limit = int.MaxValue;
        string encoding = "";
        if (name == "run_commands" && arguments["commands"] is JsonArray { Count: 1 } commands &&
            commands[0] is JsonValue value && value.TryGetValue<string>(out var command))
        {
            var body = command.Trim();
            var wrapper = ShellWrapper().Match(body);
            body = wrapper.Success ? wrapper.Groups["body"].Value.Trim() : body;
            // Counting lines neither edits the file nor expands the source excerpt.
            if (body.StartsWith('(') && body.EndsWith(").Count", StringComparison.OrdinalIgnoreCase) &&
                ReadPrefix().IsMatch(body[1..^7])) return null;
            var read = ReadPrefix().Match(body);
            if (read.Success && (!read.Groups["limit"].Success || int.TryParse(read.Groups["limit"].Value, out limit)))
            {
                path = read.Groups["path"].Value;
                encoding = read.Groups["encoding"].Value;
            }
        }
        if (path == null)
        {
            previousFile = null;
            return null;
        }
        var key = path.Replace('/', '\\') + "|" + encoding;
        if (!string.Equals(previousFile, key, StringComparison.OrdinalIgnoreCase) || limit > largestPrefix)
        {
            previousFile = key;
            largestPrefix = limit;
            redundantReads = 0;
            return null;
        }
        return ++redundantReads >= 3
            ? "The agent repeatedly requested lines it already requested from " + path + "."
            : null;
    }
}
