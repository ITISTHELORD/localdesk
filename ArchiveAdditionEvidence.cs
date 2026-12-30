using System.IO.Compression;
using System.Security.Cryptography;
namespace LocalDesk;
internal static class ArchiveAdditionEvidence{
    // Bounded positive matches only; matching content cannot prove the method of creation.
    internal static List<VerifiedFile> Classify(string root,List<VerifiedFile> changes){
        var added=changes.Where(f=>f.Change=="Added"&&f.AfterHash!=null&&WorkspaceScope.RelativeFile(root,f.Path)!=null).Take(120).ToArray();
        if(added.Length==0||WorkspaceScope.HasReparsePoint(root))return changes;
        var found=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try{
            foreach(var path in Directory.EnumerateFiles(root,"*.zip").Take(4)){
                if(WorkspaceScope.HasReparsePoint(path)||new FileInfo(path).Length>256L*1024*1024)continue;
                using var zip=ZipFile.OpenRead(path);
                if(zip.Entries.Count>20000)continue;
                foreach(var e in zip.Entries.Where(e=>e.Name.Length>0&&e.Length<=256*1024).Take(1000)){
                    if(e.FullName.Contains(':')||e.FullName.StartsWith('/')||e.FullName.StartsWith('\\')||e.FullName.Split('/','\\').Contains(".."))continue;
                    var matches=added.Where(a=>!found.ContainsKey(a.Path)&&Path.GetFileName(a.Path).Equals(e.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(matches.Length==0)continue;
                    using var st=e.Open();
                    byte[] data=new byte[(int)e.Length];st.ReadExactly(data);if(st.ReadByte()!=-1)continue;
                    var hash=Convert.ToHexString(SHA256.HashData(data));
                    foreach(var f in matches.Where(f=>f.AfterHash==hash))found[f.Path]=Path.GetFileName(path)+"!"+e.FullName;
                }
            }
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
        return changes.Select(f=>found.TryGetValue(f.Path,out var source)?f with{ArchiveMatch=source}:f).ToList();
    }
    internal static void Check(string root){
        string folder=Path.Combine(root,"archive-additions-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try{
            string zip=Path.Combine(folder,"source.zip");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)){using var w=new StreamWriter(z.CreateEntry("src/file.js").Open(),new System.Text.UTF8Encoding(false));w.Write("original");}
            var hash=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("original")));
            var f=new VerifiedFile(Path.Combine(folder,"extracted","file.js"),"Added",null){AfterHash=hash};
            var changed=f with{AfterHash=new string('0',64)};
            if(Classify(folder,[f]).Single().ArchiveMatch!="source.zip!src/file.js"||Classify(folder,[changed]).Single().ArchiveMatch!=null)throw new IOException("Archive addition evidence regression.");
        }finally{Directory.Delete(folder,true);}
    }
}
