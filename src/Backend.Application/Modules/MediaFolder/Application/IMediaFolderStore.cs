using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaFolder.Application;

public interface IMediaFolderStore : IEntityStore<MediaFolderModel>
{
    Task<IMediaFolderTransaction> BeginTransactionAsync(CancellationToken ct);
    Task<Guid?> FindActiveAiFolderIdAsync(Guid socialChannelId, string folderName, CancellationToken ct);
    Task<MediaFolderRoot?> FindRootFolderAsync(Guid socialChannelId, CancellationToken ct);
    Task<MediaFolderCreateResult> TryAddAiFolderAsync(MediaFolderModel folder, CancellationToken ct);
}

public sealed record MediaFolderCreateResult(bool Created, Exception? Failure);
public sealed record MediaFolderRoot(Guid Id, Guid? SocialChannelId);

public interface IMediaFolderTransaction : IDisposable
{
    Task CommitAsync(CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
}
