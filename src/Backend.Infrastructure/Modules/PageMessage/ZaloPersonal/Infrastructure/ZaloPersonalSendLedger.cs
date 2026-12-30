using Backend.Data;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Giãn cách giữa hai lần nhận lượt của một tài khoản: cùng hội thoại, hoặc đổi sang khách khác.</summary>
internal readonly record struct ZaloPersonalSendGaps(TimeSpan SameChat, TimeSpan OtherChat)
{
    public TimeSpan Between(Guid? previous, Guid next) => previous == next ? SameChat : OtherChat;
}

/// <summary>
/// Chốt hạn và kết quả của lượt gửi, ghi tin vào hội thoại, khớp bản tin thấy lại. Mọi thao tác chạy trong giao dịch đã khoá hàng
/// kênh của người gọi; trước khi ghi tin hay hội thoại thì khoá thêm hàng hội thoại, cùng thứ tự với đường nhận tin.
/// </summary>
public sealed class ZaloPersonalSendLedger(AppDbContext db, TimeProvider clock, IZaloPersonalSendProtector protector)
{
    /// <summary>Máy được coi là sẵn sàng trong khoảng này kể từ lúc lần hỏi gần nhất bắt đầu.</summary>
    internal static readonly TimeSpan ReadyFor = TimeSpan.FromSeconds(40);
    internal static readonly TimeSpan ContentKeptFor = TimeSpan.FromHours(24);
    internal static readonly TimeSpan ReportWithin = TimeSpan.FromSeconds(45);
    /// <summary>Lượt ảnh còn phải tải ảnh về và tải lên Zalo trước khi gọi gửi.</summary>
    internal static readonly TimeSpan ImageReportWithin = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan WaitAtMost = TimeSpan.FromMinutes(5);
    private static readonly ZaloPersonalSendStatus[] ClaimedOnce =
        [ZaloPersonalSendStatus.Claimed, ZaloPersonalSendStatus.Sent, ZaloPersonalSendStatus.NotSent, ZaloPersonalSendStatus.Unknown];
    private const int TurnLimitMs = 30_000;
    private const int UnknownsBeforePause = 3;
    /// <summary>Giờ Zalo ghi trên bản tin thấy lại được lệch thế này quanh lúc nhận lượt.</summary>
    private static readonly TimeSpan MatchBefore = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MatchAfter = TimeSpan.FromSeconds(60);
    /// <summary>Mã của dòng tin tạm khi nhân viên xác nhận khách đã nhận mà chưa thấy tin thật.</summary>
    private const string TemporaryPrefix = "crm-";

    /// <summary>Chốt các hạn đã qua và lưu ngay. <c>true</c>: hàng chờ đã đổi.</summary>
    internal async Task<bool> SettleAsync(Guid channelId, ZaloPersonalSendGaps gaps, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var changed = false;
        var active = await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId
            && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed)).ToListAsync(ct);

        var overdue = active.Where(x => x.Status == ZaloPersonalSendStatus.Claimed && now - x.ClaimedAt > (IsImage(x) ? ImageReportWithin : ReportWithin)).ToList();
        foreach (var attempt in overdue)
        {
            MarkUnknown(attempt, now);
            changed = true;
        }
        foreach (var attempt in active.Where(x => x.Status == ZaloPersonalSendStatus.Waiting && now - x.CreatedAt > WaitAtMost))
        {
            MarkNotSent(attempt, ZaloPersonalSendReasons.QuaLau, now);
            changed = true;
        }
        var turnExpired = await CountTurnAsync(channelId, active, gaps, now, ct);
        changed |= await DropContentAsync(channelId, now, ct);
        // Lưu trước khi người gọi làm việc của mình: gộp một lần lưu thì EF có thể ghi lượt mới trước lượt cũ và vỡ chỉ mục duy nhất.
        await db.SaveChangesAsync(ct);
        if (turnExpired) await ZaloPersonalSendGate.CancelWaitingAsync(db, channelId, ZaloPersonalSendReasons.KhongMayNhan, now, ct);
        // Khớp với bản tin đã lưu trước, rồi mới đếm "Chưa rõ".
        foreach (var attempt in overdue) await LeftClaimedAsync(attempt, ct);
        return changed || turnExpired;
    }

    /// <summary>Áp một bằng chứng tới lượt theo bảng "bằng chứng tới sau", và lưu.</summary>
    /// <param name="photo">Lượt ảnh đã gửi: AttachmentsJson của dòng tin.</param>
    internal Task ApplyAsync(ZaloPersonalSendAttemptModel attempt, ZaloPersonalSendEvidence evidence, string? zaloMessageId, string? reason,
        CancellationToken ct, string? photo = null)
        => ApplyAsync(attempt, evidence, zaloMessageId, reason, ZaloPersonalSendMatch.ZaloMessageId, photo, ct);

    private async Task ApplyAsync(ZaloPersonalSendAttemptModel attempt, ZaloPersonalSendEvidence evidence, string? zaloMessageId,
        string? reason, ZaloPersonalSendMatch matchedBy, string? photo, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var held = attempt.Status == ZaloPersonalSendStatus.Claimed;
        var before = (attempt.Status, attempt.ZaloMessageId);
        var verdict = ZaloPersonalSendRules.Decide(attempt.Status, attempt.Resolution, attempt.ClaimedAt is not null, evidence);

        if (verdict.Audit && attempt.Reason != ZaloPersonalSendReasons.TraiXacNhan)
        {
            db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
            {
                Id = Guid.NewGuid(), At = now, Action = ZaloPersonalAuditActions.GuiTinTraiXacNhan,
                ActorUserId = attempt.ResolvedByUserId ?? attempt.StaffUserId, TargetUserId = attempt.StaffUserId,
                SocialChannelId = attempt.SocialChannelId, DeviceId = attempt.DeviceId,
            });
            attempt.Reason = ZaloPersonalSendReasons.TraiXacNhan;
        }
        if (verdict.Changed && verdict.Status == ZaloPersonalSendStatus.NotSent)
            MarkNotSent(attempt, reason ?? ZaloPersonalSendReasons.ChuaGoi, now);
        else if (verdict.Changed && verdict.Status == ZaloPersonalSendStatus.Unknown)
            MarkUnknown(attempt, now);

        if (evidence == ZaloPersonalSendEvidence.ZaloMessage)
        {
            var byId = matchedBy == ZaloPersonalSendMatch.ZaloMessageId;
            if (attempt.ZaloMessageId == zaloMessageId)
            {
                if (byId) attempt.MatchedBy = matchedBy;
            }
            // Lượt đã có mã từ báo cáo thì giữ mã đầu. Mã của báo cáo thì thắng mã khớp theo nội dung, kể cả khi bảng nói giữ nguyên.
            else if (attempt.MatchedBy != ZaloPersonalSendMatch.ZaloMessageId
                     && (verdict.AttachMessage || byId && attempt.MatchedBy == ZaloPersonalSendMatch.Content))
            {
                await AttachAsync(attempt, zaloMessageId!, matchedBy, photo, now, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        if (held && attempt.Status != ZaloPersonalSendStatus.Claimed) await LeftClaimedAsync(attempt, ct);
        // Lượt vừa đổi: có thể nhả một bản tin, hoặc thôi giữ chỗ cho bản tin của lượt khác.
        // Khớp theo nội dung thì đang ở trong chính RematchAsync.
        else if (matchedBy != ZaloPersonalSendMatch.Content && (attempt.Status, attempt.ZaloMessageId) != before)
            await RematchAsync(attempt.PageConversationId, ct);
    }

    /// <summary>"Khách đã nhận": tính là "Đã gửi" và ghi một dòng tin tạm cho tới khi thấy lại tin thật.</summary>
    internal async Task ConfirmAsync(ZaloPersonalSendAttemptModel attempt, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await LockConversationAsync(attempt.PageConversationId, ct);
        attempt.Status = ZaloPersonalSendStatus.Sent;
        attempt.Resolution = ZaloPersonalSendResolution.ConfirmedByStaff;
        attempt.Reason = null;
        attempt.IsOpen = false;
        attempt.SettledAt = now;
        // Giữ nội dung: còn cần để nhận ra bản tin thật.
        var row = protector.Unprotect(attempt.EncryptedText) is { } text
            ? await InsertMessageAsync(attempt, TemporaryId(attempt), TemporaryText(attempt, text), null, now, ct) : null;
        attempt.MessageId = row?.Id;
        await db.SaveChangesAsync(ct);
        if (!attempt.IsCampaign) await AssignIfFreeAsync(attempt, now, ct);
        if (row is not null) await MarkRepliedAsync(attempt, row, now, ct);
        // Ảnh chỉ được khớp theo nội dung sau khi có người xác nhận: tin thật có thể đã vào CRM từ trước.
        if (IsImage(attempt)) await RematchAsync(attempt.PageConversationId, ct);
    }

    /// <summary>Gắn các lượt của hội thoại với bản tin đã lưu mà chưa thuộc lượt nào.</summary>
    internal async Task RematchAsync(Guid conversationId, CancellationToken ct)
    {
        await LockConversationAsync(conversationId, ct);
        // Đã có mã tin nhưng chưa có dòng, hoặc còn đứng tạm.
        var unlinked = await db.ZaloPersonalSendAttempts
            .Where(x => x.PageConversationId == conversationId && x.ZaloMessageId != null && (x.MessageId == null
                || db.PageMessages.Any(m => m.Id == x.MessageId && m.ExternalMessageId.StartsWith(TemporaryPrefix))))
            .ToListAsync(ct);
        foreach (var attempt in unlinked)
        {
            if (await FindMessageAsync(attempt.SocialChannelId, attempt.ZaloMessageId!, ct) is { IsFromPage: true } row
                && row.PageConversationId == conversationId)
                await AttachAsync(attempt, attempt.ZaloMessageId!, attempt.MatchedBy, null, clock.GetUtcNow().UtcDateTime, ct);
        }

        if (await db.ZaloPersonalSendAttempts.AnyAsync(x => x.PageConversationId == conversationId
                && x.Status == ZaloPersonalSendStatus.Claimed, ct)) return;
        var candidates = await db.ZaloPersonalSendAttempts
            .Where(x => x.PageConversationId == conversationId && x.EncryptedText != null && x.ClaimedAt != null && x.ZaloMessageId == null
                && (x.Status == ZaloPersonalSendStatus.Unknown && x.Kind != ZaloPersonalSendAttemptModel.ImageKind
                    || x.Status == ZaloPersonalSendStatus.Sent && x.Resolution == ZaloPersonalSendResolution.ConfirmedByStaff
                    // Lượt chiến dịch không tự gửi lại, nên "Chưa gửi" vẫn chờ bằng chứng tới muộn.
                    || x.IsCampaign && x.Status == ZaloPersonalSendStatus.NotSent))
            .ToListAsync(ct);
        // Lượt tay trước, lượt chiến dịch "Chưa gửi" sau cùng.
        foreach (var attempt in candidates
                     .OrderBy(x => !x.IsCampaign ? 0 : x.Status == ZaloPersonalSendStatus.NotSent ? 2 : 1).ThenBy(x => x.ClaimedAt).ToList())
        {
            if (protector.Unprotect(attempt.EncryptedText) is not { } text) continue;
            var (from, to) = MatchWindow(attempt);
            var channelId = attempt.SocialChannelId;
            var free = await db.PageMessages.AsNoTracking()
                .Where(m => m.PageConversationId == conversationId && !m.IsDeleted && m.IsFromPage && m.SentAt >= from && m.SentAt <= to
                    && !m.ExternalMessageId.StartsWith(TemporaryPrefix)
                    && !db.ZaloPersonalSendAttempts.Any(o => o.SocialChannelId == channelId
                        && (o.MessageId == m.Id || o.ZaloMessageId == m.ExternalMessageId)))
                .OrderBy(m => m.SentAt).ThenBy(m => m.CreatedAt).ToListAsync(ct);
            // Lượt chiến dịch tránh bản tin lượt tay đang giữ chỗ; lượt tay chỉ có chữ tránh bản tin của lượt ảnh chiến dịch.
            var rivals = attempt.IsCampaign ? await ManualHoldersAsync(conversationId, ct)
                : IsImage(attempt) ? [] : await CampaignPhotosAsync(conversationId, ct);
            var match = free.FirstOrDefault(m => ZaloPersonalSendRules.IsZaloMessageId(m.ExternalMessageId)
                && SameContent(attempt, text, m.Text, m.AttachmentsJson)
                // Lượt tay chỉ có chữ không giữ chỗ bản tin ảnh trước lượt ảnh chiến dịch.
                && !rivals.Any(r => !(attempt.IsCampaign && IsImage(attempt) && !IsImage(r.Attempt) && HasImage(m.AttachmentsJson))
                    && Fits(r.Attempt, r.Text, m)));
            if (match is null) continue;
            await ApplyAsync(attempt, ZaloPersonalSendEvidence.ZaloMessage, match.ExternalMessageId, null, ZaloPersonalSendMatch.Content, null, ct);
        }
    }

    /// <summary>Lượt tay máy đã nhận, chưa có mã tin, kết quả còn để ngỏ: bản tin khớp nó chưa được coi là của chiến dịch.</summary>
    private async Task<List<(ZaloPersonalSendAttemptModel Attempt, string Text)>> ManualHoldersAsync(Guid conversationId, CancellationToken ct)
        => Readable(await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.PageConversationId == conversationId && !x.IsCampaign && x.ClaimedAt != null && x.ZaloMessageId == null
                && x.EncryptedText != null
                && (x.Status == ZaloPersonalSendStatus.Claimed || x.Status == ZaloPersonalSendStatus.Unknown
                    || x.Status == ZaloPersonalSendStatus.Sent && x.Resolution == ZaloPersonalSendResolution.ConfirmedByStaff))
            .ToListAsync(ct));

    private async Task<List<(ZaloPersonalSendAttemptModel Attempt, string Text)>> CampaignPhotosAsync(Guid conversationId, CancellationToken ct)
        => Readable(await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.PageConversationId == conversationId && x.IsCampaign && x.Kind == ZaloPersonalSendAttemptModel.ImageKind
                && x.ClaimedAt != null && x.ZaloMessageId == null && x.EncryptedText != null)
            .ToListAsync(ct));

    private List<(ZaloPersonalSendAttemptModel Attempt, string Text)> Readable(List<ZaloPersonalSendAttemptModel> attempts)
    {
        var readable = new List<(ZaloPersonalSendAttemptModel, string)>();
        foreach (var attempt in attempts)
            if (protector.Unprotect(attempt.EncryptedText) is { } text) readable.Add((attempt, text));
        return readable;
    }

    /// <summary>
    /// Bản tin tiện ích thấy lại là của chiến dịch thì đường nhận tin không đánh dấu "Đã trả lời". Lượt đang giữ đúng mã tin quyết
    /// định trước; chưa ai giữ mã thì chỉ cần một lượt chiến dịch khớp nội dung: sổ sẽ đánh dấu sau nếu hoá ra là tin gõ tay.
    /// </summary>
    internal async Task<bool> IsCampaignEchoAsync(Guid conversationId, string externalMessageId, string? text, string? attachmentsJson,
        DateTime sentAt, CancellationToken ct)
    {
        var owner = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.PageConversationId == conversationId && x.ZaloMessageId == externalMessageId)
            .Select(x => (bool?)x.IsCampaign).FirstOrDefaultAsync(ct);
        if (owner is { } campaign) return campaign;
        var open = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.PageConversationId == conversationId && x.IsCampaign && x.ClaimedAt != null && x.ZaloMessageId == null
                && x.EncryptedText != null)
            .ToListAsync(ct);
        return Readable(open).Any(x => InWindow(x.Attempt, sentAt) && SameContent(x.Attempt, x.Text, text, attachmentsJson));
    }

    private static (DateTime From, DateTime To) MatchWindow(ZaloPersonalSendAttemptModel attempt)
        => (attempt.ClaimedAt!.Value - MatchBefore,
            attempt.ClaimedAt!.Value + MatchAfter + (IsImage(attempt) ? ImageReportWithin : TimeSpan.Zero));

    private static bool InWindow(ZaloPersonalSendAttemptModel attempt, DateTime sentAt)
    {
        var (from, to) = MatchWindow(attempt);
        return sentAt >= from && sentAt <= to;
    }

    private static bool Fits(ZaloPersonalSendAttemptModel attempt, string text, PageMessageModel message)
        => InWindow(attempt, message.SentAt ?? message.CreatedAt) && SameContent(attempt, text, message.Text, message.AttachmentsJson);

    /// <summary>Lượt ảnh cần bản tin có ảnh và đúng chữ kèm; lượt chữ của chiến dịch không bao giờ nhận bản tin có ảnh.</summary>
    private static bool SameContent(ZaloPersonalSendAttemptModel attempt, string text, string? messageText, string? attachmentsJson)
    {
        if (IsImage(attempt))
            return HasImage(attachmentsJson)
                && (text.Length == 0 ? string.IsNullOrWhiteSpace(messageText) : ZaloPersonalSendRules.SameText(text, messageText));
        return !(attempt.IsCampaign && HasImage(attachmentsJson)) && ZaloPersonalSendRules.SameText(text, messageText);
    }

    private static bool HasImage(string? attachmentsJson)
        => attachmentsJson?.Contains("\"type\":\"image\"", StringComparison.Ordinal) == true;

    /// <summary>Lượt vừa rời "đã nhận": khớp lại bản tin đã lưu, rồi mới đếm "Chưa rõ" liên tiếp.</summary>
    private async Task LeftClaimedAsync(ZaloPersonalSendAttemptModel attempt, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await RematchAsync(attempt.PageConversationId, ct);
        var state = await db.ZaloPersonalSendStates.SingleOrDefaultAsync(x => x.SocialChannelId == attempt.SocialChannelId, ct);
        if (state is null) return;
        state.UnknownStreak = attempt.Status == ZaloPersonalSendStatus.Unknown ? state.UnknownStreak + 1 : 0;
        // Ảnh tới Zalo rất lâu sau lúc nhận lượt: giãn cách với khách sau tính từ lúc xong.
        if (IsImage(attempt)) state.LastClaimAt = attempt.SettledAt;
        await db.SaveChangesAsync(ct);
        if (state.UnknownStreak >= UnknownsBeforePause)
            await ZaloPersonalSendGate.PauseAsync(db, attempt.SocialChannelId, "ba-lan-chua-ro", clock.GetUtcNow().UtcDateTime, ct);
    }

    /// <summary>Chốt lượt là "Đã gửi" với mã tin Zalo, và trỏ nó vào đúng một dòng tin.</summary>
    private async Task AttachAsync(ZaloPersonalSendAttemptModel attempt, string zaloMessageId, ZaloPersonalSendMatch matchedBy,
        string? photo, DateTime now, CancellationToken ct)
    {
        await LockConversationAsync(attempt.PageConversationId, ct);
        var becameSent = attempt.Status != ZaloPersonalSendStatus.Sent;
        var previous = attempt.MessageId is { } previousId
            ? await db.PageMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == previousId, ct) : null;
        var temporary = previous?.ExternalMessageId == TemporaryId(attempt) ? previous : null;

        var row = await FindMessageAsync(attempt.SocialChannelId, zaloMessageId, ct);
        // Nội dung không còn đọc được thì không tự dựng dòng tin; dòng tạm còn đó thì lấy chữ của nó.
        // Lượt ảnh thì cần địa chỉ ảnh: dòng chỉ có chữ sẽ chặn bản tin thấy lại mang ảnh thật (cùng mã).
        if (row is null && IsImage(attempt))
        {
            if (photo is not null)
                row = await InsertMessageAsync(attempt, zaloMessageId, protector.Unprotect(attempt.EncryptedText), photo, now, ct);
        }
        else if (row is null && (protector.Unprotect(attempt.EncryptedText) ?? temporary?.Text) is { } text)
            row = await InsertMessageAsync(attempt, zaloMessageId, text, null, now, ct);
        // Đổi sang mã chưa thấy tin, nội dung đã xoá: giữ tin đã tới khách bằng dòng tạm mang chữ của tin vừa gỡ.
        else if (row is null && temporary is null && previous?.Text is { } matched)
            temporary = await InsertMessageAsync(attempt, TemporaryId(attempt), matched, null, now, ct);
        if (row is not null && (row.PageConversationId != attempt.PageConversationId || !row.IsFromPage
                || !await ReleaseAsync(row, attempt.Id, ct)))
            row = null;

        attempt.Status = ZaloPersonalSendStatus.Sent;
        attempt.IsOpen = false;
        if (becameSent)
        {
            attempt.Reason = null;
            attempt.SettledAt = now;
        }
        attempt.ZaloMessageId = zaloMessageId;
        attempt.MatchedBy = matchedBy;
        attempt.EncryptedText = null;
        attempt.MessageId = row?.Id ?? temporary?.Id;
        await db.SaveChangesAsync(ct);
        // Đường nhận tin cũng tới đây, ngoài khung chung của kho gửi tin.
        if (IsImage(attempt)) await ZaloPersonalSendGate.DropImagesAsync(db, attempt.SocialChannelId, ct);

        var replaced = row is not null && temporary is not null;
        if (replaced) await db.PageMessages.Where(x => x.Id == temporary!.Id).ExecuteDeleteAsync(ct);
        // Tin chiến dịch không nhận phụ trách thay ai.
        if (becameSent && !attempt.IsCampaign) await AssignIfFreeAsync(attempt, now, ct);
        if ((row ?? temporary) is { } shown) await MarkRepliedAsync(attempt, shown, now, ct);
        if (replaced) await RecountAsync(attempt.PageConversationId, now, ct);
    }

    /// <summary>
    /// Lấy dòng tin khỏi lượt khác đang giữ nó nhờ khớp nội dung. <c>false</c>: lượt kia giữ nó chắc chắn hơn, không được lấy.
    /// </summary>
    private async Task<bool> ReleaseAsync(PageMessageModel row, Guid attemptId, CancellationToken ct)
    {
        var owner = await db.ZaloPersonalSendAttempts.SingleOrDefaultAsync(x => x.MessageId == row.Id && x.Id != attemptId, ct);
        if (owner is null) return true;
        if (owner.MatchedBy != ZaloPersonalSendMatch.Content) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        owner.MessageId = null;
        owner.ZaloMessageId = null;
        owner.MatchedBy = ZaloPersonalSendMatch.None;
        if (owner.Resolution == ZaloPersonalSendResolution.ConfirmedByStaff)
        {
            var text = protector.Unprotect(owner.EncryptedText) ?? row.Text ?? string.Empty;
            owner.MessageId = (await InsertMessageAsync(owner, TemporaryId(owner), TemporaryText(owner, text), null, now, ct)).Id;
        }
        else
        {
            owner.Status = ZaloPersonalSendStatus.Unknown;
            owner.Reason = ZaloPersonalSendReasons.KhongRo;
            owner.IsOpen = false;
            owner.SettledAt = now;
        }
        // Gỡ và lưu trước, rồi người gọi mới gán.
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static bool IsImage(ZaloPersonalSendAttemptModel attempt) => attempt.Kind == ZaloPersonalSendAttemptModel.ImageKind;

    private static string TemporaryText(ZaloPersonalSendAttemptModel attempt, string text)
        => IsImage(attempt) ? $"[Hình ảnh] {text}".TrimEnd() : text;

    private static string TemporaryId(ZaloPersonalSendAttemptModel attempt) => TemporaryPrefix + attempt.Id;

    private Task LockConversationAsync(Guid conversationId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {conversationId} FOR UPDATE", ct);

    private Task<PageMessageModel?> FindMessageAsync(Guid channelId, string externalId, CancellationToken ct)
        => db.PageMessages.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId && x.Platform == SocialPlatform.Zalo
            && x.ExternalMessageId == externalId && !x.IsDeleted, ct);

    /// <summary>Ghi một tin tài khoản đã gửi. Đã có dòng cùng mã (bản tin thấy lại tới trước) thì giữ dòng đó và giờ của nó.</summary>
    private async Task<PageMessageModel> InsertMessageAsync(ZaloPersonalSendAttemptModel attempt, string externalId, string? text,
        string? attachments, DateTime now, CancellationToken ct)
    {
        var owner = await (from p in db.PageConversations.AsNoTracking()
                           join c in db.SocialChannels.AsNoTracking() on p.SocialChannelId equals c.Id
                           where p.Id == attempt.PageConversationId
                           select new { p.ParticipantExternalId, c.ExternalPageId, c.PageName }).SingleAsync(ct);
        var id = Guid.NewGuid();
        text = attachments is not null && string.IsNullOrEmpty(text) ? null : text;
        var sentAt = attempt.ClaimedAt ?? now;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageMessages" ("Id", "PageConversationId", "SocialChannelId", "Platform", "ExternalMessageId", "SenderExternalId", "SenderName", "RecipientExternalId", "Text", "AttachmentsJson", "IsFromPage", "IsEcho", "IsDelivered", "IsRead", "SentAt", "CreatedAt", "IsDeleted")
            VALUES ({id}, {attempt.PageConversationId}, {attempt.SocialChannelId}, {(int)SocialPlatform.Zalo}, {externalId}, {owner.ExternalPageId}, {owner.PageName}, {owner.ParticipantExternalId}, {text}, {attachments}, true, true, false, false, {sentAt}, {now}, false)
            ON CONFLICT DO NOTHING
            """, ct);
        return (await FindMessageAsync(attempt.SocialChannelId, externalId, ct))!;
    }

    /// <summary>Người gửi thành công đầu tiên phụ trách hội thoại chưa có ai, kể cả tên cũ dạng chữ.</summary>
    private Task AssignIfFreeAsync(ZaloPersonalSendAttemptModel attempt, DateTime now, CancellationToken ct)
    {
        // AssignedTo chỉ chứa 200 ký tự; không cắt đôi một cặp surrogate.
        var name = attempt.StaffName;
        if (name.Length > 200) name = name[..(char.IsHighSurrogate(name[199]) ? 199 : 200)];
        return db.PageConversations.Where(x => x.Id == attempt.PageConversationId && x.AssignedUserId == null
                && (x.AssignedTo == null || x.AssignedTo.Trim() == ""))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssignedUserId, (Guid?)attempt.StaffUserId)
                .SetProperty(x => x.AssignedTo, name).SetProperty(x => x.UpdatedAt, now), ct);
    }

    /// <summary>Tin gõ tay là câu trả lời; tin chiến dịch chỉ cập nhật đoạn xem trước và giờ tin cuối.</summary>
    private Task MarkRepliedAsync(ZaloPersonalSendAttemptModel attempt, PageMessageModel row, DateTime now, CancellationToken ct)
    {
        var text = row.Text ?? (row.AttachmentsJson is null ? "Tin nhắn" : "Tệp đính kèm");
        var sentAt = row.SentAt ?? row.CreatedAt;
        return attempt.IsCampaign
            ? ZaloOaConversationReplyState.TouchAsync(db, row.PageConversationId, text, sentAt, now, ct)
            : ZaloOaConversationReplyState.ApplyAsync(db, row.PageConversationId, text, sentAt, now, ct);
    }

    /// <summary>Sau khi bỏ dòng tạm: đếm lại và lấy đoạn xem trước từ tin mới nhất, vì trạng thái "đã trả lời" không lùi hai trường này.</summary>
    private async Task RecountAsync(Guid conversationId, DateTime now, CancellationToken ct)
    {
        var messages = db.PageMessages.AsNoTracking().Where(x => x.PageConversationId == conversationId && !x.IsDeleted);
        var latest = await messages.OrderByDescending(x => x.SentAt ?? x.CreatedAt).ThenByDescending(x => x.CreatedAt).FirstAsync(ct);
        var snippet = latest.Text ?? (latest.AttachmentsJson is null ? "Tin nhắn" : "Tệp đính kèm");
        var count = await messages.CountAsync(ct);
        var lastOwn = await messages.Where(x => x.IsFromPage).MaxAsync(x => x.SentAt, ct);
        await db.PageConversations.Where(x => x.Id == conversationId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Snippet, snippet).SetProperty(x => x.LastMessageAt, latest.SentAt ?? latest.CreatedAt)
            .SetProperty(x => x.LastPageMessageAt, lastOwn).SetProperty(x => x.MessageCount, count).SetProperty(x => x.UpdatedAt, now), ct);
    }

    internal static void MarkNotSent(ZaloPersonalSendAttemptModel attempt, string reason, DateTime now)
    {
        attempt.Status = ZaloPersonalSendStatus.NotSent;
        attempt.Reason = reason;
        attempt.IsOpen = false;
        attempt.SettledAt = now;
    }

    /// <summary>Máy đã nhận mà không có kết quả chắc chắn: hội thoại vẫn khoá cho tới khi có người gỡ.</summary>
    private static void MarkUnknown(ZaloPersonalSendAttemptModel attempt, DateTime now)
    {
        attempt.Status = ZaloPersonalSendStatus.Unknown;
        attempt.Reason = ZaloPersonalSendReasons.KhongRo;
        attempt.SettledAt = now;
    }

    /// <summary>
    /// Giãn cách còn lại trước khi tài khoản được giao lượt của hội thoại <paramref name="next"/>. Chỗ tính duy nhất cho việc
    /// nhận lượt, hỏi chờ và mốc "tới lượt". <paramref name="next"/> null (hàng trống): mức ngắn nhất.
    /// </summary>
    internal async Task<TimeSpan> GapLeftAsync(Guid channelId, DateTime? lastClaimAt, Guid? next, ZaloPersonalSendGaps gaps, DateTime now,
        CancellationToken ct)
    {
        if (lastClaimAt is not { } last || last + (next is null ? gaps.SameChat : gaps.OtherChat) <= now) return TimeSpan.Zero;
        var gap = gaps.SameChat;
        if (next is { } conversation)
        {
            // Lượt nhận lúc LastClaimAt được tạo trước đó không quá WaitAtMost: đi theo chỉ mục (kênh, trạng thái, giờ tạo).
            var createdFrom = last - WaitAtMost - ImageReportWithin - TimeSpan.FromMinutes(1);
            var previous = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .Where(x => x.SocialChannelId == channelId && ClaimedOnce.Contains(x.Status)
                    && x.CreatedAt >= createdFrom
                    && (x.ClaimedAt == last || x.Kind == ZaloPersonalSendAttemptModel.ImageKind && x.SettledAt == last))
                .Select(x => (Guid?)x.PageConversationId).FirstOrDefaultAsync(ct);
            gap = gaps.Between(previous, conversation);
        }
        var left = last + gap - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>Đếm thời gian lượt đầu hàng đã tới lượt mà không máy nào nhận. <c>true</c>: đủ 30 giây.</summary>
    private async Task<bool> CountTurnAsync(Guid channelId, List<ZaloPersonalSendAttemptModel> active, ZaloPersonalSendGaps gaps, DateTime now,
        CancellationToken ct)
    {
        var state = await db.ZaloPersonalSendStates.SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (state is null) return false;
        var head = active.Where(x => x.Status == ZaloPersonalSendStatus.Waiting)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId).FirstOrDefault();
        if (head is null || active.Any(x => x.Status == ZaloPersonalSendStatus.Claimed)
            || await GapLeftAsync(channelId, state.LastClaimAt, head.PageConversationId, gaps, now, ct) > TimeSpan.Zero)
        {
            // Lúc chưa tới lượt không được tính.
            state.TurnCheckedAt = null;
            return false;
        }
        if (state.TurnAttemptId != head.Id)
        {
            state.TurnAttemptId = head.Id;
            state.TurnIdleMs = 0;
        }
        else if (state.TurnCheckedAt is { } checkedAt)
        {
            var readyFrom = now - ReadyFor;
            var busy = await db.ZaloPersonalDevices.AsNoTracking()
                .Where(x => x.SocialChannelId == channelId && x.RevokedAt == null && x.SendPollStartedAt >= readyFrom)
                .Select(x => x.SendPollBusy).ToListAsync(ct);
            if (busy.Count == 0 || busy.Contains(false))
                state.TurnIdleMs += (int)Math.Min((now - checkedAt).TotalMilliseconds, TurnLimitMs);
        }
        state.TurnCheckedAt = now;
        return state.TurnIdleMs >= TurnLimitMs;
    }

    /// <summary>Xoá nội dung quá hạn, và của lượt "Chưa rõ" không còn giải mã được (không còn nút nào để gỡ).</summary>
    private async Task<bool> DropContentAsync(Guid channelId, DateTime now, CancellationToken ct)
    {
        var oldest = now - ContentKeptFor;
        // Lượt "Chưa rõ" vừa đánh dấu ở trên chưa lưu: truy vấn theo IsOpen vẫn trả về đúng thực thể đang theo dõi.
        var rows = await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId
            && (x.IsOpen || x.CreatedAt <= oldest && x.EncryptedText != null)).ToListAsync(ct);
        var changed = false;
        foreach (var attempt in rows.Where(x => x.CreatedAt <= oldest
            || x.Status == ZaloPersonalSendStatus.Unknown && protector.Unprotect(x.EncryptedText) is null))
        {
            attempt.EncryptedText = null;
            attempt.IsOpen = false;
            changed = true;
        }
        return changed;
    }
}
