using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalDesk;

internal static class Upgrade20Checks
{
    sealed class ChatHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, Encoding.UTF8, "application/x-ndjson") });
    }

    internal static async Task Run(CancellationToken ct)
    {
        const string part = "{\"message\":{\"content\":\"hello\"},\"done\":false}\n";
        const string final = "{\"message\":{\"content\":\"\"},\"done\":true,\"eval_count\":1,\"eval_duration\":1000000000}\n";
        var chat = new Conversation { ContextTokens = 8192, OutputTokens = 256,
            Messages = [new ChatMessage { Text = "Hello" }] };
        var answer = new StringBuilder();
        var client = new OllamaClient(new ChatHandler(part + final));
        await client.Chat(chat, x => answer.Append(x), ct);
        if (answer.ToString() != "hello") throw new Exception("Complete streaming response failed.");
        try
        {
            await new OllamaClient(new ChatHandler(part)).Chat(chat, _ => { }, ct);
            throw new Exception("Truncated stream incorrectly accepted.");
        }
        catch (IOException e) when (e.Message.Contains("completion marker")) { }

        var workflow = ComfyWorkspaceClient.ParseWorkflow("{\"1\":{\"class_type\":\"EmptyImage\",\"inputs\":{}}}");
        if (workflow.Count != 1) throw new Exception("Workflow parser failed.");
        try
        {
            ComfyWorkspaceClient.ParseWorkflow("{\"nodes\":[]}");
            throw new Exception("Visual editor workflow incorrectly accepted.");
        }
        catch (InvalidDataException) { }
        var result = JsonNode.Parse("{\"outputs\":{\"1\":{\"images\":[{\"filename\":\"test image.png\",\"subfolder\":\"a b\",\"type\":\"output\"}]}}}")!.AsObject();
        var url = ComfyWorkspaceClient.Outputs(result).Single();
        if (!url.IsLoopback || !url.AbsoluteUri.Contains("test%20image.png"))
            throw new Exception("ComfyUI output URL failed.");
    }
}
