namespace Backend.Modules.MediaAsset;

public interface IMediaStructuredVision
{
    string ResolveVisionModelName(string? modelOverride);

    Task<string> CallStructuredVisionAsync(
        byte[] image,
        string mime,
        string systemPrompt,
        string userText,
        string? modelOverride,
        CancellationToken ct = default);
}
