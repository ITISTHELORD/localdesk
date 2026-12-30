using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class NativeAssetDecoders
{
    internal static string? Blender()=>Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation"))?Directory.EnumerateDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation"),"Blender*").OrderByDescending(x=>x).Select(x=>Path.Combine(x,"blender.exe")).FirstOrDefault(File.Exists):null;
    internal static string UsdPython=>Path.Combine(PreviewAssets.Runtime,"usd","venv","Scripts","python.exe");
    const string UsdCode="""
import sys,json
from pxr import Sdf
layer=Sdf.Layer.FindOrOpen(sys.argv[1])
if not layer: raise RuntimeError("USD layer could not be opened")
items=[]
def visit(path):
    if len(items)>=30:return
    if path.IsPropertyPath():
        times=layer.ListTimeSamplesForPath(path)
        if times:items.append(dict(property=str(path),samples=len(times),first=float(times[0]),last=float(times[-1])))
layer.Traverse(Sdf.Path.absoluteRootPath,visit)
print("LOCALDESK_ASSET "+json.dumps(dict(kind="USD authored layer",sampled_properties=items,reported_cap=30)))
""";
    const string BlenderCode="""
import bpy,json
actions=[dict(name=a.name,first=float(a.frame_range[0]),last=float(a.frame_range[1])) for a in list(bpy.data.actions)[:30]]
print("LOCALDESK_ASSET "+json.dumps(dict(kind="Blender data blocks",action_count=len(bpy.data.actions),actions=actions,armatures=len(bpy.data.armatures),objects=len(bpy.data.objects),scenes=len(bpy.data.scenes))))
""";
    internal static async Task<string?> Decode(ZipArchiveEntry entry,string? python,string? blender,CancellationToken ct)
    {
        var ext=Path.GetExtension(entry.Name).ToLowerInvariant();
        if(entry.Length<=0||entry.Length>25L*1024*1024)return null;
        bool blend=ext==".blend";
        if(!blend&&ext is not (".usd" or ".usdc"))return null;
        var executable=blend?blender:python;if(string.IsNullOrEmpty(executable)||!File.Exists(executable))return null;
        var dir=Path.Combine(Path.GetTempPath(),"LocalDesk-asset-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            var path=Path.Combine(dir,"asset"+ext);
            using(var src=entry.Open())using(var dst=File.Create(path)){
                var buffer=new byte[65536];long total=0;int n;
                while((n=await src.ReadAsync(buffer,ct))>0){total+=n;if(total>25L*1024*1024)throw new IOException("Asset exceeds decoder cap.");await dst.WriteAsync(buffer.AsMemory(0,n),ct);}
            }
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=dir};
            if(blend)foreach(var a in new[]{"--background","--factory-startup","--disable-autoexec",path,"--python-expr",BlenderCode})start.ArgumentList.Add(a);
            else foreach(var a in new[]{"-I","-c",UsdCode,path})start.ArgumentList.Add(a);
            using var proc=Process.Start(start)??throw new IOException("Decoder did not start.");
            async Task<string> Drain(StreamReader reader){var sb=new StringBuilder();var buffer=new char[4096];int n;while((n=await reader.ReadAsync(buffer,timeout.Token))>0){if(sb.Length<64000)sb.Append(buffer,0,Math.Min(n,64000-sb.Length));}return sb.ToString();}
            try{
                var stdout=Drain(proc.StandardOutput);var stderr=Drain(proc.StandardError);await proc.WaitForExitAsync(timeout.Token);await Task.WhenAll(stdout,stderr);
                var marker=(await stdout).Split('\n').LastOrDefault(s=>s.StartsWith("LOCALDESK_ASSET ",StringComparison.Ordinal));
                if(proc.ExitCode!=0||marker==null)return "Native decoder did not return metadata (exit "+proc.ExitCode+").";
                var parsed=JsonNode.Parse(marker["LOCALDESK_ASSET ".Length..]);if(parsed==null)return null;
                return (blend?"Decoded Blender action metadata (embedded scripts disabled; no scene saved): ":"Decoded USD authored layer time samples (no composed stage or external asset traversal): ")+parsed.ToJsonString();
            }finally{if(!proc.HasExited){try{proc.Kill(true);await proc.WaitForExitAsync();}catch(InvalidOperationException){}}}
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return "Native decoder timed out; animation data not verified.";}
        catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception){return "Native decoder unavailable: "+AdaptiveIntelligence.ClipReason(e.Message);}
        finally{try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
