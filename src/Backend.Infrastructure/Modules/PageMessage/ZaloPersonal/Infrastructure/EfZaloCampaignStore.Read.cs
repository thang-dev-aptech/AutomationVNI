using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Danh sách, chi tiết, các mục và ảnh. Chỉ đọc, không khoá.</summary>
public sealed partial class EfZaloCampaignStore
{
    private const int ListSize = 200, PageSize = 50;

    public async Task<IReadOnlyList<ZaloCampaignListRow>> ListAsync(CancellationToken ct)
    {
        var campaigns = await db.ZaloCampaigns.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Take(ListSize).ToListAsync(ct);
        var counts = await CountsAsync(campaigns.Select(x => x.Id).ToList(), ct);
        return campaigns.Select(x => new ZaloCampaignListRow(x.Id, x.Name, x.AccountName, x.Status.ToString(), x.StartAt, x.CreatorName,
            counts(x.Id))).ToList();
    }

    public async Task<ZaloCampaignDetail?> GetAsync(Guid id, CancellationToken ct)
    {
        var campaign = await db.ZaloCampaigns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (campaign is null) return null;
        var counts = (await CountsAsync([id], ct))(id);
        var retryable = await Resendable(id).CountAsync(ct);
        var now = Now;
        var state = await db.ZaloPersonalSendStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.SocialChannelId == campaign.SocialChannelId, ct);
        var usedToday = state?.Day == ZaloPersonalSendRules.VietnamDay(now) ? state.CampaignClaimedToday : 0;
        var limit = ZaloCampaignRules.LimitFor(sendSettings.DailyLimit);
        var going = counts.GetValueOrDefault(nameof(ZaloCampaignItemStatus.Waiting))
                    + counts.GetValueOrDefault(nameof(ZaloCampaignItemStatus.Sending));
        var estimate = ZaloCampaignRules.Estimate(going, campaign.StartAt ?? now, campaign.FromMinute, campaign.ToMinute, usedToday, now,
            campaign.StopAfter, limit);
        return new(campaign.Id, campaign.Name, campaign.SocialChannelId, campaign.AccountName, campaign.Status.ToString(),
            campaign.PauseReason, campaign.PausedByName, campaign.Template, campaign.FallbackName, campaign.HasImage,
            await db.ZaloCampaignImages.AnyAsync(x => x.CampaignId == id, ct), campaign.StartAt, campaign.FromMinute, campaign.ToMinute,
            campaign.StopAfter, campaign.Version, campaign.CreatorUserId, campaign.CreatorName, campaign.SenderName,
            ZaloCampaignTemplate.UsesStaffName(campaign.Template), counts, retryable, usedToday, limit,
            await send.SituationAsync(campaign, ct), estimate, await RecipientCountsAsync(id, ct));
    }

    private async Task<ZaloCampaignRecipientCounts> RecipientCountsAsync(Guid campaignId, CancellationToken ct)
    {
        var rows = await db.ZaloCampaignItems.AsNoTracking()
            .Where(x => x.CampaignId == campaignId && x.Status == ZaloCampaignItemStatus.Waiting)
            .GroupBy(x => x.IsGroup).Select(x => new { IsGroup = x.Key, Count = x.Count() }).ToListAsync(ct);
        return new(rows.Where(x => x.IsGroup).Sum(x => x.Count), rows.Where(x => !x.IsGroup).Sum(x => x.Count));
    }

    public async Task<ZaloCampaignItems?> ItemsAsync(Guid id, string? filter, string? q, int page, CancellationToken ct)
    {
        var campaign = await db.ZaloCampaigns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (campaign is null) return null;
        var query = db.ZaloCampaignItems.AsNoTracking().Where(x => x.CampaignId == id);
        if (Enum.TryParse<ZaloCampaignItemStatus>(filter, ignoreCase: true, out var status))
            query = status == ZaloCampaignItemStatus.Waiting
                ? query.Where(x => x.Status == status || x.Status == ZaloCampaignItemStatus.Sending)
                : query.Where(x => x.Status == status);
        if (NoNul(q)?.Trim() is { Length: > 0 } term)
        {
            var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(x => x.Name != null && EF.Functions.ILike(x.Name, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(x => x.Position).Skip((Math.Clamp(page, 1, int.MaxValue / PageSize) - 1) * PageSize)
            .Take(PageSize).ToListAsync(ct);
        var unknown = items.Where(x => x.Status == ZaloCampaignItemStatus.Unknown && x.AttemptId != null)
            .Select(x => x.AttemptId!.Value).ToList();
        var resending = (await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => unknown.Contains(x.Id) && !x.IsCampaign
                && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed))
            .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        return new(items.Select(x => new ZaloCampaignItemRow(x.Id, x.PageConversationId, x.Name, x.IsGroup, x.Status.ToString(), x.Reason,
            x.SentAt, x.ResentManually, x.AttemptId is { } attempt && resending.Contains(attempt),
            x.Status == ZaloCampaignItemStatus.Waiting ? Compose(campaign, x.Name) : null)).ToList(), total, PageSize,
            campaign.Version);
    }

    public async Task<ZaloCampaignPicture?> ImageAsync(Guid id, CancellationToken ct)
    {
        var image = await db.ZaloCampaignImages.AsNoTracking().SingleOrDefaultAsync(x => x.CampaignId == id, ct);
        if (image is null || protector.Unprotect(image.EncryptedContent) is not { } content) return null;
        return new(content, image.Extension switch { "png" => "image/png", "webp" => "image/webp", _ => "image/jpeg" });
    }

    private async Task<Func<Guid, IReadOnlyDictionary<string, int>>> CountsAsync(IReadOnlyCollection<Guid> campaignIds,
        CancellationToken ct)
    {
        var rows = (await db.ZaloCampaignItems.AsNoTracking().Where(x => campaignIds.Contains(x.CampaignId))
                .GroupBy(x => new { x.CampaignId, x.Status })
                .Select(x => new { x.Key.CampaignId, x.Key.Status, Count = x.Count() }).ToListAsync(ct))
            .ToLookup(x => x.CampaignId);
        return id => rows[id].ToDictionary(x => x.Status.ToString(), x => x.Count);
    }
}
