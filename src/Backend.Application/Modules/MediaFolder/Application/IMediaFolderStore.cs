using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaFolder.Application;

public interface IMediaFolderStore : IEntityStore<MediaFolderModel>
{
    Task<IMediaFolderTransaction> BeginTransactionAsync(CancellationToken ct);
}

public interface IMediaFolderTransaction : IDisposable
{
    Task CommitAsync(CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
}
