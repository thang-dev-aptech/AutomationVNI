using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Pha 1 của "xoá lịch sử chat": ngắt (nếu còn hoạt động), ẩn ngay mọi hội thoại của kênh, gỡ cơ hội khỏi hội thoại và
/// tạo job cho <see cref="ZaloPersonalPurgeWorker"/> xoá cứng dần. Hàng kênh, sổ giấy phép, dừng an toàn, thiết bị và nhật
/// ký được giữ, cùng Id (K2). Không có nội dung tin, UID hay số điện thoại trong job hay nhật ký (K4).
/// </summary>
public sealed partial class EfZaloPersonalStore
{
    /// <summary>Giá trị <c>DeletedBy</c> khi pha 1 ẩn hội thoại; worker xoá cứng chúng sau.</summary>
    public const string PurgeDeletedBy = "xoa-lich-su";

    public async Task<ZaloPersonalPurgeResult> RequestPurgeAsync(Guid channelId, Guid actorUserId, Guid? onlyOwnedBy,
        string confirmName, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Cùng khoá hàng kênh với ghép, thu hồi, cấp giấy phép và nhận tin: lượt nhận tin đang chạy xong trước,
        // lượt sau thấy thiết bị đã thu hồi; một lần ghép máy khác không chen được vào giữa lúc kiểm quyền và lúc xoá.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == channelId && x.ChannelType == SocialChannelType.ZaloPersonal, ct);
        if (channel is null) return new(ZaloPersonalPurgeStatusCode.NotFound);
        var access = await CheckPurgeAccessAsync(channelId, actorUserId, onlyOwnedBy, ct);
        if (access != ZaloPersonalPurgeStatusCode.Ok) return new(access);
        if (!string.Equals((confirmName ?? string.Empty).Trim(), (channel.PageName ?? string.Empty).Trim(), StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(confirmName))
            return new(ZaloPersonalPurgeStatusCode.WrongName);
        // Bấm hai lần, hoặc hai người cùng bấm: trả lại job đang chạy, không tạo thêm.
        var open = await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .SingleOrDefaultAsync(x => x.SocialChannelId == channelId && x.Status != ZaloPersonalPurgeStatus.Done, ct);
        if (open is not null) return new(ZaloPersonalPurgeStatusCode.Ok, await ToInfoAsync(open, ct));

        var now = clock.GetUtcNow().UtcDateTime;
        if (channel.IsActive) await DisconnectLockedAsync(channel, actorUserId, now, ct);
        // Ẩn ngay: hộp thư, trang khách, dòng thời gian và tìm kiếm đều lọc hội thoại đã ẩn.
        await db.PageConversations.Where(x => x.SocialChannelId == channelId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now)
                .SetProperty(x => x.DeletedBy, PurgeDeletedBy), ct);
        // Cơ hội được giữ nhưng phải gỡ ngay: danh sách cơ hội đọc đoạn xem trước theo hội thoại mà không xét hội thoại đã ẩn.
        // SQL thẳng để module PageMessage không phụ thuộc kiểu của module Crm.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "CrmOpportunities" SET "PageConversationId" = NULL, "SocialChannelId" = NULL
            WHERE "SocialChannelId" = {channelId}
               OR "PageConversationId" IN (SELECT "Id" FROM "PageConversations" WHERE "SocialChannelId" = {channelId})
            """, ct);
        var job = new ZaloPersonalPurgeJobModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channelId, RequestedByUserId = actorUserId, RequestedAt = now, Cutoff = now,
            Status = ZaloPersonalPurgeStatus.Waiting, NextAttemptAt = now
        };
        db.ZaloPersonalPurgeJobs.Add(job);
        Audit(now, actorUserId, ZaloPersonalAuditActions.RequestPurge, channelId: channelId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ZaloPersonalPurgeStatusCode.Ok, await ToInfoAsync(job, ct));
    }

    public async Task<ZaloPersonalPurgeResult> GetPurgeAsync(Guid channelId, Guid actorUserId, Guid? onlyOwnedBy, CancellationToken ct)
    {
        if (!await db.SocialChannels.AnyAsync(x => x.Id == channelId && x.ChannelType == SocialChannelType.ZaloPersonal, ct))
            return new(ZaloPersonalPurgeStatusCode.NotFound);
        var access = await CheckPurgeAccessAsync(channelId, actorUserId, onlyOwnedBy, ct);
        if (access != ZaloPersonalPurgeStatusCode.Ok) return new(access);
        return new(ZaloPersonalPurgeStatusCode.Ok, (await LatestPurgesAsync([channelId], ct)).GetValueOrDefault(channelId));
    }

    public async Task<ZaloPersonalPurgeResult> RetryPurgeAsync(Guid jobId, Guid actorUserId, Guid? onlyOwnedBy, CancellationToken ct)
    {
        var channelId = await db.ZaloPersonalPurgeJobs.AsNoTracking().Where(x => x.Id == jobId)
            .Select(x => (Guid?)x.SocialChannelId).SingleOrDefaultAsync(ct);
        if (channelId is null) return new(ZaloPersonalPurgeStatusCode.NotFound);
        var access = await CheckPurgeAccessAsync(channelId.Value, actorUserId, onlyOwnedBy, ct);
        if (access != ZaloPersonalPurgeStatusCode.Ok) return new(access);
        var now = clock.GetUtcNow().UtcDateTime;
        var reset = await db.ZaloPersonalPurgeJobs.Where(x => x.Id == jobId && x.Status == ZaloPersonalPurgeStatus.Failed)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalPurgeStatus.Waiting).SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.NextAttemptAt, now).SetProperty(x => x.ClaimToken, (Guid?)null)
                .SetProperty(x => x.ClaimedAt, (DateTime?)null), ct);
        var job = await db.ZaloPersonalPurgeJobs.AsNoTracking().SingleAsync(x => x.Id == jobId, ct);
        return reset == 1 ? new(ZaloPersonalPurgeStatusCode.Ok, await ToInfoAsync(job, ct))
            : new(ZaloPersonalPurgeStatusCode.NotFailed, await ToInfoAsync(job, ct));
    }

    /// <summary>
    /// Admin còn hiệu lực xoá được mọi kênh. Người ghép (<paramref name="onlyOwnedBy"/>) cần quyền ghép còn hiệu lực, có ít
    /// nhất một máy trong kênh (không thì 404, không lộ kênh tồn tại), và mọi máy từng ghép vào kênh, kể cả đã thu hồi, đều
    /// do họ ghép. Máy ghép bằng mã cũ không rõ người ghép (Guid.Empty) tính là của người khác.
    /// </summary>
    private async Task<ZaloPersonalPurgeStatusCode> CheckPurgeAccessAsync(Guid channelId, Guid actorUserId, Guid? onlyOwnedBy, CancellationToken ct)
    {
        if (onlyOwnedBy is not { } owner)
            return await IsActiveAdminAsync(actorUserId, ct) ? ZaloPersonalPurgeStatusCode.Ok : ZaloPersonalPurgeStatusCode.Forbidden;
        if (owner == Guid.Empty || !await HasActiveGrantAsync(owner, ct)) return ZaloPersonalPurgeStatusCode.Forbidden;
        var creators = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => x.CreatedByUserId).Distinct().ToListAsync(ct);
        if (!creators.Contains(owner)) return ZaloPersonalPurgeStatusCode.NotFound;
        return creators.All(x => x == owner) ? ZaloPersonalPurgeStatusCode.Ok : ZaloPersonalPurgeStatusCode.OtherOwnersDevices;
    }

    /// <summary>
    /// Ghép lại vào kênh có lần xoá chưa xong bị chặn. Khoá hàng kênh trước khi đọc job (người gọi đã giữ khoá theo UID),
    /// để pha 1 của lần xoá không chen vào giữa lúc kiểm và lúc kích hoạt lại kênh.
    /// </summary>
    private async Task<bool> PurgeBlocksPairingAsync(Guid channelId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        return await db.ZaloPersonalPurgeJobs.AnyAsync(x => x.SocialChannelId == channelId && x.Status != ZaloPersonalPurgeStatus.Done, ct);
    }

    private async Task<Dictionary<Guid, ZaloPersonalPurgeInfo>> LatestPurgesAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct)
    {
        if (channelIds.Count == 0) return [];
        var jobs = (await db.ZaloPersonalPurgeJobs.AsNoTracking().Where(x => channelIds.Contains(x.SocialChannelId)).ToListAsync(ct))
            .GroupBy(x => x.SocialChannelId).Select(g => g.OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.Id).First()).ToArray();
        var userIds = jobs.Select(x => x.RequestedByUserId).Distinct().ToArray();
        var names = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.FullName ?? x.Email }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return jobs.ToDictionary(x => x.SocialChannelId, x => ToInfo(x, names.GetValueOrDefault(x.RequestedByUserId)));
    }

    private async Task<ZaloPersonalPurgeInfo> ToInfoAsync(ZaloPersonalPurgeJobModel job, CancellationToken ct)
        => ToInfo(job, await db.Users.AsNoTracking().Where(x => x.Id == job.RequestedByUserId)
            .Select(x => x.FullName ?? x.Email).SingleOrDefaultAsync(ct));

    private static ZaloPersonalPurgeInfo ToInfo(ZaloPersonalPurgeJobModel job, string? requestedByName)
        => new(job.Id, job.Status, job.RequestedAt, job.CompletedAt, job.ConversationsDeleted, job.MessagesDeleted,
            job.OtherRowsDeleted, job.LastErrorCode, job.RequestedByUserId, requestedByName);
}
