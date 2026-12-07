using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.SocialChannel.Application;

public interface ISocialChannelDirectory
{
    // Name lookups retain the name of a soft-deleted channel.
    Task<string?> FindNameAsync(Guid id, CancellationToken ct = default);

    // Lists active, non-deleted channels that are manual or have a live connection.
    Task<List<SocialChannelDirectoryEntry>> ListAvailableAsync(CancellationToken ct = default);

    Task<List<SocialChannelDirectoryEntry>> ListWritableAsync(CancellationToken ct = default);
    Task<List<Guid>> ListWritableIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
}

public sealed record SocialChannelDirectoryEntry(
    Guid Id,
    string PageName,
    SocialPlatform Platform,
    SocialChannelType ChannelType,
    string ExternalPageId,
    Guid? SocialConnectionId,
    bool IsActive,
    bool IsConnected,
    string? ExtraJson,
    DateTime? TokenExpiresAt,
    DateTime CreatedAt);
