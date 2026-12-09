using Backend.Modules.Post;
using Backend.Modules.Post.Enums;
using Backend.Modules.MediaAsset.Enums;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.Post.Application;

public interface IPostStore : IEntityStore<PostModel>
{
    Task<PostModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PagedResult<PostModel>> FilterAsync(PostFilterRequest request, CancellationToken ct = default);
    Task<Dictionary<Guid, string>> GetTemplateNamesAsync(IReadOnlyCollection<Guid> templateIds, CancellationToken ct = default);
    Task<List<PostModel>> GetCalendarAsync(PostCalendarRequest request, CancellationToken ct = default);
    Task<PagedResult<PostModel>> GetCalendarListAsync(PostCalendarRequest request, CancellationToken ct = default);
    Task<PostCalendarFacetData> GetCalendarFacetsAsync(PostCalendarRequest request, CancellationToken ct = default);
    Task<PostCalendarResponseData> GetCalendarResponseDataAsync(IReadOnlyCollection<PostModel> posts, CancellationToken ct = default);
    Task<List<PostModel>> ResolveTargetsAsync(Guid? batchId, List<Guid>? postIds, PostStatus[]? allowedStatuses, CancellationToken ct = default);
    Task<List<PostModel>> FindSoftDeleteCandidatesAsync(Guid? userId, IReadOnlyCollection<PostStatus> excludedStatuses, CancellationToken ct = default);
}

public sealed record PostCalendarFacetData(
    IReadOnlyList<(Guid UserId, int Count)> Authors,
    IReadOnlyList<(Guid CategoryId, int Count)> Categories,
    IReadOnlyDictionary<Guid, string> UserNames,
    IReadOnlyDictionary<Guid, string> CategoryNames);

public sealed record PostCalendarChannelData(string? Name, SocialPlatform Platform);

public sealed record PostCalendarMediaData(
    Guid PostId, MediaRole Role, string? MimeType, MediaSource Source,
    string? OriginalFileName, string? AltText, string? PublicUrl);

public sealed record PostCalendarResponseData(
    IReadOnlyDictionary<Guid, string> TemplateNames,
    IReadOnlyDictionary<Guid, PostCalendarChannelData> Channels,
    IReadOnlyDictionary<Guid, string> CategoryNames,
    IReadOnlyDictionary<Guid, string> UserNames,
    IReadOnlyList<PostCalendarMediaData> Media);
