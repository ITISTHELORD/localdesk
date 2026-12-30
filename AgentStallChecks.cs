using System.Text.Json.Nodes;

namespace LocalDesk;

internal static class AgentStallChecks
{
    internal static async Task Run()
    {
        var gate = new ToolReviewGate((_, _) => Task.FromResult(true));
        string? reason = null;
        gate.ReadLoopDetected = text => reason = text;
        async Task<bool> Read(string path, string tail)
        {
            string command = $"powershell -NoProfile -Command \"Get-Content '{path}' -Encoding UTF8 {tail}\"";
            var args = new JsonObject { ["commands"] = new JsonArray((JsonNode?)command) };
            return await gate.Allow([new ToolProposal("run_commands",args.ToJsonString())], CancellationToken.None);
        }
        const string joinery = @"D:\test\ExampleJoinery.cs";
        foreach (var count in new[] { 30, 60, 120, 150 })
            if (!await Read(joinery, "-TotalCount " + count)) throw new IOException("Expanding reads were blocked.");
        if (!await Read(joinery, "") || !await Read(joinery, "-TotalCount 50") || !await Read(joinery, "-TotalCount 120"))
            throw new IOException("Read guard fired early.");
        if (!await Read("ExampleHouses.cs", "") || !await Read(joinery, ""))
            throw new IOException("A different source failed to reset the read guard.");
        if (!await Read(joinery, "-TotalCount 50") || !await Read(joinery, "-TotalCount 120") ||
            await Read(joinery, "-TotalCount 30") || reason?.Contains(joinery) != true)
            throw new IOException("Repeated prefix reads did not pause with the file name.");
        var delay = TimeSpan.FromMinutes(5);
        if (!AgentStall.IsIdle(delay, 0, 0) || AgentStall.IsIdle(delay, 1, 0) ||
            AgentStall.IsIdle(delay, 0, 1) || AgentStall.IsIdle(delay - TimeSpan.FromSeconds(1), 0, 0))
            throw new IOException("Wrong idle, approval, or active tool behavior.");
    }
}
