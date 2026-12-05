namespace Backend.Modules.NewsSite;

public sealed record BuildResult(int Articles, int Pages, string OutputPath, string? Error);

public interface INewsSiteBuilder
{
    bool CanWrite(out string reason);

    Task<BuildResult> BuildAsync(CancellationToken ct = default);
}
