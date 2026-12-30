namespace LocalDesk;

// A custom location must be absolute. Never look for tools in the current project.
internal static class LocalAssets
{
    internal static string Location(string option, params string[] fallback)
    {
        var path = Environment.GetEnvironmentVariable("LOCALDESK_" + option);
        if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            return Path.GetFullPath(path);
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalDesk");
        return Path.GetFullPath(Path.Combine(root, Path.Combine(fallback)));
    }
    internal static string Models => Location("MODELS", "models");
}
