using Avalonia;
using Avalonia.Controls;
using System.Text.Json.Nodes;

namespace LocalDesk;
public sealed record SamplingProfile(double Temperature=0.6, int TopK=20, double TopP=0.95, double MinP=0, double RepeatPenalty=1, int Seed=-1)
{
    internal SamplingProfile Validated()=>new(Math.Clamp(double.IsFinite(Temperature)?Temperature:0.6,0,2),
        Math.Clamp(TopK,0,200),Math.Clamp(double.IsFinite(TopP)?TopP:0.95,0.01,1),
        Math.Clamp(double.IsFinite(MinP)?MinP:0,0,1),Math.Clamp(double.IsFinite(RepeatPenalty)?RepeatPenalty:1,0.5,2),Math.Max(-1,Seed));
    internal static SamplingProfile Preset(string? name)=>name switch
    {
        "Precise / coding"=>new(0.2,20,0.9,0,1,-1),
        "Creative writing"=>new(0.9,50,0.95,0.03,1.05,-1),
        "Deterministic"=>new(0,1,1,0,1,42),
        _=>new()
    };
    internal void Apply(JsonObject data)
    {
        var p=Validated();data["temperature"]=p.Temperature;data["top_k"]=p.TopK;data["top_p"]=p.TopP;
        data["min_p"]=p.MinP;data["repeat_penalty"]=p.RepeatPenalty;
        if(p.Seed>=0)data["seed"]=p.Seed;else data.Remove("seed");
    }
    internal static void Check()
    {
        var p=new SamplingProfile(9,-3,0,5,8,42);var data=new JsonObject();p.Apply(data);
        if(data["temperature"]!.GetValue<double>()!=2||data["top_k"]!.GetValue<int>()!=0||data["seed"]!.GetValue<int>()!=42)throw new Exception("Sampling validation failed.");
        new SamplingProfile().Apply(data);if(data.ContainsKey("seed"))throw new Exception("Random seed override not removed.");
    }
}
public sealed partial class MainWindow
{
    async Task ShowSamplingProfiles()
    {
        if(busy||sendingRequest)return;
        var dialog=UtilityWindow("Inference sampling",690,650);
        var profile=current.Sampling??new SamplingProfile();
        NumericUpDown N(decimal value,decimal min,decimal max,decimal inc)=>new(){Value=value,Minimum=min,Maximum=max,Increment=inc};
        var temperature=N((decimal)profile.Temperature,0,2,0.05m);var topK=N(profile.TopK,0,200,1);
        var topP=N((decimal)profile.TopP,0.01m,1,0.05m);var minP=N((decimal)profile.MinP,0,1,0.01m);
        var repeat=N((decimal)profile.RepeatPenalty,0.5m,2,0.05m);var seed=N(profile.Seed,-1,int.MaxValue,1);
        var preset=new ComboBox{ItemsSource=new[]{"Balanced","Precise / coding","Creative writing","Deterministic"}};
        preset.SelectionChanged+=(_,_)=>{var p=SamplingProfile.Preset(preset.SelectedItem as string);temperature.Value=(decimal)p.Temperature;topK.Value=p.TopK;topP.Value=(decimal)p.TopP;minP.Value=(decimal)p.MinP;repeat.Value=(decimal)p.RepeatPenalty;seed.Value=p.Seed;};
        var defaultForModel=new CheckBox{Content="Remember for future chats using this model"};
        var save=Button("Apply",(_,_)=>{
            current.Sampling=new SamplingProfile((double)(temperature.Value??0.6m),(int)(topK.Value??20),(double)(topP.Value??0.95m),(double)(minP.Value??0),(double)(repeat.Value??1),(int)(seed.Value??-1)).Validated();
            if(defaultForModel.IsChecked==true){preferences.SamplingProfiles[current.Model]=current.Sampling;preferences.Save(store.Root);}
            Save();dialog.Close();
        });
        dialog.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=8,Children={
            EvidenceText("Controls Ollama chat, project agent requests and native llama.cpp text chat. Server/model support can differ. Seed -1 is random; identical output is not guaranteed."),
            EvidenceText("Preset"),preset,EvidenceText("Temperature"),temperature,EvidenceText("Top-K"),topK,EvidenceText("Top-P"),topP,EvidenceText("Min-P"),minP,
            EvidenceText("Repeat penalty"),repeat,EvidenceText("Seed"),seed,defaultForModel,save,Button("Cancel",(_,_)=>dialog.Close())}}};
        await dialog.ShowDialog(this);
    }
}
