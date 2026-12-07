namespace Backend.Modules.MediaAsset.Application;

public interface IMediaVisionClient
{
    // Throws InvalidOperationException when the default provider, key or vision model is not configured.
    MediaVisionModel ResolveModel();

    // Posts a chat-completions payload and returns the first message content. The per-call timeout
    // surfaces as TaskCanceledException wrapping TimeoutException, as HttpClient.Timeout used to.
    Task<string> CompleteAsync(object payload, TimeSpan timeout, CancellationToken ct);
}

public sealed record MediaVisionModel(string Provider, string Model);
