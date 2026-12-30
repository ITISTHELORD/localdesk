using System.Collections.Concurrent;

namespace LocalDesk;

public sealed partial class OllamaClient
{
    // In-memory cache is scoped to the endpoint and verified against both catalog digests.
    private readonly ConcurrentDictionary<(string Origin,string Alias),(string SourceDigest,string AliasDigest,int Context)> runtimeProfiles = new();
}

internal static class InferenceReliability
{
    // A stalled connection is not the same as a total generation time limit.
    internal static async Task<string?> ReadLine(StreamReader reader, CancellationToken ct, bool started)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(started ? TimeSpan.FromMinutes(3) : TimeSpan.FromMinutes(10));
        try { return await reader.ReadLineAsync(idle.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(started ? "The model stopped streaming for three minutes. The partial answer has not been verified as complete." : "The model did not send its first response within ten minutes.");
        }
    }

    internal static void RequireCompletion(bool done)
    {
        if (!done) throw new IOException("The model connection ended without its completion marker. The response may be incomplete.");
    }
}
