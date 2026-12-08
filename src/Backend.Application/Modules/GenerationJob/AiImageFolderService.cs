using Backend.Modules.MediaFolder;
using Backend.Modules.MediaFolder.Application;

namespace Backend.Modules.GenerationJob.Application;

/// <summary>
/// Get-or-create folder "Ảnh AI" ngay dưới folder gốc của một Page.
/// Dùng DbContext riêng để SaveChanges không ghi các thay đổi đang pending của caller.
/// Unique index là ranh giới thật giữa các process; lock trong process chỉ giảm va chạm.
/// </summary>
public class AiImageFolderService(IServiceScopeFactory scopes, ILogger<AiImageFolderService> logger)
{
    public const string FolderName = "Ảnh AI";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public virtual async Task<Guid?> GetOrCreateAiFolderIdAsync(Guid socialChannelId, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IMediaFolderStore>();

        await Gate.WaitAsync(ct);
        try
        {
            var existing = await store.FindActiveAiFolderIdAsync(socialChannelId, FolderName, ct);
            if (existing is not null) return existing;

            var root = await store.FindRootFolderAsync(socialChannelId, ct);

            if (root is null)
            {
                logger.LogWarning(
                    "Page {SocialChannelId} chưa có folder gốc, không tạo folder Ảnh AI",
                    socialChannelId);
                return null;
            }

            var result = await store.TryAddAiFolderAsync(new MediaFolderModel
            {
                Id = Guid.NewGuid(),
                Name = FolderName,
                ParentFolderId = root.Id,
                SocialChannelId = root.SocialChannelId,
                CreatedAt = DateTime.UtcNow
            }, ct);
            if (!result.Created)
            {
                logger.LogInformation(result.Failure, "Folder Ảnh AI của Page {SocialChannelId} đã được tạo đồng thời", socialChannelId);
            }

            return await store.FindActiveAiFolderIdAsync(socialChannelId, FolderName, ct);
        }
        finally
        {
            Gate.Release();
        }
    }

}
