using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Sổ lời gọi chủ động của tiện ích Zalo: giấy phép dùng một lần, hạn mức giờ và ngày, dừng an toàn, bàn giao từ 1.3.
/// Mọi thao tác chạy trong một transaction đã khoá hàng kênh (cùng khoá với thu hồi, ngắt kênh và ghép nối).
/// </summary>
public sealed partial class EfZaloPersonalStore
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Reply = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SameDeviceSpacing = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OtherDeviceGap = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan LegacyQuiet = TimeSpan.FromMinutes(65);
    private static readonly TimeSpan HandoffRetry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VietnamOffset = ZaloPersonalSendRules.VietnamOffset;
    private const int HourLimit = 60;
    private const int DayLimit = 200;
    /// <summary>Xem thành viên nhóm: 500 người của một nhóm hết 11 lời gọi.</summary>
    private const string GroupMembers = "group-members";
    /// <summary>Danh sách bạn bè của chính tài khoản: mỗi ngày một lần, thêm vài lần nhân viên tự bấm. Chỉ để hiện nhãn trên máy đó, nên gọi lỗi
    /// không đặt dừng an toàn cho cả kênh; máy tự chờ tới hôm sau. Sổ kết quả lời gọi không kèm danh sách; danh sách đi đường
    /// riêng (<see cref="EfZaloPersonalPeopleStore.ReplaceFriendsAsync"/>) khi tài khoản đã đồng ý.</summary>
    internal const string ContactList = "contact-list";
    private const int ContactListPerDay = 5;
    /// <summary>Nút "Tải thêm chat cũ": danh sách nhóm của chính tài khoản, và từng lô tin cũ của chat cá nhân. Mỗi lần nhân viên bấm là một lời gọi;
    /// gọi lỗi chỉ báo ở nút, không đặt dừng an toàn.</summary>
    private const string GroupList = "group-list";
    private const string OldMessages = "old-messages";
    private const int GroupListPerDay = 5;
    private const int OldMessagesPerDay = 30;
    private const int GroupMembersPerDay = 60;
    /// <summary>Loại lời gọi mà lỗi chỉ ghi vào sổ, không dừng cả kênh.</summary>
    private static bool IsQuiet(string kind) => kind is ContactList or GroupList or OldMessages;
    /// <summary>Trần riêng mỗi ngày, để không ăn hết lượt của tin cũ, tên nhóm và kết bạn. Null: chỉ theo trần chung.</summary>
    private static int? KindPerDay(string kind) => kind switch
    {
        GroupMembers => GroupMembersPerDay,
        ContactList => ContactListPerDay,
        GroupList => GroupListPerDay,
        OldMessages => OldMessagesPerDay,
        _ => null
    };
    /// <summary>Sàn giữa hai lần tìm, và giữa hai lời mời kết bạn.</summary>
    private static readonly TimeSpan FriendSpacing = TimeSpan.FromSeconds(5);
    /// <summary>Chờ khoá lâu hơn mức này thì bỏ giấy phép, để máy xin lại với đồng hồ mới.</summary>
    private static readonly TimeSpan MaxGrantWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FriendOpens = TimeSpan.FromHours(8);
    private static readonly TimeSpan FriendCloses = TimeSpan.FromHours(20);

    private sealed record LockedDevice(IDbContextTransaction Tx, ZaloPersonalDeviceIdentity Identity);

    /// <summary>Khung chung: mở transaction, khoá hàng kênh, xác thực lại thiết bị. Null nghĩa là 401.</summary>
    private async Task<LockedDevice?> LockDeviceAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        if (await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct) is not { } first) return null;
        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {first.ChannelId} FOR UPDATE", ct);
            if (await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct) is not { } current)
            {
                await tx.DisposeAsync();
                return null;
            }
            return new LockedDevice(tx, current);
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    private async Task<ZaloPersonalActiveCallStateModel> GetOrCreateStateAsync(Guid channelId, DateTime now, CancellationToken ct)
    {
        var state = await db.ZaloPersonalActiveCallStates.SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (state is not null) return state;
        state = new ZaloPersonalActiveCallStateModel { SocialChannelId = channelId, HaltSeq = 0, UpdatedAt = now };
        db.ZaloPersonalActiveCallStates.Add(state);
        return state;
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime NextVietnamMidnightAfter(DateTime utc) => Utc((utc + VietnamOffset).Date.AddDays(1) - VietnamOffset);
    private static DateTime VietnamMidnightOnOrBefore(DateTime utc) => Utc((utc + VietnamOffset).Date - VietnamOffset);
    private static int Millis(TimeSpan span) => (int)Math.Clamp(Math.Ceiling(span.TotalMilliseconds), 0, int.MaxValue);

    /// <summary>Đặt dừng. <paramref name="keepExisting"/>: đã có dừng thì giữ nguyên lần dừng cũ (không đổi lý do, không tăng HaltSeq).</summary>
    private static void SetHalt(ZaloPersonalActiveCallStateModel state, string reason, DateTime now, bool keepExisting)
    {
        if (keepExisting && state.HaltReason is not null) return;
        state.HaltReason = reason;
        state.HaltSeq += 1;
        state.HaltAt = now;
        state.UpdatedAt = now;
    }

    /// <summary>Đặt dừng và tạm dừng luôn lượt kết bạn: gỡ dừng không tự gửi tiếp, nhân viên phải bấm Tiếp tục.</summary>
    private async Task HaltAsync(ZaloPersonalActiveCallStateModel state, string reason, DateTime now, bool keepExisting, CancellationToken ct)
    {
        SetHalt(state, reason, now, keepExisting);
        await PauseFriendsAsync(state.SocialChannelId, FriendCalls.HaltPause, now, ct);
    }

    /// <summary>Gửi tin gặp lỗi Zalo: đặt dừng an toàn chung. Người gọi đã mở giao dịch và khoá kênh.</summary>
    public async Task HaltFromSendAsync(Guid channelId, int errorCode, DateTime now, CancellationToken ct)
    {
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        await HaltAsync(state, $"loi-zalo-{errorCode}", now, keepExisting: false, ct);
        await db.SaveChangesAsync(ct);
    }

    private Task PauseFriendsAsync(Guid channelId, string reason, DateTime now, CancellationToken ct)
        => friendCalls?.PauseForHaltAsync(channelId, reason, now, ct) ?? Task.CompletedTask;

    /// <summary>Chốt lời gọi, và nếu là lời gọi kết bạn thì chốt luôn dòng chờ của nó trong cùng giao dịch.</summary>
    private async Task SettleAsync(ZaloPersonalActiveCallModel call, string outcome, string? friendResult, string? peerId, DateTime now, CancellationToken ct)
    {
        call.Outcome = outcome;
        call.ResultAt = now;
        if (call.ItemId is { } itemId && friendCalls is not null)
            await friendCalls.CompleteAsync(call.SocialChannelId, itemId, call.Kind, call.Nonce, outcome, friendResult, peerId, now, ct);
    }

    /// <summary>Quá mốc này mà chưa có báo cáo thì coi như không rõ kết quả.</summary>
    private static DateTime OpenUntil(ZaloPersonalActiveCallModel open) => open.NotAfter + Slack + Reply + Margin;

    private async Task ExpireAsync(ZaloPersonalActiveCallModel open, ZaloPersonalActiveCallStateModel state, DateTime now, CancellationToken ct)
    {
        await SettleAsync(open, "expired", null, null, now, ct);
        if (!IsQuiet(open.Kind)) await HaltAsync(state, "khong-ro-ket-qua", now, keepExisting: false, ct);
    }

    /// <summary>Máy từng chạy 1.3: chờ trọn một giờ và sang ngày Việt Nam mới, theo đồng hồ CRM.</summary>
    private static void ExtendLegacyQuiet(ZaloPersonalActiveCallStateModel state, DateTime now)
    {
        var until = NextVietnamMidnightAfter(now + LegacyQuiet);
        if (state.LegacyQuietUntil is not { } current || current < until) state.LegacyQuietUntil = until;
        state.UpdatedAt = now;
    }

    /// <summary>Thu hồi thiết bị chưa bàn giao: bằng chứng 1.3 của nó có thể không bao giờ tới CRM, coi như có lỗi và từng chạy 1.3.</summary>
    private async Task HaltForUnhandedRevocationAsync(Guid channelId, IReadOnlyCollection<Guid> revokedDeviceIds, DateTime now, CancellationToken ct)
    {
        if (revokedDeviceIds.Count == 0) return;
        var handed = await db.ZaloPersonalHandoffs.AsNoTracking().Where(x => revokedDeviceIds.Contains(x.DeviceId))
            .Select(x => x.DeviceId).ToListAsync(ct);
        if (revokedDeviceIds.All(handed.Contains)) return;
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        await HaltAsync(state, "chua-ban-giao", now, keepExisting: true, ct);
        ExtendLegacyQuiet(state, now);
        await db.SaveChangesAsync(ct);
    }

    private static ZaloPersonalActiveCallReply Conflict(string reason, ZaloPersonalActiveCallStateModel? state = null,
        int? retryAfterMs = null, bool withHalt = false)
        => new(ZaloPersonalActiveCallStatus.Conflict, reason, retryAfterMs,
            withHalt ? state?.HaltReason : null, withHalt ? state?.HaltSeq : null);

    private static ZaloPersonalActiveCallReply OkWithHalt(ZaloPersonalActiveCallStateModel state)
        => new(ZaloPersonalActiveCallStatus.Ok, HaltReason: state.HaltReason, HaltSeq: state.HaltSeq);

    private static readonly ZaloPersonalActiveCallReply Unauthorized = new(ZaloPersonalActiveCallStatus.Unauthorized);

    /// <summary>Thiết bị chưa thu hồi mới nhất của kênh (theo CreatedAt rồi Id), cùng danh sách thiết bị chưa thu hồi.</summary>
    private async Task<(Guid MainId, List<Guid> ActiveIds)> ActiveDevicesAsync(Guid channelId, CancellationToken ct)
    {
        var devices = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId == channelId && x.RevokedAt == null)
            .Select(x => new { x.Id, x.CreatedAt }).ToListAsync(ct);
        var main = devices.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).First();
        return (main.Id, devices.Select(x => x.Id).ToList());
    }

    public async Task<ZaloPersonalActiveCallReply> GrantActiveCallAsync(Guid deviceId, string zaloUserId, string kind, Guid nonce, CancellationToken ct,
        Guid? itemId = null)
    {
        if (kind is not ("group-history" or "group-names" or GroupMembers or ContactList or GroupList or OldMessages) && !FriendCalls.IsFriend(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (FriendCalls.IsFriend(kind) != itemId.HasValue) throw new ArgumentException("Mã dòng chờ chỉ đi cùng lời gọi kết bạn.", nameof(itemId));
        if (await LockDeviceAsync(deviceId, zaloUserId, ct) is not { } locked) return Unauthorized;
        await using var tx = locked.Tx;
        var channelId = locked.Identity.ChannelId;
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        var reply = await DecideGrantAsync(deviceId, channelId, kind, nonce, itemId, state, now, ct);
        await db.SaveChangesAsync(ct);
        if (reply.Status != ZaloPersonalActiveCallStatus.Ok || itemId is null)
        {
            await tx.CommitAsync(ct);
            return reply;
        }

        // Các bước trên có thể phải chờ giao dịch khác giữ lượt, khách hoặc số này. Hạn vẫn tính từ lúc xét luật (nên không
        // vượt 20:00), còn mốc cấp là lúc này; chờ quá lâu thì bỏ cả giao dịch, dấu và dòng trở lại như chưa xin.
        var granted = clock.GetUtcNow().UtcDateTime;
        if (granted - now > MaxGrantWait)
        {
            await tx.RollbackAsync(ct);
            return Conflict("qua-som", retryAfterMs: 1000);
        }
        var call = db.ZaloPersonalActiveCalls.Local.Single(x => x.SocialChannelId == channelId && x.Nonce == nonce);
        call.GrantedAt = granted;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Tính hạn còn lại sau khi chốt, vì ghi đĩa cũng có thể chậm. Dưới 1 giây thì tiện ích không phát và báo not-sent, dấu được gỡ.
        return reply with { TtlMs = Millis(call.NotAfter - clock.GetUtcNow().UtcDateTime) };
    }

    private async Task<ZaloPersonalActiveCallReply> DecideGrantAsync(Guid deviceId, Guid channelId, string kind, Guid nonce, Guid? itemId,
        ZaloPersonalActiveCallStateModel state, DateTime now, CancellationToken ct)
    {
        // 0. Bàn giao: mọi thiết bị chưa thu hồi phải đã bàn giao, và đã qua LegacyQuietUntil.
        var (mainId, activeIds) = await ActiveDevicesAsync(channelId, ct);
        var handed = await db.ZaloPersonalHandoffs.AsNoTracking().Where(x => activeIds.Contains(x.DeviceId))
            .Select(x => x.DeviceId).ToListAsync(ct);
        if (activeIds.Any(id => !handed.Contains(id))) return Conflict("cho-ban-giao", retryAfterMs: Millis(HandoffRetry));
        if (state.LegacyQuietUntil is { } quiet && now < quiet) return Conflict("cho-ban-giao", retryAfterMs: Millis(quiet - now));
        // 1. Chỉ thiết bị chưa thu hồi mới nhất.
        if (mainId != deviceId) return Conflict("khong-phai-may-chinh");
        // 2. Dừng an toàn.
        if (state.HaltReason is not null) return Conflict("dung-an-toan", state, withHalt: true);
        // 3. Lượt đang mở (chưa có kết quả).
        var open = await db.ZaloPersonalActiveCalls.Where(x => x.SocialChannelId == channelId && x.Outcome == null)
            .OrderByDescending(x => x.GrantedAt).FirstOrDefaultAsync(ct);
        if (open is not null)
        {
            var openUntil = OpenUntil(open);
            if (now < openUntil) return Conflict("dang-co-luot", retryAfterMs: Millis(openUntil - now));
            await ExpireAsync(open, state, now, ct);
            if (state.HaltReason is not null) return Conflict("dung-an-toan", state, withHalt: true);
        }
        // Đang hoặc vừa gửi tin thì mọi việc khác chờ; không đặt dừng.
        if (await ZaloPersonalSendGate.OtherCallsWaitAsync(db, channelId, now, ct) is { } sending)
            return Conflict("qua-som", state, Millis(sending));
        // 4. Khoảng cách tới lời gọi gần nhất. Cùng máy: 15 s kể từ lúc cấp lượt trước, nhưng không sớm hơn NotAfter + SLACK.
        //    Khác máy: 120 s kể từ NotAfter + SLACK. Riêng hai lời gọi kết bạn liền nhau trên cùng máy, khi lượt trước đã có
        //    kết quả, chỉ cần cách lần cùng loại gần nhất 5 s.
        var friend = FriendCalls.IsFriend(kind);
        var latest = await db.ZaloPersonalActiveCalls.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .OrderByDescending(x => x.GrantedAt).Select(x => new { x.DeviceId, x.GrantedAt, x.NotAfter, x.Kind, x.ResultAt }).FirstOrDefaultAsync(ct);
        if (friend && latest is { ResultAt: not null } && FriendCalls.IsFriend(latest.Kind) && latest.DeviceId == deviceId)
        {
            var sameKind = await db.ZaloPersonalActiveCalls.AsNoTracking().Where(x => x.SocialChannelId == channelId && x.Kind == kind)
                .OrderByDescending(x => x.GrantedAt).Select(x => (DateTime?)x.GrantedAt).FirstOrDefaultAsync(ct);
            if (sameKind + FriendSpacing is { } next && now < next) return Conflict("qua-som", retryAfterMs: Millis(next - now));
        }
        else if (latest is not null)
        {
            var settled = latest.NotAfter + Slack;
            var spaced = latest.GrantedAt + SameDeviceSpacing;
            var next = latest.DeviceId == deviceId ? (spaced > settled ? spaced : settled) : settled + OtherDeviceGap;
            if (now < next) return Conflict("qua-som", retryAfterMs: Millis(next - now));
        }
        // 5. Giờ: lượt mới có thể phát sớm nhất tại now, đếm bảo thủ mọi lời gọi còn có thể nằm trong 1 giờ gần nhất.
        var hourFloor = now - TimeSpan.FromHours(1) - Slack;
        var inHour = await db.ZaloPersonalActiveCalls.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.NotAfter >= hourFloor)
            .OrderByDescending(x => x.NotAfter).Select(x => x.NotAfter).Take(HourLimit).ToListAsync(ct);
        if (inHour.Count >= HourLimit)
        {
            var sixtieth = inHour[HourLimit - 1] + Slack;
            return Conflict("het-han-gio", retryAfterMs: Millis(sixtieth + TimeSpan.FromHours(1) - now + TimeSpan.FromMilliseconds(1)));
        }
        // 6. Ngày (giờ Việt Nam): không cấp vắt qua nửa đêm, và tối đa 200 lời gọi mỗi ngày.
        var nextMidnight = NextVietnamMidnightAfter(now);
        var afterMidnight = Millis(nextMidnight + TimeSpan.FromSeconds(1) - now);
        if (now + Ttl + Slack > nextMidnight) return Conflict("qua-som", retryAfterMs: afterMidnight);
        var dayFloor = VietnamMidnightOnOrBefore(now) - Slack;
        var inDay = await db.ZaloPersonalActiveCalls.AsNoTracking()
            .CountAsync(x => x.SocialChannelId == channelId && x.NotAfter >= dayFloor, ct);
        if (inDay >= DayLimit) return Conflict("het-han-ngay", retryAfterMs: afterMidnight);
        if (KindPerDay(kind) is { } kindLimit && await db.ZaloPersonalActiveCalls.AsNoTracking()
                .CountAsync(x => x.SocialChannelId == channelId && x.Kind == kind && x.NotAfter >= dayFloor, ct)
            >= kindLimit)
            return Conflict("het-han-ngay", retryAfterMs: afterMidnight);
        // Kết bạn: trần riêng theo loại, và chỉ trong 8:00–20:00 giờ Việt Nam (giấy phép phải hết hạn trước 20:00).
        if (friend)
        {
            var ofKind = await db.ZaloPersonalActiveCalls.AsNoTracking()
                .CountAsync(x => x.SocialChannelId == channelId && x.Kind == kind && x.NotAfter >= dayFloor, ct);
            if (ofKind >= (kind == FriendCalls.Request ? FriendCalls.RequestsPerDay : FriendCalls.LookupsPerDay))
                return Conflict("het-han-ngay", retryAfterMs: Millis(nextMidnight + FriendOpens - now));
            var today = VietnamMidnightOnOrBefore(now);
            if (now < today + FriendOpens) return Conflict("ngoai-gio", retryAfterMs: Millis(today + FriendOpens - now));
            if (now + Ttl > today + FriendCloses) return Conflict("ngoai-gio", retryAfterMs: Millis(nextMidnight + FriendOpens - now));
        }
        // 7. Nonce đã dùng.
        if (await db.ZaloPersonalActiveCalls.AsNoTracking().AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct))
            return Conflict("da-dung");
        FriendCallPayload? payload = null;
        if (friend)
        {
            // Từ chối ở đây vẫn được lưu: dòng không còn hợp lệ bị huỷ để không xin lại mãi.
            if (friendCalls is null) return Conflict("tam-dung");
            var decision = await friendCalls.ReserveAsync(channelId, itemId!.Value, kind, nonce, now, ct);
            if (decision.Refusal is { } refusal) return Conflict(refusal);
            payload = decision.Payload;
        }
        // 8. Ghi giấy phép, dọn dòng cũ hơn 48 giờ.
        db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channelId, DeviceId = deviceId, Nonce = nonce, Kind = kind, ItemId = itemId,
            GrantedAt = now, NotAfter = now + Ttl
        });
        var cutoff = now - TimeSpan.FromHours(48);
        await db.ZaloPersonalActiveCalls.Where(x => x.SocialChannelId == channelId && x.GrantedAt < cutoff).ExecuteDeleteAsync(ct);
        return new ZaloPersonalActiveCallReply(ZaloPersonalActiveCallStatus.Ok, TtlMs: Millis(Ttl), Friend: payload);
    }

    public async Task<ZaloPersonalActiveCallReply> ReportActiveCallResultAsync(Guid deviceId, string zaloUserId, Guid nonce,
        string outcome, int? errorCode, CancellationToken ct, string? friendResult = null, string? peerId = null)
    {
        if (outcome is not ("not-sent" or "done" or "zalo-error" or "unknown")) throw new ArgumentOutOfRangeException(nameof(outcome));
        if (await LockDeviceAsync(deviceId, zaloUserId, ct) is not { } locked) return Unauthorized;
        await using var tx = locked.Tx;
        var channelId = locked.Identity.ChannelId;
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        var call = await db.ZaloPersonalActiveCalls.SingleOrDefaultAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct);
        ZaloPersonalActiveCallReply reply;
        if (call is null || call.DeviceId != deviceId)
            reply = new(ZaloPersonalActiveCallStatus.NotFound, HaltReason: state.HaltReason, HaltSeq: state.HaltSeq);
        else if (!FriendCalls.ValidResult(call.Kind, outcome, friendResult, peerId))
            reply = new(ZaloPersonalActiveCallStatus.Invalid);
        else if (call.Outcome is not null)
            reply = call.Outcome == outcome ? OkWithHalt(state) : Conflict("da-co-ket-qua", state, withHalt: true);
        else
        {
            call.ErrorCode = errorCode;
            await SettleAsync(call, outcome, friendResult, peerId, now, ct);
            // Kết quả lỗi luôn đặt lần dừng mới (đổi lý do, tăng HaltSeq) để người dùng thấy lỗi mới nhất khi gỡ.
            if (IsQuiet(call.Kind)) { /* lỗi chỉ ghi vào sổ */ }
            else if (outcome == "zalo-error")
            {
                var reason = errorCode is { } code ? $"loi-zalo-{code}" : "loi-zalo";
                await HaltAsync(state, reason, now, keepExisting: false, ct);
                // Zalo trả lỗi cho việc khác thì gửi tin cũng tạm dừng; dừng vì lý do khác không đụng tới gửi tin.
                await ZaloPersonalSendGate.PauseAsync(db, channelId, reason, now, ct);
            }
            else if (outcome == "unknown")
                await HaltAsync(state, "khong-ro-ket-qua", now, keepExisting: false, ct);
            reply = OkWithHalt(state);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return reply;
    }

    public async Task<ZaloPersonalActiveCallReply> HandoffAsync(Guid deviceId, string zaloUserId, bool hadLegacy, string? haltReason, CancellationToken ct)
    {
        if (haltReason is not null && !ZaloPersonalHaltReasons.IsValidMigrationReason(haltReason)) throw new ArgumentOutOfRangeException(nameof(haltReason));
        if (await LockDeviceAsync(deviceId, zaloUserId, ct) is not { } locked) return Unauthorized;
        await using var tx = locked.Tx;
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await GetOrCreateStateAsync(locked.Identity.ChannelId, now, ct);
        // Idempotent: thiết bị đã bàn giao thì không đổi gì, kể cả khi body khác.
        if (!await db.ZaloPersonalHandoffs.AsNoTracking().AnyAsync(x => x.DeviceId == deviceId, ct))
        {
            db.ZaloPersonalHandoffs.Add(new ZaloPersonalHandoffModel
            { DeviceId = deviceId, HadLegacy = hadLegacy, HaltReason = haltReason, CompletedAt = now });
            if (haltReason is not null) await HaltAsync(state, haltReason, now, keepExisting: true, ct);
            if (hadLegacy) ExtendLegacyQuiet(state, now);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OkWithHalt(state);
    }

    public async Task<ZaloPersonalActiveCallReply> ClearHaltAsync(Guid deviceId, string zaloUserId, int haltSeq, CancellationToken ct)
    {
        if (await LockDeviceAsync(deviceId, zaloUserId, ct) is not { } locked) return Unauthorized;
        await using var tx = locked.Tx;
        var channelId = locked.Identity.ChannelId;
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        ZaloPersonalActiveCallReply reply;
        var (mainId, _) = await ActiveDevicesAsync(channelId, ct);
        if (mainId != deviceId) reply = Conflict("khong-phai-may-chinh", state, withHalt: true);
        else if (state.HaltReason is null) reply = Conflict("khong-dung", state, withHalt: true);
        else if (state.HaltSeq != haltSeq) reply = Conflict("dung-moi", state, withHalt: true);
        else
        {
            var open = await db.ZaloPersonalActiveCalls.Where(x => x.SocialChannelId == channelId && x.Outcome == null)
                .OrderByDescending(x => x.GrantedAt).FirstOrDefaultAsync(ct);
            if (open is not null && now < OpenUntil(open))
                reply = Conflict("dang-co-luot", state, Millis(OpenUntil(open) - now), withHalt: true);
            else
            {
                if (open is not null) await SettleAsync(open, "user-cleared", null, null, now, ct);
                state.HaltReason = null;
                state.UpdatedAt = now;
                reply = OkWithHalt(state);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return reply;
    }

    public async Task<ZaloPersonalActiveCallState?> GetActiveCallStateAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        if (await LockDeviceAsync(deviceId, zaloUserId, ct) is not { } locked) return null;
        await using var tx = locked.Tx;
        var channelId = locked.Identity.ChannelId;
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await GetOrCreateStateAsync(channelId, now, ct);
        // Người cuối của lượt không còn ai để xin phép tiếp, nên lời gọi kết bạn đã quá hạn phải được chốt ngay ở đây.
        if (state.HaltReason is null)
        {
            var lost = await db.ZaloPersonalActiveCalls.Where(x => x.SocialChannelId == channelId && x.Outcome == null && x.ItemId != null)
                .OrderByDescending(x => x.GrantedAt).FirstOrDefaultAsync(ct);
            if (lost is not null && now >= OpenUntil(lost)) await ExpireAsync(lost, state, now, ct);
        }
        DateTime? effective = null;
        if (state.HaltReason is not null)
        {
            effective = state.HaltAt ?? now;
            var open = await db.ZaloPersonalActiveCalls.AsNoTracking().Where(x => x.SocialChannelId == channelId && x.Outcome == null)
                .OrderByDescending(x => x.GrantedAt).Select(x => (DateTime?)x.NotAfter).FirstOrDefaultAsync(ct);
            if (open is { } notAfter && notAfter + Slack > effective) effective = notAfter + Slack;
        }
        var nextFriend = friendCalls is null ? null : await friendCalls.NextAsync(channelId, ct);
        var handoffDone = await db.ZaloPersonalHandoffs.AsNoTracking().AnyAsync(x => x.DeviceId == deviceId, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ZaloPersonalActiveCallState(channelId, deviceId, state.HaltReason, state.HaltSeq, effective, handoffDone, state.LegacyQuietUntil, nextFriend);
    }
}
