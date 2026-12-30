using System.Text.Json;
namespace LocalDesk;

internal static class SafeHistory
{
    internal static List<Conversation> Load(string path)
    {
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return [];
        Exception? error = null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var chats = JsonSerializer.Deserialize<List<Conversation>>(File.ReadAllText(candidate))
                    ?? throw new InvalidDataException("Chat history is null.");
                if (candidate != path && File.Exists(path))
                    File.Copy(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"), false);
                if (candidate != path) File.Copy(candidate, path, true);
                return chats;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { error = e; }
        }
        throw new IOException("Chat history could not be recovered. The original files have been preserved.", error);
    }

    internal static void Save(string path, List<Conversation> chats)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, chats, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak", true);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void Check(string root)
    {
        var path = Path.Combine(root, "safe-history-" + Guid.NewGuid().ToString("N") + ".json");
        Save(path, [new Conversation { Title = "First" }]);
        Save(path, [new Conversation { Title = "Second" }]);
        if (Load(path).Single().Title != "Second") throw new Exception("History save failed.");
        File.WriteAllText(path, "{broken");
        if (Load(path).Single().Title != "First") throw new Exception("History recovery failed.");
    }
}
