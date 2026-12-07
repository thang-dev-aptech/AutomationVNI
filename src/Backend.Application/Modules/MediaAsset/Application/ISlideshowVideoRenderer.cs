namespace Backend.Modules.MediaAsset.Application;

public interface ISlideshowVideoRenderer
{
    Task<byte[]> RenderAsync(
        List<byte[]> frames, string? brandColorHex, string? audioTrackPathOverride = null,
        CancellationToken ct = default);

    Task<string> CreateTemporaryAudioAsync(Stream source, string fileName, CancellationToken ct);

    void DeleteTemporaryAudio(string path);
}
