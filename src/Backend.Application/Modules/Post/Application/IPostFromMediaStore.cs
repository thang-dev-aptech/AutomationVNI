namespace Backend.Modules.Post.Application;

public interface IPostFromMediaStore
{
    Task<bool> CategoryExistsAsync(Guid categoryId, CancellationToken cancellationToken = default);
    Task<List<PostMediaValidationData>> GetMediaValidationDataAsync(IReadOnlyList<Guid> mediaIds, CancellationToken cancellationToken = default);
    Task RunInTransactionAsync(Func<Task> operation, CancellationToken cancellationToken = default);
}

public sealed record PostMediaValidationData(Guid Id, bool IsDeleted, string? StoragePath, string MimeType);
