using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
namespace LocalDesk;
internal sealed record CopyTests(int Exit,int Passed,int Failed,string Log) {
    internal bool Verified=>Exit==0&&Passed>0&&Failed==0;
    internal string Summary=>Verified?$"Tests passed · {Passed}":Exit!=0||Failed>0?$"Tests need attention · {Passed} passed, {Failed} failed · exit {Exit}":"No passing tests confirmed. Check the test log.";
    internal static async Task<CopyTests> Run(string target,string folder,string output,CancellationToken ct){
        if(!File.Exists(target)||WorkspaceScope.RelativeFile(folder,target)==null||WorkspaceScope.HasReparsePoint(target))throw new IOException("Build target changed.");
        var spec=CopyBuild.Command(target);
        bool rust=ProjectEvidence.IsCargo(target);
        string results=Directory.CreateDirectory(Path.Combine(output,"tests-"+Guid.NewGuid().ToString("N"))).FullName;
        var log=Path.Combine(results,"run.log");
        string[] args=rust?["test","--locked","--offline","--manifest-path",target]:
            ["test",target,"-c","Release","--no-build","--no-restore","--nologo","--logger","trx","--results-directory",results];
        var run=await ProjectEvidence.RunCheckProcess(spec.Command,folder,args,log,ct);
        var counts=Verification.TestCounts(results);
        if(rust){
            counts=(0,0);
            foreach(string line in File.ReadLines(log).Take(24000)){
                var match=Regex.Match(line,@"^test result: (?:ok|FAILED)\. (\d{1,6}) passed; (\d{1,6}) failed;");
                if(match.Success){counts.Passed+=int.Parse(match.Groups[1].Value);counts.Failed+=int.Parse(match.Groups[2].Value);}
            }
        }
        return new(run.ExitCode,counts.Passed,counts.Failed,log);
    }
    internal static bool Output(string root,string path){
        if(!Path.IsPathFullyQualified(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(path)||
            path.StartsWith(@"\\")||WorkspaceScope.HasReparsePoint(path)||WorkspaceScope.RelativeFile(root,path) is not {} relative)return false;
        string rel="/"+relative.Replace('\\','/')+"/";
        return rel.Contains("/bin/Release/",StringComparison.OrdinalIgnoreCase)||rel.Contains("/target/debug/",StringComparison.OrdinalIgnoreCase);
    }
}
public sealed partial class MainWindow {
    async Task LaunchCopyOutput(Window owner,Conversation chat){
        try{
            var pick=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose a trusted program built in this copy",
                AllowMultiple=false,SuggestedStartLocation=await owner.StorageProvider.TryGetFolderFromPathAsync(chat.Project),
                FileTypeFilter=[new FilePickerFileType("Windows program"){Patterns=["*.exe"]}]});
            if(pick.Count!=1)return;
            string file=pick[0].Path.LocalPath;
            if(!CopyTests.Output(chat.Project,file))throw new IOException("Choose a non-linked program under bin/Release or target/debug in this copy.");
            _=new WorkingCopy(chat,store.Root);
            using var hold=File.OpenRead(file);
            var prompt=UtilityWindow("Run this program once?",610,320);
            prompt.Content=new ScrollViewer{Content=new StackPanel{Spacing=16,Margin=new Thickness(20),Children={
                MenuLabel("Confirm desktop launch"),EvidenceText(file),
                EvidenceText("This runs the selected executable as your Windows user with access outside the copy. Only open a program you trust. No arguments or model control are provided."),
                new WrapPanel{ItemSpacing=8,Children={Button("Cancel",(_,_)=>prompt.Close(false)),Button("Run once",(_,_)=>prompt.Close(true))}}}}};
            if(await prompt.ShowDialog<bool>(owner)&&current==chat&&CopyTests.Output(chat.Project,file)){
                using var process=Process.Start(new ProcessStartInfo(file){WorkingDirectory=Path.GetDirectoryName(file)!,UseShellExecute=false});
                AddActivity("desktop","Launched by user · "+Path.GetRelativePath(chat.Project,file));
            }
        }catch(Exception e){status.Text=e.Message;AddActivity("desktop",e.Message);}
    }
}