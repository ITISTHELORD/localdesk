using System.Diagnostics;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class TestApiCompilation
{
    static readonly (string Name,string Sha256)[] References=[
        ("xunit.abstractions.dll","3166dc70323fb30ccf1cedb0fe86f2ad122c46d254542342d90386efc4c9285c"),
        ("xunit.assert.dll","bcd9711b22d227ac8cd4c1568e72433a0f576d2ec8aae64ac508081892015b1d"),
        ("xunit.core.dll","2f7feeec8c6dec7df684c25fb80aadb292b963d09723460f03d53c5ad2088acc")];
    internal static async Task<ChatCompileResult> Compile(string dotnet,string compiler,string refs,string dir,string[] tests,int files,CancellationToken ct){
        if(tests.Length>12||tests.Sum(s=>s.Length)>60000)return new("Not compiled","Test sources exceed bounded size.",files,tests.Length);
        if(tests.Any(s=>!Regex.IsMatch(s,@"\busing\s+Xunit\b|\[(?:Fact|Theory)\]")))return new("Not compiled","Only xUnit compatibility checks supported.",files,tests.Length);
        var psi=new ProcessStartInfo(dotnet){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"exec",compiler,"/noconfig","/nostdlib+","/target:library","/langversion:latest","/nullable:enable","/nologo","/out:"+Path.Combine(dir,"tests.dll"),"/reference:"+Path.Combine(dir,"candidate.dll")})psi.ArgumentList.Add(a);
        foreach(var r in Directory.EnumerateFiles(refs,"*.dll").OrderBy(x=>x))psi.ArgumentList.Add("/reference:"+r);
        // References come from fixed, signature-verified NuGet packages shipped with
        // LocalDesk. Never restore or run generated code. Verify and copy reference bytes
        // into the same disposable compiler workspace to avoid path substitution.
        foreach(var reference in References){
            string path=Path.Combine(AppContext.BaseDirectory,"Assets","TestReferences",reference.Name);
            if(!File.Exists(path))return new("Not compiled","Bundled xUnit reference missing: "+reference.Name,files,tests.Length);
            var bytes=await File.ReadAllBytesAsync(path,ct);
            if(!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),reference.Sha256,StringComparison.OrdinalIgnoreCase))
                return new("Not compiled","xUnit reference checksum mismatch: "+reference.Name,files,tests.Length);
            var trusted=Path.Combine(dir,reference.Name);await File.WriteAllBytesAsync(trusted,bytes,ct);psi.ArgumentList.Add("/reference:"+trusted);
        }
        for(int i=0;i<tests.Length;i++){var file=Path.Combine(dir,$"Test{i}.cs");await File.WriteAllTextAsync(file,tests[i],ct);psi.ArgumentList.Add(file);}
        using var time=CancellationTokenSource.CreateLinkedTokenSource(ct);time.CancelAfter(TimeSpan.FromSeconds(25));
        using var proc=Process.Start(psi)??throw new IOException("Unable to start trusted test compiler.");
        var so=proc.StandardOutput.ReadToEndAsync(time.Token);var se=proc.StandardError.ReadToEndAsync(time.Token);
        try{await proc.WaitForExitAsync(time.Token);}catch(OperationCanceledException){try{proc.Kill(true);await proc.WaitForExitAsync();}catch{}if(ct.IsCancellationRequested)throw;return new("Not compiled","Test compiler timed out.",files,tests.Length);}
        string output=((await so)+"\n"+(await se)).Replace(dir+Path.DirectorySeparatorChar,"",StringComparison.OrdinalIgnoreCase);
        return new(proc.ExitCode==0?"Test code compiled":"Test compiler errors",
            (proc.ExitCode==0?"Test code compiled against the separate production assembly.":"Test compiler diagnostics: "+AgentDiscussion.Clip(output,2600))+" Real xUnit 2.9.3 references; test discovery and behavior unverified. No code executed.",files,tests.Length,Regex.Matches(output,@"\berror CS\d+\b").Count);
    }
}
