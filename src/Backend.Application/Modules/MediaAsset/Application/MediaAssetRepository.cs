using System.Text.Json;
using Backend.Modules.MediaAsset.Domain;
using Backend.Modules.MediaAsset.Enums;
using Backend.Modules.SocialChannel.Application;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;
using Backend.Shared.Storage;

namespace Backend.Modules.MediaAsset.Application;

public class MediaAssetRepository : StoredEntityRepository<MediaAssetModel, IMediaAssetStore>
{
    private readonly ISocialChannelDirectory _channels;
    private readonly IFileStorageService _fileStorage;
    private readonly IMediaAssetCaptionQueue? _captionQueue;

    private IMediaAssetCaptionQueue CaptionQueue => _captionQueue
        ?? throw new InvalidOperationException("Media asset caption queue is required for caption operations.");

    public MediaAssetRepository(
        IMediaAssetStore store,
        IUserContext userContext,
        ISocialChannelDirectory channels,
        IFileStorageService fileStorage,
        IMediaAssetCaptionQueue? captionQueue = null)
        : base(store, userContext)
    {
        _channels = channels;
        _fileStorage = fileStorage;
        _captionQueue = captionQueue;
    }

    /// <summary>Chuẩn hoá danh sách loại bài → JSON array Guid (null nếu rỗng, để coi là "dùng chung").</summary>
    public static string? SerializeCategoryIds(IEnumerable<Guid>? ids)
    {
        var list = (ids ?? []).Where(x => x != Guid.Empty).Distinct().ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list);
    }

    /// <summary>Đọc JSON array Guid từ cột CategoryIds; hỏng/null → rỗng.</summary>
    public static List<Guid> ParseCategoryIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<PagedResult<MediaAssetResponse>> FilterAsync(
        MediaAssetFilterRequest request, CancellationToken ct = default)
    {
        var paged = await Store.FilterAsync(request, ct);

        // Join Page (SocialChannelId) qua FolderId theo lô — cần cho điều hướng "mở đúng Page"
        // từ kết quả tìm kiếm toàn cục, không round-trip DB cho từng ảnh.
        var folderIds = paged.Items
            .Where(x => x.FolderId.HasValue)
            .Select(x => x.FolderId!.Value)
            .Distinct()
            .ToList();
        var folderChannelMap = folderIds.Count == 0
            ? new Dictionary<Guid, Guid?>()
            : await Store.MapFolderChannelsAsync(folderIds, ct);

        var queuedIds = await CaptionQueue.GetQueuedAssetIdsAsync(paged.Items.Select(x => x.Id), ct);

        return new PagedResult<MediaAssetResponse>
        {
            Items = paged.Items
                .Select(x => ToResponse(
                    x,
                    x.FolderId.HasValue ? folderChannelMap.GetValueOrDefault(x.FolderId.Value) : null,
                    queuedIds.Contains(x.Id)))
                .ToList(),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public async Task<MediaAssetModel> CreateFromUploadAsync(
        FileSaveResult saveResult, Guid? categoryId = null, string? altText = null,
        Guid? folderId = null, IEnumerable<Guid>? categoryIds = null, CancellationToken ct = default)
    {
        var entity = new MediaAssetModel
        {
            FileName = Path.GetFileName(saveResult.StorageKey),
            OriginalFileName = saveResult.OriginalFileName,
            StoragePath = saveResult.StorageKey,
            MimeType = saveResult.ContentType,
            FileSize = saveResult.SizeBytes,
            Source = MediaSource.Upload,
            CategoryId = categoryId,
            FolderId = folderId,
            CategoryIds = SerializeCategoryIds(categoryIds),
            AltText = altText?.Trim()
        };

        entity = await base.CreateAsync(entity, ct);
        entity.PublicUrl = MediaAssetUrls.Preview(entity.Id);
        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    /// <summary>Khoá idempotency cho nhập file Google Drive (GDRIVE-01) — chặn import trùng cùng một file.</summary>
    public async Task<bool> ExistsByGoogleDriveFileIdAsync(string fileId, CancellationToken ct = default)
        => await Store.ExistsByGoogleDriveFileIdAsync(fileId, ct);

    public async Task<MediaAssetModel?> FindByGoogleDriveFileIdAsync(
        string fileId, CancellationToken ct = default)
        => await Store.FindByGoogleDriveFileIdAsync(fileId, ct);

    /// <summary>
    /// Dedupe import Google Drive. Unique index GoogleDriveFileId tính cả dòng đã xoá mềm,
    /// nên lookup này phải thấy cả hai. Không dùng cho thao tác chỉ nhằm vào asset đang sống.
    /// </summary>
    public async Task<MediaAssetModel?> FindByGoogleDriveFileIdIncludingDeletedAsync(
        string fileId, CancellationToken ct = default)
        => await Store.FindByGoogleDriveFileIdIncludingDeletedAsync(fileId, ct);

    /// <summary>
    /// Nhập file từ Google Drive. FolderId = MediaFolder đã map theo cha Drive thật
    /// (GDRIVE-05) — caller tra bản đồ ánh xạ rồi truyền vào.
    /// OriginalFileName lấy từ <paramref name="file"/>.Name (tên thật trên Drive).
    /// </summary>
    public async Task<MediaAssetModel> CreateFromGoogleDriveAsync(
        byte[] data, DriveAssetImport file, Guid folderId, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(file.Name);
        var saveResult = await _fileStorage.SaveBytesAsync(data, "google-drive", extension, file.MimeType, ct);

        var entity = new MediaAssetModel
        {
            FileName = Path.GetFileName(saveResult.StorageKey),
            OriginalFileName = file.Name,
            StoragePath = saveResult.StorageKey,
            MimeType = saveResult.ContentType,
            FileSize = saveResult.SizeBytes,
            Source = MediaSource.GoogleDrive,
            FolderId = folderId,
            GoogleDriveFileId = file.FileId,
        };

        entity = await base.CreateAsync(entity, ct);
        entity.PublicUrl = MediaAssetUrls.Preview(entity.Id);
        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    /// <summary>
    /// GDRIVE-05: cập nhật FolderId / OriginalFileName khi file đã import đổi cha hoặc tên trên Drive.
    /// </summary>
    public async Task UpdateGoogleDrivePlacementAsync(
        MediaAssetModel entity, Guid folderId, string originalFileName, CancellationToken ct = default)
    {
        var changed = false;
        if (entity.FolderId != folderId)
        {
            entity.FolderId = folderId;
            changed = true;
        }

        var name = originalFileName?.Trim() ?? string.Empty;
        if (!string.Equals(entity.OriginalFileName, name, StringComparison.Ordinal))
        {
            entity.OriginalFileName = name;
            changed = true;
        }

        if (!changed) return;
        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
    }

    public async Task<MediaAssetModel> CreateAsync(
        CreateMediaAssetRequest request, CancellationToken ct = default)
    {
        var entity = new MediaAssetModel
        {
            FileName = request.FileName.Trim(),
            OriginalFileName = request.OriginalFileName?.Trim(),
            StoragePath = request.StoragePath.Trim(),
            PublicUrl = request.PublicUrl?.Trim(),
            MimeType = request.MimeType.Trim(),
            FileSize = request.FileSize,
            Source = request.Source,
            CategoryId = request.CategoryId,
            FolderId = request.FolderId,
            CategoryIds = SerializeCategoryIds(request.CategoryIds),
            AltText = request.AltText?.Trim(),
            Description = request.Description?.Trim(),
            Tags = request.Tags,
            Width = request.Width,
            Height = request.Height
        };

        return await base.CreateAsync(entity, ct);
    }

    /// <summary>Kéo-thả: chuyển nhiều ảnh vào 1 thư mục (null = "Chưa phân loại"). Trả số ảnh đã chuyển.</summary>
    public async Task<int> MoveAsync(
        IEnumerable<Guid> ids, Guid? folderId, CancellationToken ct = default)
    {
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0) return 0;

        if (folderId.HasValue)
            await EnsureDestinationFolderWritableAsync(folderId.Value, ct);

        var assets = await Store.ListActiveByIdsAsync(idList, ct);
        foreach (var a in assets)
        {
            a.FolderId = folderId;
            ApplyUpdateAudit(a);
        }
        await Store.SaveAsync(ct);
        return assets.Count;
    }

    /// <summary>
    /// Folder đích phải tồn tại; nếu gắn Page thì Page phải nằm trong QueryWritableChannels
    /// (qua GetWritablePagesAsync). Channel ngoài quyền trả cùng thông báo không lộ metadata.
    /// Folder chưa gắn Page giữ hành vi cũ — chỉ kiểm tra tồn tại — để không phá regression move.
    /// </summary>
    private async Task EnsureDestinationFolderWritableAsync(Guid folderId, CancellationToken ct)
    {
        var folder = await Store.FindActiveFolderAsync(folderId, ct);
        if (folder is null)
            throw new InvalidOperationException("Thư mục đích không tồn tại.");

        if (folder.SocialChannelId is not Guid channelId)
            return;

        var canWrite = (await _channels.ListWritableAsync(ct)).Any(p => p.Id == channelId);
        if (!canWrite)
            throw new KeyNotFoundException("Page/Kênh không tồn tại.");
    }

    /// <summary>
    /// Page nằm trong QueryWritableChannels của người gọi (Admin: mọi Page chưa xoá; còn lại: Page do mình tạo
    /// hoặc SocialConnection của mình). Id không tồn tại và id ngoài quyền cho cùng kết quả false — caller trả
    /// một thông báo chung, không lộ tên/ID Page.
    /// </summary>
    public async Task<bool> CanWritePageAsync(Guid channelId, CancellationToken ct = default)
        => (await _channels.ListWritableAsync(ct)).Any(p => p.Id == channelId);

    public async Task SetPreviewUrlAsync(MediaAssetModel entity, CancellationToken ct = default)
    {
        entity.PublicUrl = MediaAssetUrls.Preview(entity.Id);
        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
    }

    public async Task<MediaAssetModel?> UpdateAsync(
        Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        // Khoá caption TRƯỚC khi áp bất kỳ field nào: cả request bị từ chối, không ghi nửa chừng.
        if (request.Caption is not null && await IsCaptionQueuedAsync(id, ct))
            throw new CaptionQueuedException();

        if (request.AltText is not null) entity.AltText = request.AltText.Trim();
        if (request.Description is not null) entity.Description = request.Description.Trim();
        if (request.Tags is not null) entity.Tags = request.Tags;
        if (request.PublicUrl is not null) entity.PublicUrl = request.PublicUrl.Trim();
        if (request.Caption is not null) entity.Caption = request.Caption.Trim();
        if (request.CategoryId.HasValue) entity.CategoryId = request.CategoryId;
        if (request.CategoryIds is not null) entity.CategoryIds = SerializeCategoryIds(request.CategoryIds);

        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public Task<bool> IsCaptionQueuedAsync(Guid id, CancellationToken ct = default)
        => CaptionQueue.IsAssetQueuedAsync(id, ct);

    public static MediaAssetResponse ToResponse(
        MediaAssetModel e, Guid? socialChannelId = null, bool captionQueued = false) => new()
    {
        Id = e.Id,
        FileName = e.FileName,
        OriginalFileName = e.OriginalFileName,
        PublicUrl = e.PublicUrl ?? MediaAssetUrls.Preview(e.Id),
        PreviewUrl = MediaAssetUrls.Preview(e.Id),
        DownloadUrl = MediaAssetUrls.Download(e.Id),
        MimeType = e.MimeType,
        FileSize = e.FileSize,
        Source = e.Source,
        CategoryId = e.CategoryId,
        FolderId = e.FolderId,
        SocialChannelId = socialChannelId,
        CategoryIds = ParseCategoryIds(e.CategoryIds),
        AltText = e.AltText,
        Description = e.Description,
        Tags = e.Tags,
        Keywords = MediaTagKeywords.ParseKeywords(e.Tags),
        Caption = e.Caption,
        CaptionQueued = captionQueued,
        Width = e.Width,
        Height = e.Height,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt
    };
}
