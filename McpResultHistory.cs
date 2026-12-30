using System.Text.Json;

namespace LocalDesk;

internal sealed record McpCompletedResult(string Id, DateTime CompletedUtc, string Tool, string Endpoint,
    string? Result, bool ResultTruncated);

internal static class McpResultHistory
{
    internal const int Limit=12, MaximumResultCharacters=16000;
    internal static readonly TimeSpan Retention=TimeSpan.FromDays(7);
    static string DirectoryFor(string root,string chat,string project)
    {
        var scope=JsonSerializer.Serialize(new[]{chat,Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).ToUpperInvariant()});
        return Path.Combine(root,"mcp-completed",PersistentVectors.Hash(scope));
    }
    static string FileFor(string folder,string id)
    {
        if(id.Length!=32||!Guid.TryParseExact(id,"N",out _))throw new IOException("Invalid recovery result identity.");
        return Path.Combine(folder,id+".json");
    }
    internal static McpCompletedResult Save(string root,string chat,string project,string tool,string endpoint,
        string result,bool retain)
    {
        if(!LocalMcp.TryEndpoint(endpoint,out var uri))throw new IOException("Invalid local server for result history.");
        var serverOrigin=uri!.GetLeftPart(UriPartial.Authority);
        var now=DateTime.UtcNow;
        var folder=DirectoryFor(root,chat,project);
        Directory.CreateDirectory(folder);
        var record=new McpCompletedResult(Guid.NewGuid().ToString("N"),now,tool,serverOrigin,
            retain?result[..Math.Min(result.Length,MaximumResultCharacters)]:null,retain&&result.Length>MaximumResultCharacters);
        var path=FileFor(folder,record.Id);
        var temporary=path+".tmp";
        try
        {
            using (var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,record);
                stream.Flush(true);
            }
            File.Move(temporary,path);
        }
        finally
        {
            try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        Load(root,chat,project,now);
        return record;
    }
    internal static McpCompletedResult[] Load(string root,string chat,string project,DateTime? clock=null)
    {
        var folder=DirectoryFor(root,chat,project);
        if(!Directory.Exists(Path.Combine(root,"mcp-completed")))return [];
        var cutoff=(clock??DateTime.UtcNow)-Retention;
        PruneExpired(root,cutoff);
        if(!Directory.Exists(folder))return [];
        var rows=new List<(string Path,McpCompletedResult Record)>();
        foreach(var path in Directory.EnumerateFiles(folder,"*.json"))
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out _))continue;
            try
            {
                var info=new FileInfo(path);

                if(info.Length<=0||info.Length>128*1024)continue;
                using var input=File.OpenRead(path);
                if(JsonSerializer.Deserialize<McpCompletedResult>(input) is not { } row||
                    !string.Equals(Path.GetFileNameWithoutExtension(path),row.Id,StringComparison.Ordinal)||
                    string.IsNullOrWhiteSpace(row.Tool)||row.Tool.Length>128||!LocalMcp.TryEndpoint(row.Endpoint,out var origin)||
                    !string.Equals(row.Endpoint,origin!.GetLeftPart(UriPartial.Authority),StringComparison.Ordinal)||
                    row.Result?.Length>MaximumResultCharacters)continue;
                if(row.CompletedUtc<cutoff){input.Dispose();File.Delete(path);continue;}
                rows.Add((path,row));
            }
            catch(FileNotFoundException){}
            catch(JsonException){}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        var sorted=rows.OrderByDescending(row=>row.Record.CompletedUtc).ThenByDescending(row=>row.Record.Id).ToArray();
        foreach(var extra in sorted.Skip(Limit))
        {
            try{File.Delete(extra.Path);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return sorted.Take(Limit).Select(row=>row.Record).ToArray();
    }
    static void PruneExpired(string root,DateTime cutoff)
    {
        // Sweep across chat scopes on use, including histories no longer reachable through a chat.
        // Never follow directory or file links.
        var options=new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true};
        foreach(var folder in Directory.EnumerateDirectories(Path.Combine(root,"mcp-completed"),"*",options))
        {
            var name=Path.GetFileName(folder);
            if(name.Length!=64||!name.All(Uri.IsHexDigit))continue;
            foreach(var path in Directory.EnumerateFiles(folder,"*",options))
            {
                var namePart=Path.GetFileName(path);
                if(!namePart.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&
                   !namePart.EndsWith(".json.tmp",StringComparison.OrdinalIgnoreCase))continue;
                if(!Guid.TryParseExact(namePart[..namePart.IndexOf('.')],"N",out _))continue;
                try{if(File.GetLastWriteTimeUtc(path)<cutoff)File.Delete(path);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }

    internal static void Delete(string root,string chat,string project,string id)
        =>File.Delete(FileFor(DirectoryFor(root,chat,project),id));
}

