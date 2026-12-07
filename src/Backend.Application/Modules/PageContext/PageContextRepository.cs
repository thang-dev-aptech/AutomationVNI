using Backend.Data;
using Backend.Modules.SocialChannel;
using Backend.Shared;
using Backend.Shared.Querying;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageContext;

public class PageContextRepository : GenericRepository<PageContextModel>
{
    public PageContextRepository(IAppDbContext context, IUserContext userContext)
        : base(context, userContext) { }

    public async Task<PagedResult<PageContextResponse>> FilterAsync(
        PageContextFilterRequest request, CancellationToken ct = default)
    {
        var query = QueryActive();

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var kw = request.Keyword.Trim();
            query = query.Where(x => x.BrandName.Contains(kw));
        }

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);

        // Hiển thị theo TÊN KÊNH (SocialChannel.PageName), chưa có kênh thì BrandName — khớp nhãn trên UI.
        var channels = Context.Set<SocialChannelModel>();
        var paged = await query
            .OrderByVniFirst(
                x => channels.Where(c => c.Id == x.SocialChannelId && !c.IsDeleted)
                    .Select(c => c.PageName).FirstOrDefault() ?? x.BrandName,
                x => x.Id)
            .PaginateOrderedAsync(request.Index, request.Size, ct);
        return new PagedResult<PageContextResponse>
        {
            Items = paged.Items.Select(ToResponse).ToList(),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public async Task<Dictionary<Guid, PageContextModel>> GetMapByChannelsAsync(
        IEnumerable<Guid> channelIds, CancellationToken ct = default)
    {
        var ids = channelIds.Where(x => x != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, PageContextModel>();

        var list = await QueryActive()
            .Where(x => ids.Contains(x.SocialChannelId))
            .ToListAsync(ct);
        return list
            .GroupBy(x => x.SocialChannelId)
            .ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// Page đủ cấu hình để bỏ chọn danh mục khi tạo bài:
    /// có default template id hoặc prompt text inline.
    /// </summary>
    public static bool HasTemplateReady(PageContextModel? pc)
        => pc is not null && (
            pc.DefaultTextTemplateId.HasValue
            || pc.DefaultImageTemplateId.HasValue
            || !string.IsNullOrWhiteSpace(pc.PromptTemplateText));

    public static (Guid? TextId, Guid? ImageId) ResolveDefaultTemplateIds(PageContextModel? pc)
    {
        if (pc is null) return (null, null);
        var text = pc.DefaultTextTemplateId ?? pc.DefaultImageTemplateId;
        var image = pc.DefaultImageTemplateId ?? pc.DefaultTextTemplateId;
        return (text, image);
    }

    public async Task<PageContextModel?> GetByChannelAsync(Guid socialChannelId, CancellationToken ct = default)
        => await QueryActive().FirstOrDefaultAsync(x => x.SocialChannelId == socialChannelId, ct);

    /// <summary>
    /// Import nhiều PageContext. Resolve kênh theo SocialChannelId hoặc ChannelName;
    /// bỏ qua kênh không tồn tại hoặc đã có context. Không dừng cả batch khi 1 dòng lỗi.
    /// </summary>
    public async Task<PageContextImportResult> ImportAsync(
        List<PageContextImportItem> items, CancellationToken ct = default)
    {
        var result = new PageContextImportResult();
        foreach (var item in items)
        {
            try
            {
                var channelId = item.SocialChannelId;
                if (channelId == Guid.Empty && !string.IsNullOrWhiteSpace(item.ChannelName))
                {
                    var name = item.ChannelName.Trim();
                    channelId = await Context.SocialChannels
                        .Where(x => !x.IsDeleted && x.PageName == name)
                        .Select(x => x.Id)
                        .FirstOrDefaultAsync(ct);
                }

                var label = string.IsNullOrWhiteSpace(item.BrandName) ? item.ChannelName : item.BrandName;
                if (channelId == Guid.Empty)
                {
                    result.Skipped++;
                    if (result.Errors.Count < 20) result.Errors.Add($"{label}: không tìm thấy kênh");
                    continue;
                }

                if (await QueryActive().AnyAsync(x => x.SocialChannelId == channelId, ct))
                {
                    result.Skipped++;
                    continue;
                }

                item.SocialChannelId = channelId;
                await CreateAsync(item, ct);
                result.Created++;
            }
            catch (Exception ex)
            {
                result.Skipped++;
                if (result.Errors.Count < 20)
                    result.Errors.Add($"{item.BrandName ?? item.ChannelName}: {ex.Message}");
            }
        }

        return result;
    }

    public async Task<PageContextModel> CreateAsync(
        CreatePageContextRequest request, CancellationToken ct = default)
    {
        var channelExists = await Context.SocialChannels
            .AnyAsync(x => x.Id == request.SocialChannelId && !x.IsDeleted, ct);
        if (!channelExists)
            throw new ArgumentException("Kênh mạng xã hội không tồn tại");

        var contextExists = await QueryActive()
            .AnyAsync(x => x.SocialChannelId == request.SocialChannelId, ct);
        if (contextExists)
            throw new ArgumentException("Page này đã có Page Context. Hãy cập nhật context hiện tại thay vì tạo thêm.");

        var entity = new PageContextModel
        {
            SocialChannelId = request.SocialChannelId,
            BrandName = request.BrandName.Trim(),
            ToneOfVoice = request.ToneOfVoice?.Trim(),
            LogoMediaId = request.LogoMediaId,
            CtaText = request.CtaText?.Trim(),
            CtaUrl = request.CtaUrl?.Trim(),
            Hotline = request.Hotline?.Trim(),
            Website = request.Website?.Trim(),
            BrandColors = request.BrandColors?.Trim(),
            Topics = request.Topics?.Trim(),
            Exclusions = request.Exclusions?.Trim(),
            DefaultHashtags = request.DefaultHashtags,
            PromptTemplateText = request.PromptTemplateText,
            PromptTemplateImage = request.PromptTemplateImage,
            DefaultTextTemplateId = request.DefaultTextTemplateId,
            DefaultImageTemplateId = request.DefaultImageTemplateId
        };

        return await base.CreateAsync(entity, ct);
    }

    public async Task<PageContextModel?> UpdateAsync(
        Guid id, UpdatePageContextRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.BrandName is not null) entity.BrandName = request.BrandName.Trim();
        if (request.ToneOfVoice is not null) entity.ToneOfVoice = request.ToneOfVoice.Trim();
        // Guid.Empty = gỡ logo; giá trị khác = đặt; null = giữ nguyên.
        if (request.LogoMediaId.HasValue)
            entity.LogoMediaId = request.LogoMediaId.Value == Guid.Empty ? null : request.LogoMediaId;
        if (request.CtaText is not null) entity.CtaText = request.CtaText.Trim();
        if (request.CtaUrl is not null) entity.CtaUrl = request.CtaUrl.Trim();
        if (request.Hotline is not null) entity.Hotline = request.Hotline.Trim();
        if (request.Website is not null) entity.Website = request.Website.Trim();
        if (request.BrandColors is not null) entity.BrandColors = request.BrandColors.Trim();
        if (request.Topics is not null) entity.Topics = request.Topics.Trim();
        if (request.Exclusions is not null) entity.Exclusions = request.Exclusions.Trim();
        if (request.DefaultHashtags is not null) entity.DefaultHashtags = request.DefaultHashtags;
        if (request.PromptTemplateText is not null) entity.PromptTemplateText = request.PromptTemplateText;
        if (request.PromptTemplateImage is not null) entity.PromptTemplateImage = request.PromptTemplateImage;
        // Guid.Empty = xoá default; giá trị khác = đặt; null = giữ nguyên.
        if (request.DefaultTextTemplateId.HasValue)
            entity.DefaultTextTemplateId = request.DefaultTextTemplateId.Value == Guid.Empty ? null : request.DefaultTextTemplateId;
        if (request.DefaultImageTemplateId.HasValue)
            entity.DefaultImageTemplateId = request.DefaultImageTemplateId.Value == Guid.Empty ? null : request.DefaultImageTemplateId;

        ApplyUpdateAudit(entity);
        await Context.SaveChangesAsync(ct);
        return entity;
    }

    public static PageContextResponse ToResponse(PageContextModel e) => new()
    {
        Id = e.Id,
        SocialChannelId = e.SocialChannelId,
        BrandName = e.BrandName,
        ToneOfVoice = e.ToneOfVoice,
        LogoMediaId = e.LogoMediaId,
        CtaText = e.CtaText,
        CtaUrl = e.CtaUrl,
        Hotline = e.Hotline,
        Website = e.Website,
        BrandColors = e.BrandColors,
        Topics = e.Topics,
        Exclusions = e.Exclusions,
        DefaultHashtags = e.DefaultHashtags,
        PromptTemplateText = e.PromptTemplateText,
        PromptTemplateImage = e.PromptTemplateImage,
        DefaultTextTemplateId = e.DefaultTextTemplateId,
        DefaultImageTemplateId = e.DefaultImageTemplateId,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt
    };
}
