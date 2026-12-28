using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed class EfZaloPersonalPeopleStore(AppDbContext db, TimeProvider clock) : IZaloPersonalPeopleStore
{
    public async Task<ZaloPersonalShareState?> GetShareAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } device) return null;
        return State(await ZaloPersonalPeopleGate.ShareAsync(db, device.ChannelId, ct));
    }

    public async Task<ZaloPersonalShareReply> SetShareAsync(Guid deviceId, string zaloUserId, bool agree, long? version,
        CancellationToken ct)
    {
        var notDevice = new ZaloPersonalShareReply(ZaloPersonalPeopleStatus.NotDevice, null);
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } found) return notDevice;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {found.ChannelId} FOR UPDATE", ct);
        // Xác thực lại sau khi khoá: thu hồi hay ngắt kênh có thể vừa chạy xong.
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } device) return notDevice;

        var share = await db.ZaloPersonalPeopleShares.SingleOrDefaultAsync(x => x.SocialChannelId == device.ChannelId, ct);
        var before = share?.Choice ?? ZaloPersonalShareChoice.Unanswered;
        if (agree)
        {
            // Lần bật gửi lại muộn không được đè lên lần tắt mới hơn.
            if (version != (share?.Version ?? 0)) return new(ZaloPersonalPeopleStatus.Conflict, State(share));
            if (before == ZaloPersonalShareChoice.Agreed) return new(ZaloPersonalPeopleStatus.Ok, State(share));
        }
        if (share is null) db.ZaloPersonalPeopleShares.Add(share = new() { SocialChannelId = device.ChannelId });
        var now = clock.GetUtcNow().UtcDateTime;
        share.Choice = agree ? ZaloPersonalShareChoice.Agreed : ZaloPersonalShareChoice.Declined;
        share.Version++;
        share.ChangedAt = now;
        share.ChangedByDeviceId = deviceId;
        if (!agree)
            await db.ZaloPersonalPeople.Where(x => x.SocialChannelId == device.ChannelId).ExecuteDeleteAsync(ct);
        if (agree || before != ZaloPersonalShareChoice.Declined)
            db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
            {
                Id = Guid.NewGuid(), At = now, ActorUserId = device.PairedBy, SocialChannelId = device.ChannelId, DeviceId = deviceId,
                Action = agree ? ZaloPersonalAuditActions.PeopleShareOn : ZaloPersonalAuditActions.PeopleShareOff
            });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ZaloPersonalPeopleStatus.Ok, State(share));
    }

    private sealed record PairedDevice(Guid ChannelId, Guid PairedBy);

    private Task<PairedDevice?> DeviceAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
        => (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.RevokedAt == null && c.IsActive && !c.IsDeleted
                && c.ChannelType == SocialChannelType.ZaloPersonal && c.ExternalPageId == zaloUserId
            select new PairedDevice(c.Id, d.CreatedByUserId)).SingleOrDefaultAsync(ct);

    private static ZaloPersonalShareState State(ZaloPersonalPeopleShareModel? share) => new(share?.Choice switch
    {
        ZaloPersonalShareChoice.Agreed => "dong-y",
        ZaloPersonalShareChoice.Declined => "tu-choi",
        _ => "chua-tra-loi"
    }, share?.Version ?? 0);
}
