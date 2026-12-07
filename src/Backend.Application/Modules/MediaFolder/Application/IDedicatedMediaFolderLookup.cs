namespace Backend.Modules.MediaFolder.Application;

public interface IDedicatedMediaFolderLookup
{
    Task<Guid?> FindDedicatedFolderIdAsync(CancellationToken ct);
}
