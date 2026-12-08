namespace Backend.Modules.GenerationJob.Application;

/// <summary>
/// Một lượt khi app khởi động: ảnh AI chưa có folder, gắn đúng một Page còn bài/media chưa xoá,
/// thì chuyển vào folder "Ảnh AI" của Page đó. Chỉ ghi FolderId.
/// </summary>
public class AiImageFolderBackfillService(
    IAiImageFolderBackfillStore store,
    AiImageFolderService folders,
    ILogger<AiImageFolderBackfillService> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var rows = await store.GetUnassignedAiImagesAsync(cancellationToken);

        var moved = 0;
        var skipped = 0;
        foreach (var group in rows.GroupBy(x => x.MediaId))
        {
            var pages = group.Select(x => x.SocialChannelId).Distinct().ToList();
            if (pages.Count != 1)
            {
                skipped++;
                continue;
            }

            var folderId = await folders.GetOrCreateAiFolderIdAsync(pages[0], cancellationToken);
            if (folderId is null)
            {
                skipped++;
                continue;
            }

            var updated = await store.TryAssignFolderAsync(group.Key, folderId.Value, cancellationToken);
            if (updated) moved++;
            else skipped++;
        }

        logger.LogInformation(
            "Backfill folder Ảnh AI: đã chuyển {Moved} ảnh, bỏ qua {Skipped}",
            moved,
            skipped);
    }

}
