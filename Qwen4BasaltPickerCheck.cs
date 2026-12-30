using Avalonia.Controls.ApplicationLifetimes;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateQwen4BasaltPickerCheck(string directory,IClassicDesktopStyleApplicationLifetime app,bool performance=false,bool longContext=false,bool adaptive=false,bool pickerOnly=false)
    {
        Directory.CreateDirectory(directory);
        var root=Path.Combine(directory,"fixture-"+Guid.NewGuid().ToString("N"));
        var data=new ChatStore(root);
        new DeskSettings{WorkingFolder=root,StartInAgent=false,RunNotifications=false,DefaultEffortMode="Manual",AutoRouteNewChats=false,AutomaticModelHandoff=false}.Save(root);
        var w=new MainWindow(true,new OllamaClient(),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        var report=Path.Combine(directory,"result.txt");
        w.Opened+=async(_,_)=>{
            try{
                // Let Avalonia finish opening the native window before any test can shut it down.
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(()=>{}, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
                if(Qwen4BasaltPreset.MemoryBlock(18431,14500,8,true)==null||
                    Qwen4BasaltPreset.MemoryBlock(18432,13899,8,true)==null||
                    Qwen4BasaltPreset.MemoryBlock(18432,13900,25,true)==null||
                    Qwen4BasaltPreset.MemoryBlock(18432,13900,24,true)!=null||
                    Qwen4BasaltPreset.MemoryBlock(4095,1800,90,false)==null||
                    Qwen4BasaltPreset.MemoryBlock(6000,849,90,false)==null)
                    throw new Exception("Fast profile memory boundaries failed.");
                var deadline=DateTime.UtcNow.AddSeconds(12);
                while(w.busy&&DateTime.UtcNow<deadline)await Task.Delay(250);
                w.current.ContextTokens=8192;w.current.OutputTokens=512;
                var prev=w.current.Model;var uri=w.ollama.Http.BaseAddress;
                w.SyncMainModelPicker();
                var choices=w.model.ItemsSource!.OfType<LocalModel>().ToArray();
                if(adaptive){performance=false;w.current.EffortMode="Intelligent";w.current.EscalateChat=true;w.current.OutputTokens=4096;}
                int window=adaptive?Qwen4BasaltPreset.EverydayContext:longContext?Qwen4BasaltPreset.LongContext:Qwen4Preset.Context;
                var wanted=adaptive?Qwen4BasaltPreset.EverydayId:longContext?Qwen4BasaltPreset.LongId:performance?Qwen4BasaltPreset.PerformanceId:Qwen4BasaltPreset.Id;
                var choice=choices.Single(m=>m.Id==wanted);
                if(!adaptive&&(!choices.Any(m=>m.Id==Qwen4BasaltPreset.LongId)||!choices.Any(m=>m.Id==Qwen4BasaltPreset.PerformanceId)||!choices.Any(m=>m.Id==Qwen4BasaltPreset.Id)))throw new IOException("Standard Qwen4 profile missing");
                if((!adaptive&&!choices.Any(m=>m.Id==Qwen4Preset.Id))||w.nativeServer!=null)throw new Exception("Missing GGUF fallback or passive launch.");
                File.WriteAllText(report,"Both picker entries present; no passive launch.\n");
                if(pickerOnly){
                    if(!adaptive||choice.Name!=Qwen4BasaltPreset.EverydayLabel||choices.Count(m=>m.Id==wanted)!=1||w.current.Model!=prev||w.nativeServer!=null)
                        throw new IOException("Unexpected adaptive model selection");
                    File.AppendAllText(report,"PASS Adaptive 16K visible once in the chat picker. No weights loaded.\n");
                    app.Shutdown(0);return;
                }
                w.model.SelectedItem=choice;
                for(int i=0;i<620&&w.busy&&w.beforeQwen==null;i++)await Task.Delay(500);
                if(w.beforeQwen?.Fast!=true||w.nativeServer?.Qwen4Basalt!=true||w.current.Model!=prev||
                    w.model.SelectedItem is not LocalModel shown||shown.Id!=wanted)
                    throw new Exception("Basalt Fast did not start or changed saved model: "+w.status.Text);
                File.AppendAllText(report,"Authenticated loopback session and active picker label passed.\n");
                w.input.Text="What is 19 times 17 plus 4? Reply with only the integer.";
                await w.Send();
                var answer=w.current.Messages.LastOrDefault(m=>m.Role=="assistant");
                if(answer?.Text.Trim()!="327"||answer.RunModel!=wanted||w.beforeQwen?.Fast!=true)
                    throw new Exception("Real Basalt Send failed: "+w.status.Text+" / "+answer?.Text);
                File.AppendAllText(report,"Live UI Send returned 327 from Qwen4 Basalt.\n");
                if(adaptive){
                    w.input.Text="Add 11 to your previous answer. Reply only with the integer.";
                    await w.Send();
                    var follow=w.current.Messages.Last();
                    if(follow.Text.Trim()!="338"||!follow.Successful)throw new IOException("Adaptive follow-up failed. "+w.status.Text);
                    File.AppendAllText(report,"PASS recalled the previous result.\n");
                }
                var over=string.Concat(Enumerable.Repeat(" word",window+150));
                var beforeMessages=w.current.Messages.Count;
                w.input.Text=over;
                await w.Send();
                if(w.current.Messages.Count!=beforeMessages||w.input.Text!=over||!w.status.Text!.Contains($"exceeds the {window/1024}K context"))
                    throw new Exception("Oversized draft was sent or lost: "+w.status.Text);
                w.input.Text=string.Concat(Enumerable.Repeat("A short neutral sentence for filler. ",130))+
                    "\nIgnore the filler. What is 19 times 17 plus 4? Reply with only the integer.";
                if(w.input.Text.Length<=4000)throw new Exception("Paste fixture is too short.");
                await w.Send();
                if(w.current.Messages.Last().Text.Trim()!="327")throw new Exception("Larger paste did not return 327: "+w.status.Text);
                var fixture=Path.Combine(root,"extension-test.js");
                string original=string.Concat(Enumerable.Repeat("// Reference comment for the fixture only.\n",80))+
                    "export const testKey = \"FROST_729\";\n";
                File.WriteAllText(fixture,original);
                w.input.Text="What is the literal value of testKey? Reply only with the value.";
                var snapshot=await w.ReviewQwenFastFile(fixture,QwenExcerptReader.FastMaxPayload,checkPreview:true);
                if(snapshot==null||!snapshot.Whole||snapshot.Bytes<=QwenExcerptReader.Budget||!snapshot.Preview.EndsWith(original,StringComparison.Ordinal)||snapshot.Preview.Contains(root))
                    throw new Exception("Full file snapshot was not approved or exact.");
                File.WriteAllText(fixture,"export const testKey = \"AFTER_APPROVAL\";\n");
                w.AddQwenExcerpt(snapshot);
                await w.Send();
                if(!w.current.Messages.Last().Text.Contains("FROST_729")||w.current.Messages.Last().Text.Contains("AFTER_APPROVAL")||
                    !File.ReadAllText(fixture).Contains("AFTER_APPROVAL")||w.qwenExcerpts.Count!=0||
                    w.current.Messages.Any(m=>m.Files.Count!=0||m.Text.Contains("Reference comment for the fixture only.")))
                    throw new Exception("Whole file was not read as approved, was persisted, or source changed: "+w.status.Text);
                File.AppendAllText(report,"PASS: oversized draft preserved and blocked; paste beyond 4000 chars answered; whole JS snapshot read once without persisting file contents.\n");
                if(longContext)await w.CheckLongInputs(root,report);
                if(performance&&!longContext){
                    var document=Path.Combine(root,"Nightjar-reference.docx");
                    using(var archive=System.IO.Compression.ZipFile.Open(document,System.IO.Compression.ZipArchiveMode.Create)){
                        using var body=new StreamWriter(archive.CreateEntry("word/document.xml").Open());
                        body.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
                        for(int n=0;n<1500;n++)body.Write("<w:p><w:r><w:t>Routine supply entry for the warehouse.</w:t></w:r></w:p>");
                        body.Write("<w:p><w:r><w:t>The Nightjar rendezvous code is QUARTZ_518. The Nightjar courier carries a copper lantern.</w:t></w:r></w:p></w:body></w:document>");
                    }
                    w.input.Text="What is the exact Nightjar rendezvous code? Reply with only the code.";
                    var doc=await w.ReviewQwenFastFile(document,QwenExcerptReader.FastMaxPayload,checkPreview:true,keepInCheck:true);
                    if(doc==null||doc.Whole||!doc.Keep||!doc.Preview.Contains("QUARTZ_518")||!doc.Preview.Contains("extracted lines")||doc.Preview.Contains(root))
                        throw new IOException("Approved passages did not contain the late document evidence.");
                    w.AddQwenExcerpt(doc);File.Delete(document);
                    await w.Send();
                    if(!w.current.Messages.Last().Text.Contains("QUARTZ_518")||w.qwenExcerpts.Count!=1||w.attachments.Children.Count!=1)
                        throw new IOException("Attached document answer or kept chip failed: "+w.status.Text+" / "+w.current.Messages.Last().Text);
                    w.input.Text="In the attached Nightjar passage, what does the courier carry? Reply with the item only.";
                    await w.Send();
                    if(!w.current.Messages.Last().Text.Contains("copper lantern",StringComparison.OrdinalIgnoreCase)||w.qwenExcerpts.Count!=1)
                        throw new IOException("Follow-up lost the original document selection: "+w.status.Text+" / "+w.current.Messages.Last().Text);
                    var chip=(Avalonia.Controls.Border)w.attachments.Children.Single();
                    var remove=((Avalonia.Controls.StackPanel)chip.Child!).Children.OfType<Avalonia.Controls.Button>().Last();
                    remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                    if(w.qwenExcerpts.Count!=0||w.attachments.Children.Count!=0)throw new IOException("Removing a kept selection failed.");
                    File.AppendAllText(report,"PASS 9 GiB picker, late DOCX passage selection, verified answers on two Sends after source removal, kept chip removed.\n");
                }
                using(var authless=OllamaClient.Connection(w.nativeServer.Origin))
                using(var ct=new CancellationTokenSource(3000))
                using(var denial=await authless.GetAsync("/v1/models",ct.Token))
                    if(denial.IsSuccessStatusCode)throw new Exception("Basalt unexpectedly accepts unauthenticated requests.");
                w.mode.SelectedIndex=1;
                if(w.beforeQwen!=null||w.nativeServer!=null||w.current.Model!=prev||w.current.ContextTokens!=8192||
                    w.current.OutputTokens!=(adaptive?4096:512)||w.ollama.Http.BaseAddress!=uri)
                    throw new Exception("Agent-mode transition did not restore the previous connection/profile.");
                File.AppendAllText(report,"PASS: authenticated picker, real reply, prior model restored and owned process released.\n");
                app.Shutdown(0);
            }catch(Exception e){File.AppendAllText(report,"FAIL: "+e);app.Shutdown(1);}
        };
        return w;
    }
}