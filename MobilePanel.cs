using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QRCoder;
namespace LocalDesk;

public sealed partial class MainWindow
{
    MobileServer? mobile;
    Button phoneNav=null!;
    Window? phonePanel;
    string phoneNote="Connect your PC and iPhone to Tailscale with the same account.";
    bool linking;
    readonly Dictionary<string,string> phoneProjects=new();
    static string PhoneId()=>Guid.NewGuid().ToString("N");
    void PhoneInfo(string value)=>Dispatcher.UIThread.Post(()=>phoneNote=value);
    async Task DisablePhone(){
        var old=mobile;mobile=null;phoneProjects.Clear();
        phoneNav.Content="iPhone companion";
        phoneNote="Sharing is off. Trusted apps can reconnect when you turn it back on.";
        if(old!=null)await old.DisposeAsync();
    }
    void ShareProject(string folder){
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith(@"\\")||!Directory.Exists(folder)||WorkspaceScope.IsBroad(folder,preferences.Folder)||
           WorkspaceScope.HasReparsePoint(folder)||!Path.GetPathRoot(folder)!.Contains(':'))
            throw new PhoneError("Choose a specific local project folder without links.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(phoneProjects.Values.Contains(root,StringComparer.OrdinalIgnoreCase))return;
        phoneProjects[PhoneId()]=root;
    }
    void PhonePanel(bool start=false){
        if(phonePanel!=null){phonePanel.Activate();return;}
        var dialog=phonePanel=UtilityWindow("LocalDesk 2.4.1  /  iPhone companion",620,816);
        var body=new StackPanel{Spacing=10,Margin=new Thickness(25,18)};
        var note=EvidenceText(phoneNote);
        var qr=new Image{Width=184,Height=184,Stretch=Stretch.Uniform};
        var code=new TextBlock{FontFamily=new FontFamily("Consolas"),FontSize=32,Foreground=Brush("#9CE4C1"),FontWeight=FontWeight.Bold};
        var link=new SelectableTextBlock{TextWrapping=TextWrapping.Wrap,FontSize=13};
        var instructions=new StackPanel{Spacing=10};
        instructions.Children.Add(EvidenceText("1   In LocalDesk Pocket, enter the PC address below. For Home Screen alerts, scan in Safari and add to Home Screen."));
        instructions.Children.Add(EvidenceText("2   Enter a code once in each app. Use New code for the second app or if the code expires after 10 minutes."));
        instructions.Children.Add(code);
        var hero=new Grid{ColumnDefinitions=new("190,*"),ColumnSpacing=18};
        hero.Children.Add(qr);Grid.SetColumn(instructions,1);hero.Children.Add(instructions);
        var controls=new WrapPanel{ItemSpacing=8,LineSpacing=6};
        var actions=new WrapPanel{ItemSpacing=8,LineSpacing=6};
        var projects=new StackPanel{Spacing=6};
        void RefreshRoots(){
            projects.Children.Clear();
            if(phoneProjects.Count==0)projects.Children.Add(EvidenceText("Choose a project here to enable its chats, files and agent on your phone."));
            foreach(var pair in phoneProjects){
                var row=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=6};
                row.Children.Add(EvidenceText(pair.Value));
                var del=Button("Remove",(_,_)=>{
                    if(busy||sendingRequest||session.Pending.Count>0){phoneNote="Finish your active and queued work before removing this project.";return;}
                    var removed=pair.Value;phoneProjects.Remove(pair.Key);
                    try{mobile?.SaveFolders(phoneProjects.Values);}catch{phoneProjects[pair.Key]=removed;phoneNote="Could not save this change. Stop sharing to block access.";}
                    RefreshRoots();
                });
                Grid.SetColumn(del,1);row.Children.Add(del);projects.Children.Add(row);
            }
        }
        void Add(string path){try{
            ShareProject(path);RefreshRoots();mobile?.SaveFolders(phoneProjects.Values);
        }catch(Exception e){phoneNote=e.Message;}}
        async Task Begin(){
            if(linking||mobile!=null)return;
            linking=true;phoneNote="Checking Tailscale and starting a private HTTPS connection…";
            try{
                var instance=await MobileServer.Start(PhoneRequest,PhoneInfo,store.Root);
                if(closingWorkspace){await instance.DisposeAsync();return;}
                mobile=instance;phoneNav.Content="iPhone  ·  sharing on";
                foreach(var path in instance.Folders)try{ShareProject(path);}catch{phoneNote="An unavailable folder was skipped.";}
                RefreshRoots();instance.SaveFolders(phoneProjects.Values);
            }catch(Exception e){phoneNote="Sharing unavailable. "+e.Message;}
            finally{linking=false;}
        }
        var toggle=Button("Start private sharing",async(_,_)=>{if(mobile!=null)await DisablePhone();else await Begin();},"#26514B");
        var reset=Button("New code",(_,_)=>{mobile?.Issue();phoneNote="New code valid for 10 minutes. Pairing replaces only the app of the same type.";});
        var forget=Button("Forget all",(_,_)=>{
            try{mobile?.ForgetAll();phoneProjects.Clear();RefreshRoots();phoneNote="All pairings and shared folders removed. Use New code to pair again.";}
            catch{phoneNote="Could not remove saved access. Stop sharing and check permissions.";}
        });
        var enable=Button("Enable HTTPS",(_,_)=>{if(mobile?.EnableUrl is {} url)Process.Start(new ProcessStartInfo(url){UseShellExecute=true});});
        controls.Children.Add(toggle);controls.Children.Add(reset);controls.Children.Add(forget);controls.Children.Add(enable);
        actions.Children.Add(Button("Choose project…",async(_,_)=>{
            var selected=await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Share this project with your iPhone",AllowMultiple=false});
            if(selected.FirstOrDefault()?.TryGetLocalPath() is {} dir)Add(dir);
        }));
        if(current.Mode=="agent"&&Directory.Exists(current.Project))actions.Children.Add(Button("Use current project",(_,_)=>Add(current.Project)));
        if(Projects.Items.Count>0){
            var select=new ComboBox{ItemsSource=Projects.Items.Select(x=>x.Folder).Where(Directory.Exists).ToList(),PlaceholderText="Saved projects",MaxWidth=260};
            select.SelectionChanged+=(_,_)=>{if(select.SelectedItem is string path)Add(path);};
            actions.Children.Add(select);
            actions.Children.Add(Button("Share all saved projects",(_,_)=>{
                int failed=0;
                foreach(var p in Projects.Items)try{ShareProject(p.Folder);}catch{failed++;}
                RefreshRoots();
                try{mobile?.SaveFolders(phoneProjects.Values);phoneNote=$"{phoneProjects.Count} shared projects. {failed} unavailable or blocked.";}
                catch(Exception e){phoneNote=e.Message;}
            }));
        }
        body.Children.Add(new TextBlock{Text="iPhone companion",FontSize=25,FontWeight=FontWeight.SemiBold});
        body.Children.Add(EvidenceText("Private via Tailscale  ·  Pocket and one Home Screen app can stay paired for 180 days of inactivity. Both can access chats, writing, shared projects and command approvals."));
        body.Children.Add(controls);body.Children.Add(note);body.Children.Add(hero);body.Children.Add(link);
        body.Children.Add(new TextBlock{Text="Shared folders · remembered on this PC",FontSize=17,FontWeight=FontWeight.SemiBold});
        body.Children.Add(actions);body.Children.Add(projects);RefreshRoots();
        body.Children.Add(EvidenceText("Keep LocalDesk open and the PC awake. Closing this panel keeps sharing active. Stop sharing or quit LocalDesk to disconnect. Removing a folder limits phone access to that project. An approved command can affect other files on Windows."));
        body.Children.Add(Button("Done",(_,_)=>dialog.Close()));
        dialog.Content=new ScrollViewer{Content=body};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        string? last=null;
        void Sync(){
            toggle.IsEnabled=!linking;toggle.Content=mobile==null?"Start private sharing":"Stop sharing";
            forget.IsVisible=reset.IsVisible=mobile?.Active==true;enable.IsVisible=mobile?.EnableUrl!=null;
            note.Text=phoneNote+(mobile?.Paired==true?"  ·  "+mobile.ClientList+"  ·  "+mobile.PushStatus:"");
            dialog.Title=mobile?.Paired==true?"LocalDesk 2.4.1  /  iPhone paired":"LocalDesk 2.4.1  /  iPhone companion";
            hero.IsVisible=link.IsVisible=mobile?.Active==true;
            if(mobile==null)return;
            link.Text=mobile.Origin+"/";code.Text=mobile.Pairing;
            if(last!=mobile.Origin){
                last=mobile.Origin;
                using var generator=new QRCodeGenerator();using var matrix=generator.CreateQrCode(last+"/",QRCodeGenerator.ECCLevel.M);
                using var png=new PngByteQRCode(matrix);using var stream=new MemoryStream(png.GetGraphic(7));
                qr.Source=new Bitmap(stream);
            }
        }
        timer.Tick+=(_,_)=>Sync();
        dialog.Closed+=(_,_)=>{timer.Stop();phonePanel=null;};
        Sync();timer.Start();dialog.Show(this);
        if(start)_=Begin();
    }
}