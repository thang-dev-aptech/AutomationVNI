using Backend.Modules.MediaAsset.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaAsset.Application;

public class PostMediaRepository(IPostMediaStore store, IUserContext userContext)
    : StoredEntityRepository<PostMediaModel, IPostMediaStore>(store, userContext)
{

    public async Task<PagedResult<PostMediaResponse>> FilterAsync(
        PostMediaFilterRequest request, CancellationToken ct = default)
    {
        var paged = await Store.FilterAsync(request, ct);
        return new PagedResult<PostMediaResponse>
        {
            Items = await AttachAssetsAsync(paged.Items, ct),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public async Task<List<PostMediaModel>> GetByPostAsync(Guid postId, CancellationToken ct = default)
        => await Store.ListByPostAsync(postId, ct);

    /// <summary>
    /// Link + thông tin ảnh trong 1 lần gọi. Client render thẳng từ đây, không phụ thuộc
    /// danh sách media toàn cục (thứ hay cache cũ ngay sau khi AI sinh ảnh).
    /// </summary>
    public async Task<List<PostMediaResponse>> GetByPostWithAssetsAsync(
        Guid postId, CancellationToken ct = default)
        => await AttachAssetsAsync(await GetByPostAsync(postId, ct), ct);

    private async Task<List<PostMediaResponse>> AttachAssetsAsync(
        IReadOnlyList<PostMediaModel> links, CancellationToken ct)
    {
        var responses = links.Select(ToResponse).ToList();
        if (responses.Count == 0) return responses;

        var mediaIds = responses.Select(r => r.MediaId).Distinct().ToList();
        var assets = await Store.ReadAssetsAsync(mediaIds, ct);

        foreach (var response in responses)
        {
            if (!assets.TryGetValue(response.MediaId, out var asset)) continue;
            response.PublicUrl = asset.PublicUrl ?? MediaAssetUrls.Preview(asset.Id);
            response.PreviewUrl = MediaAssetUrls.Preview(asset.Id);
            response.MimeType = asset.MimeType;
            response.FileName = asset.FileName;
            response.OriginalFileName = asset.OriginalFileName;
            response.AltText = asset.AltText;
        }

        return responses;
    }

    public async Task<PostMediaModel> CreateAsync(
        CreatePostMediaRequest request, CancellationToken ct = default)
    {
        var entity = new PostMediaModel
        {
            PostId = request.PostId,
            MediaId = request.MediaId,
            MediaRole = request.MediaRole,
            SortOrder = request.SortOrder
        };

        return await base.CreateAsync(entity, ct);
    }

    public async Task<PostMediaModel?> UpdateAsync(
        Guid id, UpdatePostMediaRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.MediaRole.HasValue) entity.MediaRole = request.MediaRole.Value;
        if (request.SortOrder.HasValue) entity.SortOrder = request.SortOrder.Value;

        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public async Task<PostMediaModel> ReplaceCoverAsync(
        Guid postId, Guid newMediaId, CancellationToken ct = default)
    {
        var existing = await Store.FindFirstActiveCoverAsync(postId, ct);

        if (existing is not null)
        {
            existing.MediaId = newMediaId;
            existing.SortOrder = 0;
            ApplyUpdateAudit(existing);
            await Store.SaveAsync(ct);
            return existing;
        }

        return await CreateAsync(new CreatePostMediaRequest
        {
            PostId = postId,
            MediaId = newMediaId,
            MediaRole = MediaRole.Cover,
            SortOrder = 0
        }, ct);
    }

    /// <summary>
    /// Xoá mềm toàn bộ PostMedia của post theo các MediaRole chỉ định — dùng khi ReelsRender ghép
    /// xong video: N khung hình Attachment/Cover cũ không còn cần nữa, publish Reels cần đúng 1
    /// media item (video) để FacebookPagePublishService route đúng nhánh, không lẫn với multi-photo.
    /// </summary>
    public async Task SoftDeleteAllForPostAsync(
        Guid postId, IReadOnlyCollection<MediaRole> roles, CancellationToken ct = default)
    {
        var rows = await Store.ListActiveByRolesAsync(postId, roles, ct);
        foreach (var row in rows)
            ApplySoftDeleteAudit(row);
        if (rows.Count > 0)
            await Store.SaveAsync(ct);
    }

    /// <summary>
    /// Ghi đè toàn bộ ảnh nguồn (MediaRole.TemplateSource) của 1 post — dùng cho Template nhiều ảnh
    /// và Reels (AI chọn tự động hoặc người dùng chỉnh tay đều gọi qua đây). Xoá mềm hàng cũ, tạo
    /// hàng mới theo đúng thứ tự mediaIds (SortOrder = vị trí trong mảng = thứ tự khung hình).
    /// </summary>
    public async Task<List<PostMediaModel>> ReplaceTemplateSourcesAsync(
        Guid postId, List<Guid> mediaIds, CancellationToken ct = default)
    {
        var existing = await Store.ListActiveByRolesAsync(postId, [MediaRole.TemplateSource], ct);
        foreach (var row in existing)
            ApplySoftDeleteAudit(row);
        if (existing.Count > 0)
            await Store.SaveAsync(ct);

        var created = new List<PostMediaModel>();
        for (var i = 0; i < mediaIds.Count; i++)
        {
            created.Add(await CreateAsync(new CreatePostMediaRequest
            {
                PostId = postId,
                MediaId = mediaIds[i],
                MediaRole = MediaRole.TemplateSource,
                SortOrder = i
            }, ct));
        }

        return created;
    }

    /// <summary>
    /// Ghi đè gallery Cover + Attachment của 1 post — dùng cho ChungChiGallery (ảnh cuối/as-is).
    /// Ảnh đầu = Cover, các ảnh sau = Attachment. Không dùng MediaRole.TemplateSource (đó là nguồn
    /// overlay của Template). Xoá mềm Cover/Attachment cũ rồi tạo lại theo thứ tự mediaIds.
    /// </summary>
    public async Task<List<PostMediaModel>> ReplaceGalleryAsync(
        Guid postId, List<Guid> mediaIds, CancellationToken ct = default)
    {
        var existing = await Store.ListActiveByRolesAsync(
            postId, [MediaRole.Cover, MediaRole.Attachment], ct);
        foreach (var row in existing)
            ApplySoftDeleteAudit(row);
        if (existing.Count > 0)
            await Store.SaveAsync(ct);

        var created = new List<PostMediaModel>();
        for (var i = 0; i < mediaIds.Count; i++)
        {
            created.Add(await CreateAsync(new CreatePostMediaRequest
            {
                PostId = postId,
                MediaId = mediaIds[i],
                MediaRole = i == 0 ? MediaRole.Cover : MediaRole.Attachment,
                SortOrder = i
            }, ct));
        }

        return created;
    }

    public static PostMediaResponse ToResponse(PostMediaModel e) => new()
    {
        Id = e.Id,
        PostId = e.PostId,
        MediaId = e.MediaId,
        MediaRole = e.MediaRole,
        SortOrder = e.SortOrder,
        CreatedAt = e.CreatedAt
    };
}
