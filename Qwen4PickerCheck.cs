using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateQwen4PickerCheck(string directory,IClassicDesktopStyleApplicationLifetime app)
    {
        Directory.CreateDirectory(directory);
        var root=Path.Combine(directory,"fixture-"+Guid.NewGuid().ToString("N"));
        var data=new ChatStore(root);
        new DeskSettings { WorkingFolder=root,StartInAgent=false,RunNotifications=false,DefaultEffortMode="Manual",AutoRouteNewChats=false,AutomaticModelHandoff=false }.Save(root);
        var w=new MainWindow(true,new OllamaClient(),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        var report=Path.Combine(directory,"result.txt");
        w.Opened+=async(_,_)=>{
            try{
                if(Qwen4Preset.MemoryBlock(17999,15000,1,true)==null||
                    Qwen4Preset.MemoryBlock(20000,13299,1,true)==null||
                    Qwen4Preset.MemoryBlock(20000,14000,26,true)==null||
                    Qwen4Preset.MemoryBlock(18000,13300,25,true)!=null||
                    Qwen4Preset.MemoryBlock(2499,1000,90,false)==null||
                    Qwen4Preset.MemoryBlock(2500,849,90,false)==null)
                    throw new Exception("Memory/usage boundaries did not match profile.");
                await Task.Delay(350);
                w.current.Mode="chat";w.mode.SelectedIndex=0;
                w.current.ContextTokens=8192;w.current.OutputTokens=512;
                var prev=w.current.Model;
                var uri=w.ollama.Http.BaseAddress;
                w.SyncMainModelPicker();
                var choice=w.model.ItemsSource!.OfType<LocalModel>().Single(m=>m.Id==Qwen4Preset.Id);
                if(w.nativeServer!=null)throw new Exception("Picker caused a passive launch.");
                File.WriteAllText(report,"dropdown listed (no passive launch)\n");
                w.model.SelectedItem=choice;
                for(int i=0;i<240&&w.busy&&w.beforeQwen==null;i++)await Task.Delay(500);
                if(w.beforeQwen==null||w.nativeServer==null||w.current.Model!=NativeLlama.Alias)
                    throw new Exception("Dropdown entry did not start native model: "+w.status.Text);
                if(w.model.SelectedItem is not LocalModel shown||shown.Name!=Qwen4Preset.Label)
                    throw new Exception("Dropdown no longer shows Qwen4 after native launch.");
                File.AppendAllText(report,"native startup and selected label passed\n");
                w.input.Text="Reply with exactly PICKER_OK. No explanation.";
                await w.Send();
                var answer=w.current.Messages.LastOrDefault(m=>m.Role=="assistant")?.Text??"";
                if(!answer.Contains("PICKER_OK",StringComparison.Ordinal)||w.beforeQwen==null)
                    throw new Exception("Desktop chat failed: "+w.status.Text+" / "+answer);
                File.AppendAllText(report,"real desktop Send passed: "+answer+"\n");
                var file = Path.Combine(root, "ExampleMaterials.cs");
                File.WriteAllLines(file, Enumerable.Repeat("// OUTSIDE_EXCERPT",72)
                    .Concat(["var floor = ReadMaterial();", "Finish(floor);", "return;"]));
                byte[] original=File.ReadAllBytes(file);
                var excerpt=await w.ReviewQwenFile(file,QwenExcerptReader.Budget,73,3,checkPreview:true)??throw new Exception("Preview approval did not capture its text.");
                var request=QwenExcerptReader.Request("Which source material is passed to Finish at line 74? Answer with the variable name only.",[excerpt]);
                if(excerpt.First!=73||excerpt.Last!=75||!excerpt.Preview.Contains("74:")||!request.Contains(excerpt.Preview,StringComparison.Ordinal)||request.Contains(Path.GetDirectoryName(file)!))
                    throw new Exception("Excerpt framing, preview or path redaction failed.");
                var synthetic=Path.Combine(root,"fixture.txt");
                File.WriteAllText(synthetic,"before\nnot included\n");
                var frozen=QwenExcerptReader.Read(synthetic,1,1,QwenExcerptReader.Budget);
                File.WriteAllText(synthetic,"updated after approval\n");
                if(!frozen.Preview.Contains("before")||frozen.Preview.Contains("updated")||frozen.Preview.Contains("not included"))
                    throw new Exception("Snapshot changed or included unapproved lines.");
                try{QwenExcerptReader.Read(root,1,1,QwenExcerptReader.Budget);throw new Exception("Directory accepted");}catch(IOException){}
                var huge=Path.Combine(root,"large.txt");File.WriteAllBytes(huge,new byte[QwenExcerptReader.FileLimit+1]);
                try{QwenExcerptReader.Read(huge,1,1,QwenExcerptReader.Budget);throw new Exception("Oversized input accepted");}catch(IOException){}
                w.AddQwenExcerpt(excerpt);
                w.input.Text="Which variable is passed as the source material to Finish at line 74? Reply only with the variable name.";
                await w.Send();
                var reviewed=w.current.Messages.LastOrDefault(m=>m.Role=="assistant")?.Text??"";
                if(!reviewed.Contains("floor",StringComparison.OrdinalIgnoreCase)||w.qwenExcerpts.Count!=0
                    ||w.current.Messages.Any(m=>m.Files.Count!=0||m.Text.Contains("OUTSIDE_EXCERPT",StringComparison.Ordinal))
                    ||!File.ReadAllBytes(file).SequenceEqual(original))
                    throw new Exception("Live excerpt scope, answer, consumption, or source preservation failed: "+reviewed);
                File.AppendAllText(report,"PASS: reviewed fixture lines 73 to 75, actual Qwen4 reply: "+reviewed+
                    "; no payload saved as attachment, original unchanged.\n");
                w.mode.SelectedIndex=1;
                if(w.beforeQwen!=null||w.nativeServer!=null||w.current.Model!=prev||w.current.ContextTokens!=8192||
                    w.current.OutputTokens!=512||w.ollama.Http.BaseAddress!=uri)
                    throw new Exception("Agent-mode transition did not restore previous connection/profile.");
                File.AppendAllText(report,"PASS: dropdown, actual reply and safe release / restore\n");
                app.Shutdown(0);
            }catch(Exception e){File.AppendAllText(report,"FAIL: "+e);app.Shutdown(1);}
        };
        return w;
    }
}
