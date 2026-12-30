using Backend.Application.Auth;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Lượt gửi tin Zalo cá nhân: phần của nhân viên (và các hàm chung). Mọi hàm ghi chạy trong một giao dịch đã khoá hàng kênh,
/// và chốt hạn trước khi làm việc của mình.
/// </summary>
public sealed partial class EfZaloPersonalSendStore(AppDbContext db, TimeProvider clock, IOptions<ZaloPersonalSendOptions> options,
    ZaloPersonalSendLedger ledger, IZaloPersonalSendProtector protector, ZaloPersonalSendSignal signal, IZaloPersonalStore personal,
    IPanelUserReader users, IOptions<ZaloCampaignOptions> campaignOptions, IZaloCampaignCrmPort campaignCrm, ILogger<EfZaloPersonalSendStore>? logger = null)
    : IZaloPersonalSendStore
{
    /// <summary>Máy có nhịp báo sống trong khoảng này được coi là đang mở Zalo.</summary>
    private static readonly TimeSpan AliveFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RefusalLock = TimeSpan.FromMinutes(10);
    private const string Ready = "san-sang";

    private readonly ZaloPersonalSendOptions settings = options.Value;
    private readonly ZaloCampaignOptions campaignSettings = campaignOptions.Value;
    /// <summary>Đặt dừng an toàn chung khi gửi tin gặp lỗi Zalo (bước báo kết quả).</summary>
    private readonly IZaloPersonalStore personalStore = personal;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    // Bật chiến dịch thì cấu hình chỉ được chặt hơn mức của thiết kế: 200 tin mỗi ngày, 10 giây giữa hai khách.
    private bool CampaignsOn => campaignSettings.EffectiveMode != ZaloCampaignOptions.Off;
    private int DailyLimit => CampaignsOn ? Math.Min(settings.DailyLimit, ZaloPersonalSendOptions.DefaultDailyLimit) : settings.DailyLimit;
    private ZaloPersonalSendGaps Gaps => new(TimeSpan.FromMilliseconds(settings.MinGapMs),
        TimeSpan.FromMilliseconds(Math.Max(Math.Max(settings.OtherChatGapMs, settings.MinGapMs),
            CampaignsOn ? ZaloPersonalSendOptions.DefaultOtherChatGapMs : 0)));

    /// <param name="ConversationId">Rỗng: người bạn chưa có hội thoại.</param>
    private sealed record Target(Guid ConversationId, Guid ChannelId, bool IsGroup, string ThreadId, string AccountName, bool ChannelLive);

    private sealed record Friend(ZaloPersonalPersonModel Person, string AccountName);

    public async Task<ZaloPersonalSendView?> GetViewAsync(Guid conversationId, CancellationToken ct)
    {
        if (await FindTargetAsync(conversationId, ct) is not { } target) return null;
        return await ViewAsync(target, null, ct);
    }

    public Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, Guid staffId, CancellationToken ct)
        => CreateAsync(conversationId, requestId, text, null, staffId, ct);

    public Task<ZaloPersonalSendReply?> CreateImageAsync(Guid conversationId, Guid requestId, string? text, ZaloPersonalSendUpload image,
        Guid staffId, CancellationToken ct) => CreateAsync(conversationId, requestId, text, image, staffId, ct);

    private async Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, ZaloPersonalSendUpload? upload,
        Guid staffId, CancellationToken ct)
    {
        // Kiểm và mã hoá trước khi khoá kênh: ảnh có thể tới 8 MB.
        var image = upload is null ? null : Pack(upload);
        if (await FindTargetAsync(conversationId, ct) is not { } found) return null;
        var reply = await InChannelAsync<ZaloPersonalSendReply?>(found.ChannelId, async () =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {conversationId} FOR UPDATE", ct);
            if (await FindTargetAsync(conversationId, ct) is not { } target) return (null, false);

            // Xét trước mọi kiểm tra khác: gửi lại cùng một yêu cầu luôn thấy đúng lượt đã tạo.
            var existing = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .SingleOrDefaultAsync(x => x.SocialChannelId == target.ChannelId && x.RequestId == requestId, ct);
            if (existing is not null)
                return existing.PageConversationId == conversationId && existing.StaffUserId == staffId
                    ? (new(null, await ViewAsync(target, existing, ct)), false)
                    : (await RefuseAsync(target, ZaloPersonalSendReasons.DaXuLy, ct), false);

            var mode = await ModeAsync(target, ct);
            if (mode != Ready) return (await RefuseAsync(target, mode, ct), false);
            if (upload is not null && image is null) return (await RefuseAsync(target, ZaloPersonalSendReasons.SaiAnh, ct), false);
            if (image is not null && !await ImageReadyAsync(target.ChannelId, ct))
                return (await RefuseAsync(target, ZaloPersonalSendReasons.BanCuAnh, ct), false);
            if ((image is null ? ZaloPersonalSendRules.Clean(text) : ZaloPersonalSendRules.CleanCaption(text)) is not { } cleaned)
                return (await RefuseAsync(target, ZaloPersonalSendReasons.SaiNoiDung, ct), false);
            if (await BlocksManual(conversationId).AnyAsync(ct))
                return (await RefuseAsync(target, ZaloPersonalSendReasons.DangCoTin, ct), false);

            var fromPersonId = await ReadmitAsync(target, ct);
            var attempt = await InsertAsync(target, requestId, cleaned, KindOf(image), staffId, await StaffNameAsync(staffId, ct), null,
                fromPersonId, ct);
            if (image is not null)
            {
                image.AttemptId = attempt.Id;
                db.ZaloPersonalSendImages.Add(image);
                await db.SaveChangesAsync(ct);
            }
            return (new(null, await ViewAsync(target, attempt, ct)), true);
        }, ct);
        return reply;
    }

    public async Task<ZaloPersonalPersonView?> GetPersonViewAsync(Guid personId, CancellationToken ct)
    {
        if (await FindFriendAsync(personId, ct) is not { } friend) return null;
        var target = await FriendTargetAsync(friend, ct);
        return new(target.ConversationId == Guid.Empty ? null : target.ConversationId, friend.Person.Name, friend.Person.AvatarUrl,
            await ViewAsync(target, null, ct));
    }

    public async Task<ZaloPersonalPersonReply?> CreateForPersonAsync(Guid personId, Guid requestId, string? text, Guid staffId,
        CancellationToken ct)
    {
        // Tắt công tắc thì dòng người bị xoá: lần gửi lại vẫn phải thấy lượt đã tạo, nên tìm kênh từ lượt.
        var channelId = await db.ZaloPersonalPeople.AsNoTracking().Where(x => x.Id == personId)
                            .Select(x => (Guid?)x.SocialChannelId).SingleOrDefaultAsync(ct)
                        ?? await db.ZaloPersonalSendAttempts.AsNoTracking().Where(x => x.RequestId == requestId && x.FromPersonId == personId)
                            .Select(x => (Guid?)x.SocialChannelId).FirstOrDefaultAsync(ct);
        if (channelId is not { } channel) return null;
        return await InChannelAsync<ZaloPersonalPersonReply?>(channel, async () =>
        {
            // Xét trước mọi kiểm tra khác, kể cả người đó còn là bạn hay không.
            var existing = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .SingleOrDefaultAsync(x => x.SocialChannelId == channel && x.RequestId == requestId, ct);
            if (existing is not null)
            {
                if (existing.StaffUserId != staffId || existing.FromPersonId != personId)
                    return (new(ZaloPersonalSendReasons.DaXuLy, null, null), false);
                if (await FindTargetAsync(existing.PageConversationId, ct) is not { } sent) return (null, false);
                return (new(null, existing.PageConversationId, await ViewAsync(sent, existing, ct)), false);
            }

            if (await FindFriendAsync(personId, ct) is not { } friend) return (null, false);
            var target = await FriendTargetAsync(friend, ct);
            if (target.ConversationId != Guid.Empty)
            {
                await LockConversationAsync(target.ConversationId, ct);
                target = await FriendTargetAsync(friend, ct);
            }
            Guid? current = target.ConversationId == Guid.Empty ? null : target.ConversationId;

            async Task<(ZaloPersonalPersonReply?, bool)> Refused(string reason)
                => (new(reason, current, await ViewAsync(target, null, ct)), false);

            var mode = await ModeAsync(target, ct);
            Task<bool> HasOpenAsync() => BlocksManual(target.ConversationId).AnyAsync(ct);

            // Đang có lượt mở thì báo điều đó trước hạn mức: chính lượt đang chờ ấy có thể là lượt chiếm chỗ cuối.
            if (mode == ZaloPersonalSendReasons.HetHanMuc && await HasOpenAsync()) return await Refused(ZaloPersonalSendReasons.DangCoTin);
            if (mode != Ready) return await Refused(mode);
            if (ZaloPersonalSendRules.Clean(text) is not { } cleaned) return await Refused(ZaloPersonalSendReasons.SaiNoiDung);
            if (await HasOpenAsync()) return await Refused(ZaloPersonalSendReasons.DangCoTin);

            // Từ đây mới ghi: mọi lối từ chối ở trên không để lại gì.
            if (current is null) target = target with { ConversationId = await CreateConversationAsync(friend.Person, ct) };
            await AdmitAsync(target, personId, ct);
            var attempt = await InsertAsync(target, requestId, cleaned, ZaloPersonalSendAttemptModel.TextKind, staffId,
                await StaffNameAsync(staffId, ct), null, personId, ct);
            return (new(null, target.ConversationId, await ViewAsync(target, attempt, ct)), true);
        }, ct);
    }

    /// <summary>Null: không còn là bạn, hoặc tài khoản đã ngắt, đã xoá, còn việc xoá chưa xong.</summary>
    private Task<Friend?> FindFriendAsync(Guid personId, CancellationToken ct)
        => (from p in db.ZaloPersonalPeople.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on p.SocialChannelId equals c.Id
            where p.Id == personId && p.IsFriend && c.ChannelType == SocialChannelType.ZaloPersonal && c.IsActive && !c.IsDeleted
                && !db.ZaloPersonalPurgeJobs.Any(j => j.SocialChannelId == c.Id && j.Status != ZaloPersonalPurgeStatus.Done)
            select new Friend(p, c.PageName)).SingleOrDefaultAsync(ct);

    private async Task<Target> FriendTargetAsync(Friend friend, CancellationToken ct)
    {
        var channelId = friend.Person.SocialChannelId;
        var key = "zalo-direct:" + friend.Person.ZaloUserId;
        var conversationId = await db.PageConversations.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.ExternalConversationId == key && !x.IsDeleted)
            .Select(x => x.Id).SingleOrDefaultAsync(ct);
        return new(conversationId, channelId, false, friend.Person.ZaloUserId, friend.AccountName, true);
    }

    private Task LockConversationAsync(Guid conversationId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {conversationId} FOR UPDATE", ct);

    /// <summary>
    /// Cùng khoá duy nhất với đường đồng bộ và đường nhận tin. Chưa tạo khách, chưa chia người. Người gọi đã giữ khoá hàng kênh.
    /// </summary>
    private async Task<Guid> CreateConversationAsync(ZaloPersonalPersonModel person, CancellationToken ct)
    {
        var key = "zalo-direct:" + person.ZaloUserId;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageConversations" ("Id", "SocialChannelId", "ConversationKind", "ExternalConversationId", "ParticipantExternalId", "ParticipantName", "ParticipantAvatarUrl", "UnreadCount", "MessageCount", "InboxStatus", "CreatedAt", "IsDeleted")
            VALUES (gen_random_uuid(), {person.SocialChannelId}, {(int)ZaloConversationKind.Direct}, {key}, {person.ZaloUserId}, {NameOf(person)}, {person.AvatarUrl}, 0, 0, {(int)MessageInboxStatus.New}, {Now}, false)
            ON CONFLICT ("SocialChannelId", "ExternalConversationId") WHERE "ExternalConversationId" LIKE 'zalo-%' AND "IsDeleted" = false DO NOTHING
            """, ct);
        var id = await db.PageConversations.AsNoTracking()
            .Where(x => x.SocialChannelId == person.SocialChannelId && x.ExternalConversationId == key && !x.IsDeleted)
            .Select(x => x.Id).SingleAsync(ct);
        await LockConversationAsync(id, ct);
        return id;
    }

    /// <summary>
    /// Chat 1-1 không còn (hoặc chưa có) dòng đồng bộ mà người đó đang là bạn thì vẫn gửi được: mã người đó; còn lại null.
    /// </summary>
    private async Task<Guid?> FriendToAdmitAsync(Target target, CancellationToken ct)
    {
        if (target.IsGroup || await ZaloPersonalSendGate.IsReceivedAsync(db, target.ChannelId, false, target.ThreadId, ct)) return null;
        return await db.ZaloPersonalPeople.AsNoTracking()
            .Where(x => x.SocialChannelId == target.ChannelId && x.ZaloUserId == target.ThreadId && x.IsFriend)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
    }

    /// <summary>
    /// Cho lượt sắp tạo trong một hội thoại đã có: được gửi nhờ là bạn bè thì ghi lại dòng chat, và trả mã người để đánh dấu lượt.
    /// Gọi sau mọi kiểm tra.
    /// </summary>
    private async Task<Guid?> ReadmitAsync(Target target, CancellationToken ct)
    {
        if (await FriendToAdmitAsync(target, ct) is not { } personId) return null;
        await AdmitAsync(target, personId, ct);
        return personId;
    }

    /// <summary>
    /// Ghi dòng chat đã đồng bộ cho người bạn này nếu chưa có, để cổng nhận lượt và cổng nhận tin coi chat là đang nhận.
    /// Người gọi đã giữ khoá hàng kênh.
    /// </summary>
    private async Task AdmitAsync(Target target, Guid personId, CancellationToken ct)
    {
        if (await ZaloPersonalSendGate.IsReceivedAsync(db, target.ChannelId, false, target.ThreadId, ct)) return;
        var person = await db.ZaloPersonalPeople.AsNoTracking().SingleAsync(x => x.Id == personId, ct);
        db.ZaloPersonalSelectedChats.Add(new ZaloPersonalSelectedChatModel
        {
            SocialChannelId = target.ChannelId, ThreadId = target.ThreadId, Name = NameOf(person), AvatarUrl = person.AvatarUrl,
            // Không máy nào chọn chat này: CRM ghi.
            SelectedAt = Now, SelectedByDeviceId = Guid.Empty,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Không có tên thì dùng mã, như đường nhận tin.</summary>
    private static string NameOf(ZaloPersonalPersonModel person) => person.Name.Length > 0 ? person.Name : person.ZaloUserId;

    private static string KindOf(ZaloPersonalSendImageModel? image)
        => image is null ? ZaloPersonalSendAttemptModel.TextKind : ZaloPersonalSendAttemptModel.ImageKind;

    /// <summary>Null: không phải ảnh gửi được.</summary>
    private ZaloPersonalSendImageModel? Pack(ZaloPersonalSendUpload upload)
        => ZaloPersonalSendRules.ImageExtension(upload) is not { } extension ? null : new()
        {
            Id = Guid.NewGuid(), Extension = extension, Width = upload.Width, Height = upload.Height, Size = upload.Content.Length,
            EncryptedContent = protector.Protect(upload.Content),
        };

    /// <summary>Máy đang hỏi chờ, hoặc đang bận đưa một ảnh lên Zalo (lúc đó máy không hỏi chờ, có thể lâu hơn mốc hỏi chờ).</summary>
    private IQueryable<ZaloPersonalDeviceModel> ReadyDevices(Guid channelId)
    {
        var now = Now;
        var pollFrom = now - ZaloPersonalSendLedger.ReadyFor;
        var claimFrom = now - ZaloPersonalSendLedger.ImageReportWithin;
        return db.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId == channelId && x.RevokedAt == null
            && (x.SendPollStartedAt >= pollFrom || db.ZaloPersonalSendAttempts.Any(a => a.SocialChannelId == channelId && a.DeviceId == x.Id
                && a.Status == ZaloPersonalSendStatus.Claimed && a.Kind == ZaloPersonalSendAttemptModel.ImageKind && a.ClaimedAt >= claimFrom)));
    }

    /// <summary>Có máy sẵn sàng mà gửi được ảnh.</summary>
    private async Task<bool> ImageReadyAsync(Guid channelId, CancellationToken ct)
        => (await ReadyDevices(channelId).Select(x => x.ExtensionVersion).ToListAsync(ct)).Any(ZaloPersonalSendRules.SendsImages);

    private async Task<string> StaffNameAsync(Guid staffId, CancellationToken ct)
    {
        var staff = await db.Users.AsNoTracking().Where(x => x.Id == staffId)
            .Select(x => new { x.FullName, x.UserName }).SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(staff?.FullName) ? staff?.UserName ?? string.Empty : staff.FullName;
    }

    /// <summary>Lượt đang mở chặn tin gõ tay: mọi lượt, trừ lượt chiến dịch còn chờ máy (sẽ bị rút).</summary>
    private IQueryable<ZaloPersonalSendAttemptModel> BlocksManual(Guid conversationId)
        => db.ZaloPersonalSendAttempts.Where(x => x.PageConversationId == conversationId && x.IsOpen
            && !(x.IsCampaign && x.Status == ZaloPersonalSendStatus.Waiting));

    /// <summary>Thêm một lượt chờ máy và lưu. Tin gõ tay đi trước: rút lượt chiến dịch đang chờ.</summary>
    private async Task<ZaloPersonalSendAttemptModel> InsertAsync(Target target, Guid requestId, string text, string kind, Guid staffId,
        string staffName, Guid? retryOf, Guid? fromPersonId, CancellationToken ct, Guid? campaignItemId = null, bool isCampaign = false)
    {
        var now = Now;
        if (!isCampaign) await ZaloPersonalSendGate.WithdrawCampaignAsync(db, target.ChannelId, now, ct);
        var lastClientId = await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == target.ChannelId)
            .MaxAsync(x => (long?)x.ClientMessageId, ct) ?? 0;
        var attempt = new ZaloPersonalSendAttemptModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = target.ChannelId,
            PageConversationId = target.ConversationId,
            RequestId = requestId,
            Kind = kind,
            EncryptedText = protector.Protect(text),
            StaffUserId = staffId,
            StaffName = staffName,
            RetryOfAttemptId = retryOf,
            FromPersonId = fromPersonId,
            CampaignItemId = campaignItemId,
            IsCampaign = isCampaign,
            // Giờ tính bằng mili giây như Zalo Web, luôn tăng trong một tài khoản; cũng phân thứ tự khi trùng giờ tạo.
            ClientMessageId = Math.Max(new DateTimeOffset(now).ToUnixTimeMilliseconds(), lastClientId + 1),
            Status = ZaloPersonalSendStatus.Waiting,
            IsOpen = true,
            CreatedAt = now,
        };
        db.ZaloPersonalSendAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        return attempt;
    }

    public async Task<ZaloPersonalSendReply?> CancelAsync(Guid attemptId, Guid staffId, CancellationToken ct)
    {
        var found = await db.ZaloPersonalSendAttempts.AsNoTracking().Where(x => x.Id == attemptId)
            .Select(x => new { x.SocialChannelId, x.PageConversationId }).SingleOrDefaultAsync(ct);
        if (found is null) return null;
        return await InChannelAsync<ZaloPersonalSendReply?>(found.SocialChannelId, async () =>
        {
            var attempt = await db.ZaloPersonalSendAttempts.SingleOrDefaultAsync(x => x.Id == attemptId, ct);
            if (attempt is null || await FindTargetAsync(found.PageConversationId, ct) is not { } target) return (null, false);
            var waiting = attempt.Status == ZaloPersonalSendStatus.Waiting;
            if (waiting)
            {
                ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.DaHuy, Now);
                await db.SaveChangesAsync(ct);
            }
            return (new(waiting ? null : ZaloPersonalSendReasons.DaXuLy, await ViewAsync(target, attempt, ct)), waiting);
        }, ct);
    }

    public Task<ZaloPersonalSendReply?> ConfirmAsync(Guid attemptId, Guid staffId, CancellationToken ct)
        => ResolveAsync(attemptId, async (target, attempt) =>
        {
            if (!IsUnresolved(attempt)) return (await DoneAsync(target, attempt, ct), false);
            attempt.ResolvedByUserId = staffId;
            attempt.ResolvedByName = await StaffNameAsync(staffId, ct);
            await ledger.ConfirmAsync(attempt, ct);
            return (new(null, await ViewAsync(target, attempt, ct)), true);
        }, ct);

    public Task<ZaloPersonalSendReply?> ResendAsync(Guid attemptId, Guid requestId, Guid staffId, CancellationToken ct)
        => ResolveAsync(attemptId, async (target, old) =>
        {
            // Trình duyệt gửi lại cùng yêu cầu: trả đúng lượt đã tạo.
            var existing = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .SingleOrDefaultAsync(x => x.SocialChannelId == target.ChannelId && x.RequestId == requestId, ct);
            if (existing is not null)
                return existing.RetryOfAttemptId == attemptId && existing.StaffUserId == staffId
                    ? (new(null, await ViewAsync(target, existing, ct)), false)
                    : (await DoneAsync(target, old, ct), false);
            if (!IsUnresolved(old)) return (await DoneAsync(target, old, ct), false);

            var mode = await ModeAsync(target, ct);
            if (mode != Ready) return (await RefuseAsync(target, mode, ct), false);
            var withImage = old.Kind == ZaloPersonalSendAttemptModel.ImageKind;
            var kept = protector.Unprotect(old.EncryptedText);
            if ((withImage ? kept : ZaloPersonalSendRules.Clean(kept)) is not { } text
                || withImage && !await db.ZaloPersonalSendImages.AnyAsync(x => x.AttemptId == old.Id, ct))
                return (await RefuseAsync(target, ZaloPersonalSendReasons.SaiNoiDung, ct), false);
            if (withImage && !await ImageReadyAsync(target.ChannelId, ct))
                return (await RefuseAsync(target, ZaloPersonalSendReasons.BanCuAnh, ct), false);
            if (await BlocksManual(target.ConversationId).AnyAsync(x => x.Id != old.Id, ct))
                return (await RefuseAsync(target, ZaloPersonalSendReasons.DangCoTin, ct), false);

            var staffName = await StaffNameAsync(staffId, ct);
            // Lượt của người bạn thì lượt gửi lại vẫn là của người bạn, kể cả khi dòng chat còn.
            var fromPersonId = await ReadmitAsync(target, ct) ?? old.FromPersonId;
            old.Resolution = ZaloPersonalSendResolution.Resent;
            old.IsOpen = false;
            old.ResolvedByUserId = staffId;
            old.ResolvedByName = staffName;
            // Đóng lượt cũ trước: mỗi hội thoại chỉ một lượt đang mở.
            await db.SaveChangesAsync(ct);
            var attempt = await InsertAsync(target, requestId, text, old.Kind, staffId, staffName, old.Id, fromPersonId, ct,
                old.CampaignItemId);
            // Mục chiến dịch theo lượt mới; khoá mục đã giữ từ khung chung.
            if (old.CampaignItemId is { } itemId)
                await db.ZaloCampaignItems.Where(x => x.Id == itemId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.AttemptId, (Guid?)attempt.Id), ct);
            // Ảnh đi theo lượt mới; lượt cũ không giữ bản nào.
            await db.ZaloPersonalSendImages.Where(x => x.AttemptId == old.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AttemptId, attempt.Id), ct);
            return (new(null, await ViewAsync(target, attempt, ct)), true);
        }, ct);

    private static bool IsUnresolved(ZaloPersonalSendAttemptModel attempt)
        => attempt.Status == ZaloPersonalSendStatus.Unknown && attempt.IsOpen;

    private async Task<ZaloPersonalSendReply> DoneAsync(Target target, ZaloPersonalSendAttemptModel attempt, CancellationToken ct)
        => new(ZaloPersonalSendReasons.DaXuLy, await ViewAsync(target, attempt, ct));

    /// <summary>Gỡ một lượt "Chưa rõ": trong khung chung, khoá thêm hàng hội thoại rồi đọc lại lượt. Null: không có lượt này.</summary>
    private async Task<ZaloPersonalSendReply?> ResolveAsync(Guid attemptId,
        Func<Target, ZaloPersonalSendAttemptModel, Task<(ZaloPersonalSendReply?, bool)>> resolve, CancellationToken ct)
    {
        var found = await db.ZaloPersonalSendAttempts.AsNoTracking().Where(x => x.Id == attemptId)
            .Select(x => new { x.SocialChannelId, x.PageConversationId }).SingleOrDefaultAsync(ct);
        if (found is null) return null;
        return await InChannelAsync<ZaloPersonalSendReply?>(found.SocialChannelId, async () =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {found.PageConversationId} FOR UPDATE", ct);
            var attempt = await db.ZaloPersonalSendAttempts.SingleOrDefaultAsync(x => x.Id == attemptId, ct);
            if (attempt is null || await FindTargetAsync(found.PageConversationId, ct) is not { } target) return (null, false);
            return await resolve(target, attempt);
        }, ct);
    }

    public async Task<bool> SetSwitchAsync(Guid channelId, bool enabled, Guid adminId, CancellationToken ct)
        => await InChannelAsync(channelId, async () =>
        {
            if (await LiveAccountAsync(channelId, ct) is not { } live || enabled && !live) return (false, false);
            var now = Now;
            if (!enabled)
                await ZaloPersonalSendGate.DisableAsync(db, channelId, ZaloPersonalSendReasons.DaTat, now, ct);
            else if (await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId)
                         .ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, true), ct) == 0)
            {
                // Dừng an toàn do lỗi Zalo có từ trước khi có hàng trạng thái: chưa ai ghi tạm dừng gửi, nên ghi lúc này.
                var halt = await db.ZaloPersonalActiveCallStates.AsNoTracking().Where(x => x.SocialChannelId == channelId)
                    .Select(x => x.HaltReason).SingleOrDefaultAsync(ct);
                var zaloError = halt == "loi-zalo" || halt?.StartsWith("loi-zalo-", StringComparison.Ordinal) == true;
                db.ZaloPersonalSendStates.Add(new ZaloPersonalSendStateModel
                { SocialChannelId = channelId, Enabled = true, PauseReason = zaloError ? halt : null, PausedAt = zaloError ? now : null });
            }
            Audit(now, adminId, enabled ? ZaloPersonalAuditActions.BatGuiTin : ZaloPersonalAuditActions.TatGuiTin, channelId);
            await db.SaveChangesAsync(ct);
            return (true, true);
        }, ct);

    public async Task<bool> ResumeAsync(Guid channelId, Guid adminId, CancellationToken ct)
        => await InChannelAsync(channelId, async () =>
        {
            if (await LiveAccountAsync(channelId, ct) is null) return (false, false);
            await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, (string?)null)
                    .SetProperty(x => x.PausedAt, (DateTime?)null).SetProperty(x => x.UnknownStreak, 0), ct);
            Audit(Now, adminId, ZaloPersonalAuditActions.MoLaiGuiTin, channelId);
            await db.SaveChangesAsync(ct);
            return (true, true);
        }, ct);

    /// <summary>Null: không có tài khoản Zalo cá nhân này. False: đã ngắt, đã xoá hoặc còn việc xoá chưa xong.</summary>
    private Task<bool?> LiveAccountAsync(Guid channelId, CancellationToken ct)
        => db.SocialChannels.AsNoTracking().Where(x => x.Id == channelId && x.ChannelType == SocialChannelType.ZaloPersonal)
            .Select(c => (bool?)(c.IsActive && !c.IsDeleted && !db.ZaloPersonalPurgeJobs
                .Any(j => j.SocialChannelId == c.Id && j.Status != ZaloPersonalPurgeStatus.Done)))
            .SingleOrDefaultAsync(ct);

    private void Audit(DateTime at, Guid actor, string action, Guid channelId)
        => db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
        { Id = Guid.NewGuid(), At = at, ActorUserId = actor, Action = action, SocialChannelId = channelId });

    public async Task<IReadOnlyList<Guid>> ListDueChannelsAsync(CancellationToken ct)
    {
        var oldest = Now - ZaloPersonalSendLedger.ContentKeptFor;
        var due = await db.ZaloPersonalSendAttempts.AsNoTracking()
            // Điều kiện đầu trùng bộ lọc của chỉ mục; lượt chờ và đã nhận luôn đang mở.
            .Where(x => x.IsOpen || x.EncryptedText != null)
            .Where(x => x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed
                || x.CreatedAt <= oldest)
            .Select(x => x.SocialChannelId).Distinct().ToListAsync(ct);
        var unresolved = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.Status == ZaloPersonalSendStatus.Unknown && x.IsOpen)
            .Select(x => new { x.SocialChannelId, x.EncryptedText }).ToListAsync(ct);
        var campaigns = await new ZaloCampaignLedger(db, clock).DueChannels(Now).ToListAsync(ct);
        return due.Union(unresolved.Where(x => protector.Unprotect(x.EncryptedText) is null).Select(x => x.SocialChannelId))
            .Union(campaigns).ToList();
    }

    public async Task SettleAsync(Guid channelId, CancellationToken ct)
        => await InChannelAsync(channelId, async () => (true, await DispatchAsync(channelId, ct)), ct);

    /// <summary>
    /// Khung chung: mở giao dịch, khoá hàng kênh rồi khoá mục chiến dịch, chốt hạn (đã lưu), đưa kết quả vào chiến dịch, làm việc,
    /// đưa kết quả lần nữa, commit, rồi đánh thức lần hỏi chờ nếu hàng chờ đã đổi.
    /// </summary>
    /// <param name="report">Mã của lời báo kết quả: ghi nhật ký cả kết quả do việc làm chốt, không chỉ do chốt hạn.</param>
    internal async Task<T> InChannelAsync<T>(Guid channelId, Func<Task<(T Result, bool Changed)>> work, CancellationToken ct,
        Guid? report = null, Func<Task>? beforeSync = null)
    {
        // Đọc lại sau khi khoá, không dùng bản đã theo dõi từ trước.
        db.ChangeTracker.Clear();
        T result;
        bool changed;
        List<Outcome> outcomes;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
            if (beforeSync is not null) await beforeSync();
            await ZaloCampaignGate.LockItemsAsync(db, [channelId], ct);
            // Lượt còn mở (và lượt của lời báo) trước khi làm gì: thay đổi của chúng là kết quả cần ghi nhật ký.
            var before = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .Where(x => x.SocialChannelId == channelId && (x.IsOpen || report != null && x.Nonce == report))
                .Select(x => new Outcome(x.Id, x.Status, x.Reason)).ToListAsync(ct);
            var settled = await ledger.SettleAsync(channelId, Gaps, ct);
            db.ChangeTracker.Clear();
            outcomes = report is null ? await OutcomesSinceAsync(before, ct) : [];
            var synced = await SyncCampaignsAsync(channelId, ct);
            (result, var worked) = await work();
            if (report is not null) outcomes = await OutcomesSinceAsync(before, ct);
            changed = await SyncCampaignsAsync(channelId, ct) || settled || synced || worked;
            await ZaloPersonalSendGate.DropImagesAsync(db, channelId, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            // Giao dịch đã huỷ: bỏ cả những gì còn theo dõi để lần lưu sau trên cùng DbContext không ghi nó.
            db.ChangeTracker.Clear();
            throw;
        }
        // Chỉ sau khi commit: giao dịch huỷ thì không có kết quả nào.
        foreach (var x in outcomes)
            logger?.LogInformation("Zalo personal send {AttemptId} {Status} {Reason}", x.Id, StatusName(x.Status), x.Reason);
        if (changed) signal.Raise(channelId);
        return result;
    }

    /// <summary>Phần chiến dịch của khung chung. Kênh không có chiến dịch thì chỉ tốn một truy vấn.</summary>
    private async Task<bool> SyncCampaignsAsync(Guid channelId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        if (!await db.ZaloCampaigns.AnyAsync(x => x.SocialChannelId == channelId, ct)) return false;
        var campaigns = new ZaloCampaignLedger(db, clock);
        var changed = await campaigns.SyncAsync(channelId, ct);
        db.ChangeTracker.Clear();
        await campaigns.AdvanceAsync(channelId, ct);
        db.ChangeTracker.Clear();
        return changed;
    }

    private sealed record Outcome(Guid Id, ZaloPersonalSendStatus Status, string? Reason);

    /// <summary>Những lượt trong <paramref name="before"/> nay đã có kết quả khác.</summary>
    private async Task<List<Outcome>> OutcomesSinceAsync(List<Outcome> before, CancellationToken ct)
    {
        if (before.Count == 0) return [];
        var ids = before.Select(x => x.Id).ToList();
        var after = await db.ZaloPersonalSendAttempts.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new Outcome(x.Id, x.Status, x.Reason)).ToListAsync(ct);
        return after.Except(before)
            .Where(x => x.Status is not (ZaloPersonalSendStatus.Waiting or ZaloPersonalSendStatus.Claimed)).ToList();
    }

    private static string StatusName(ZaloPersonalSendStatus status) => status switch
    {
        ZaloPersonalSendStatus.Waiting => "cho-may",
        ZaloPersonalSendStatus.Claimed => "da-nhan",
        ZaloPersonalSendStatus.Sent => "da-gui",
        ZaloPersonalSendStatus.NotSent => "chua-gui",
        _ => "chua-ro",
    };

    private async Task<Target?> FindTargetAsync(Guid conversationId, CancellationToken ct)
    {
        var row = await (from p in db.PageConversations.AsNoTracking()
                         join c in db.SocialChannels.AsNoTracking() on p.SocialChannelId equals c.Id
                         where p.Id == conversationId && !p.IsDeleted && c.ChannelType == SocialChannelType.ZaloPersonal
                         select new
                         {
                             p.ExternalConversationId, c.Id, c.PageName,
                             Live = c.IsActive && !c.IsDeleted && !db.ZaloPersonalPurgeJobs
                                 .Any(j => j.SocialChannelId == c.Id && j.Status != ZaloPersonalPurgeStatus.Done),
                         }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        // Người nhận lấy từ hội thoại ở máy chủ: "zalo-direct:<mã>" hoặc "zalo-group:<mã>".
        var split = row.ExternalConversationId.IndexOf(':');
        return new(conversationId, row.Id, row.ExternalConversationId.StartsWith("zalo-group:", StringComparison.Ordinal),
            row.ExternalConversationId[(split + 1)..], row.PageName, row.Live);
    }

    /// <summary>Vì sao chưa tạo được lượt mới, theo đúng thứ tự kiểm của lúc tạo; <see cref="Ready"/> nếu tạo được.</summary>
    private async Task<string> ModeAsync(Target target, CancellationToken ct)
    {
        var now = Now;
        var state = await db.ZaloPersonalSendStates.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == target.ChannelId, ct);
        if (state is not { Enabled: true } || !settings.Allows(target.ConversationId) || !target.ChannelLive)
            return ZaloPersonalSendReasons.ChuaBat;
        if (state.PauseReason is not null) return ZaloPersonalSendReasons.TamDung;

        // Chỉ lượt gửi tay mới khoá gửi tay; lượt chiến dịch bị từ chối chỉ làm chiến dịch chờ.
        var latest = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.PageConversationId == target.ConversationId && !x.IsCampaign)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ClientMessageId).FirstOrDefaultAsync(ct);
        if (latest is { Status: ZaloPersonalSendStatus.NotSent, Reason: ZaloPersonalSendReasons.KhongGuiDuoc }
                && now - latest.SettledAt < RefusalLock
            || !await ZaloPersonalSendGate.IsReceivedAsync(db, target.ChannelId, target.IsGroup, target.ThreadId, ct)
                && await FriendToAdmitAsync(target, ct) is null)
            return ZaloPersonalSendReasons.KhongGuiDuoc;

        var waiting = await db.ZaloPersonalSendAttempts
            .CountAsync(x => x.SocialChannelId == target.ChannelId && x.Status == ZaloPersonalSendStatus.Waiting && !x.IsCampaign, ct);
        if (ClaimedToday(state, now) + waiting >= DailyLimit) return ZaloPersonalSendReasons.HetHanMuc;

        if (await ReadyDevices(target.ChannelId).AnyAsync(ct)) return Ready;
        var aliveFrom = now - AliveFor;
        var alive = await db.ZaloPersonalDevices.AsNoTracking()
            .Where(x => x.SocialChannelId == target.ChannelId && x.RevokedAt == null && x.LastSeenAt >= aliveFrom)
            .Select(x => new { x.ExtensionVersion }).ToListAsync(ct);
        if (alive.Count == 0) return ZaloPersonalSendReasons.KhongCoMay;
        return alive.Any(x => ZaloPersonalSendRules.IsCurrentVersion(x.ExtensionVersion))
            ? ZaloPersonalSendReasons.ChuaSanSang : ZaloPersonalSendReasons.BanCu;
    }

    private static int ClaimedToday(ZaloPersonalSendStateModel state, DateTime now)
        => state.Day == ZaloPersonalSendRules.VietnamDay(now) ? state.ClaimedToday : 0;

    private Task<ZaloPersonalSendAttemptModel?> LatestAsync(Guid conversationId, CancellationToken ct)
        => db.ZaloPersonalSendAttempts.AsNoTracking().Where(x => x.PageConversationId == conversationId)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ClientMessageId).FirstOrDefaultAsync(ct);

    private async Task<ZaloPersonalSendReply> RefuseAsync(Target target, string error, CancellationToken ct)
        => new(error, await ViewAsync(target, null, ct));

    /// <param name="attempt">Null: lượt mới nhất của hội thoại.</param>
    private async Task<ZaloPersonalSendView> ViewAsync(Target target, ZaloPersonalSendAttemptModel? attempt, CancellationToken ct)
    {
        var mode = await ModeAsync(target, ct);
        var pause = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => x.SocialChannelId == target.ChannelId)
            .Select(x => x.PauseReason).SingleOrDefaultAsync(ct);
        attempt ??= await LatestAsync(target.ConversationId, ct);
        var wait = attempt?.Status == ZaloPersonalSendStatus.Waiting ? await WaitSecondsAsync(target.ChannelId, attempt.Id, ct) : null;
        var campaign = attempt is { IsCampaign: true, CampaignItemId: { } itemId }
            ? await (from item in db.ZaloCampaignItems
                     join c in db.ZaloCampaigns on item.CampaignId equals c.Id
                     where item.Id == itemId
                     select c.Name).SingleOrDefaultAsync(ct)
            : null;
        return new(mode, target.AccountName, pause, attempt is null ? null : ToView(attempt, wait, campaign),
            mode == Ready && await ImageReadyAsync(target.ChannelId, ct));
    }

    /// <summary>Ước tính số giây tới lúc lượt đang chờ được nhận: giãn cách của lượt đầu hàng rồi của từng lượt đứng sau.</summary>
    private async Task<int?> WaitSecondsAsync(Guid channelId, Guid attemptId, CancellationToken ct)
    {
        var queue = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId)
            .Select(x => new { x.Id, x.PageConversationId }).ToListAsync(ct);
        var place = queue.FindIndex(x => x.Id == attemptId);
        if (place < 0) return null;
        var last = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => x.LastClaimAt).SingleOrDefaultAsync(ct);
        var wait = await ledger.GapLeftAsync(channelId, last, queue[0].PageConversationId, Gaps, Now, ct);
        for (var i = 1; i <= place; i++) wait += Gaps.Between(queue[i - 1].PageConversationId, queue[i].PageConversationId);
        return (int)Math.Ceiling(wait.TotalSeconds);
    }

    private ZaloPersonalSendAttemptView ToView(ZaloPersonalSendAttemptModel attempt, int? waitSeconds, string? campaignName)
    {
        var text = protector.Unprotect(attempt.EncryptedText);
        return new(attempt.Id, StatusName(attempt.Status), attempt.Reason, text, attempt.StaffName, attempt.CreatedAt,
            attempt.Status == ZaloPersonalSendStatus.Waiting,
            attempt.Status == ZaloPersonalSendStatus.Unknown && attempt.IsOpen && text is not null, waitSeconds, attempt.RequestId,
            attempt.MessageId is not null, attempt.Kind, campaignName);
    }
}
