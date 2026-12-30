using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class SemanticMemory
{
    static string Cache(string root)=>Path.Combine(root,"memory-vectors.json");
    internal static void Clear(string root)=>File.Delete(Cache(root));
    internal static async Task<string> Retrieve(string root,IEnumerable<MemoryRecord> records,string prompt,string scope,OllamaClient client,CancellationToken ct)
    {
        if(client.Compatible||client.Http.BaseAddress?.IsLoopback!=true)return MemoryLibrary.Retrieve(records,prompt,scope);
        var eligible=records.Where(m=>m.Scope.Length==0||string.Equals(m.Scope,scope,StringComparison.OrdinalIgnoreCase)).OrderByDescending(m=>m.Pinned).ThenByDescending(m=>m.UpdatedUtc).Take(200).ToArray();
        if(eligible.Length==0||string.IsNullOrWhiteSpace(prompt))return "";
        var digest=await QualitySuite.Digest(client,DocumentIndex.EmbeddingModel,ct)??throw new IOException("Local embedding model unavailable.");
        var keys=eligible.Select(m=>PersistentVectors.Hash(m.Tags+"\n"+m.Text)).ToArray();
        var cache=PersistentVectors.Read(Cache(root),digest);
        var query=(await DocumentIndex.Embed(client,[prompt[..Math.Min(prompt.Length,6000)]],ct)).Single();
        bool Valid(float[] v)=>v.Length==query.Length&&v.All(float.IsFinite);
        if(!query.All(float.IsFinite))throw new IOException("Invalid query vector.");
        var missing=eligible.Select((m,i)=>(m,i)).Where(x=>!cache.TryGetValue(keys[x.i],out var v)||!Valid(v)).ToArray();
        foreach(var group in missing.Chunk(16))
        {
            var vectors=await DocumentIndex.Embed(client,group.Select(x=>x.m.Tags+"\n"+x.m.Text).ToArray(),ct);
            for(int i=0;i<group.Length;i++){if(!Valid(vectors[i]))throw new IOException("Invalid memory vector.");cache[keys[group[i].i]]=vectors[i];}
        }
        var active=records.Select(m=>PersistentVectors.Hash(m.Tags+"\n"+m.Text)).ToHashSet();
        foreach(var k in cache.Keys.Where(k=>!active.Contains(k)).ToArray())cache.Remove(k);
        try{PersistentVectors.Save(Cache(root),digest,cache);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return Rank(eligible,eligible.Select((m,i)=>DocumentIndex.Similarity(query,cache[keys[i]])).ToArray());
    }
    internal static string Rank(MemoryRecord[] records,double[] scores)
    {
        var sb=new System.Text.StringBuilder();
        foreach(var row in records.Select((m,i)=>(m,score:scores[i])).Where(x=>x.m.Pinned||x.score>=0.43).OrderByDescending(x=>x.score+(x.m.Pinned?0.25:0)).Take(12))
        {
            var line=(row.m.Tags.Length>0?"["+row.m.Tags+"] ":"")+row.m.Text;
            if(sb.Length+line.Length+1<=2400)sb.AppendLine(line);
        }
        return sb.ToString();
    }
    internal static void Check()
    {
        var records=new[]{new MemoryRecord("1","","","Relevant",false,DateTime.UtcNow),new MemoryRecord("2","","","Noise",false,DateTime.UtcNow),new MemoryRecord("3","","","Pinned",true,DateTime.UtcNow)};
        var result=Rank(records,[0.7,0.2,0.1]);if(!result.Contains("Relevant")||result.Contains("Noise")||!result.Contains("Pinned"))throw new Exception("Semantic memory ranking failed.");
    }
}
