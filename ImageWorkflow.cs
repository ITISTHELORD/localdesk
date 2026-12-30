using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class ImageWorkflow
{
    internal static JsonObject Create(string model,string positive,string negative,int width,int height,int steps,double cfg,long seed)
    {
        if(string.IsNullOrWhiteSpace(model)||string.IsNullOrWhiteSpace(positive)||positive.Length>16000||negative.Length>16000)throw new ArgumentException("Choose a compatible checkpoint and enter a prompt.");
        if(width<256||height<256||width>1536||height>1536||width%8!=0||height%8!=0||steps is <1 or >100||!double.IsFinite(cfg)||cfg is <1 or >20||seed<0)throw new ArgumentException("Invalid generation settings.");
        JsonArray Link(string node,int output)=>new(JsonValue.Create(node),JsonValue.Create(output));
        JsonObject Node(string type,object inputs)=>new(){["class_type"]=type,["inputs"]=System.Text.Json.JsonSerializer.SerializeToNode(inputs)};
        return new JsonObject{
            ["1"]=Node("CheckpointLoaderSimple",new{ckpt_name=model}),
            ["2"]=Node("CLIPTextEncode",new{text=positive,clip=Link("1",1)}),
            ["3"]=Node("CLIPTextEncode",new{text=negative,clip=Link("1",1)}),
            ["4"]=Node("EmptyLatentImage",new{width,height,batch_size=1}),
            ["5"]=Node("KSampler",new{model=Link("1",0),positive=Link("2",0),negative=Link("3",0),latent_image=Link("4",0),seed,steps,cfg,sampler_name="euler",scheduler="normal",denoise=1.0}),
            ["6"]=Node("VAEDecode",new{samples=Link("5",0),vae=Link("1",2)}),
            ["7"]=Node("SaveImage",new{images=Link("6",0),filename_prefix="LocalDesk"})
        };
    }
    internal static string[] Checkpoints(JsonObject info)
    {
        return info["CheckpointLoaderSimple"]?["input"]?["required"]?["ckpt_name"]?[0] is JsonArray values
            ? values.Select(v=>v?.ToString()).OfType<string>().Where(v=>!string.IsNullOrWhiteSpace(v)).ToArray():[];
    }
    internal static void Check()
    {
        var graph=Create("test.safetensors","a landscape","blur",1024,768,24,7,123);
        if(ComfyWorkspaceClient.ParseWorkflow(graph.ToJsonString()).Count!=7||graph["2"]?["inputs"]?["text"]?.ToString()!="a landscape"||graph["5"]?["inputs"]?["seed"]?.GetValue<long>()!=123)throw new Exception("Image workflow failed.");
        try{Create("","test","",1024,1024,20,7,1);throw new Exception("Empty model accepted");}catch(ArgumentException){}
    }
}
