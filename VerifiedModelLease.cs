using System.Security.Cryptography;
namespace LocalDesk;
// Process-local integrity cache. Keep a read-only sharing lease on the verified file,
// so another ordinary Windows process cannot write, rename or delete it while reused.
// Never trust a timestamp-only cache across app restarts.
internal static class VerifiedModelLease
{
    static readonly SemaphoreSlim Gate=new(1,1);
    static FileStream? held;
    static string? heldPath,heldHash;
    internal static async Task Verify(string path,string expected,CancellationToken ct,Action<string>? progress=null){
        path=Path.GetFullPath(path);
        await Gate.WaitAsync(ct);
        try{
            if(held!=null&&heldPath==path&&heldHash==expected){
                progress?.Invoke("Reusing verified read-only model file for this session.");
                return;
            }
            held?.Dispose();held=null;heldPath=heldHash=null;
            var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            try{
                progress?.Invoke("Verifying full model checksum…");
                var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).ToLowerInvariant();
                if(hash!=expected)throw new IOException("Checksum mismatch: "+Path.GetFileName(path)+". Do not launch an unverified model.");
                held=stream;heldPath=path;heldHash=expected;
            }catch{stream.Dispose();throw;}
        }finally{Gate.Release();}
    }
    internal static void Release(){
        Gate.Wait();try{held?.Dispose();held=null;heldPath=heldHash=null;}finally{Gate.Release();}
    }
    internal static async Task Check(string root,CancellationToken ct){
        var file=Path.Combine(root,"model-lease-fixture-"+Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(file,"verified fixture",ct);
        var hash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file,ct))).ToLowerInvariant();
        try{
            var logs=new List<string>();
            await Verify(file,hash,ct,logs.Add);await Verify(file,hash,ct,logs.Add);
            if(logs.Count!=2||!logs[1].StartsWith("Reusing"))throw new IOException("Verification reuse failed.");
            if(OperatingSystem.IsWindows()){
                bool blocked=false;
                try{using var writer=File.Open(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
                catch(IOException){blocked=true;}
                if(!blocked)throw new IOException("Verified model was writable during its lease.");
            }
            Release();await File.WriteAllTextAsync(file,"changed",ct);
            bool rejected=false;try{await Verify(file,hash,ct);}catch(IOException){rejected=true;}
            if(!rejected)throw new IOException("Modified file accepted.");
        }finally{Release();File.Delete(file);}
    }
}
