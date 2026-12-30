using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialChannel;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

internal sealed partial class PageMessageIngestor : IZaloOaPageMessageIngestor
{
    public Task IngestAsync(ZaloOaIncomingMessage dto, CancellationToken ct)
        => IngestCoreAsync(dto, null, ct);

    public Task<bool> IngestPersonalAsync(ZaloOaIncomingMessage dto, Guid deviceId, CancellationToken ct)
        => IngestCoreAsync(dto, deviceId, ct);

    /// <summary>
    /// Tiện ích tự thêm chat ngay khi thấy tin đầu tiên, rồi mới báo CRM, nên lúc chọn luôn đến sau tin đó một chút.
    /// Tin trong khoảng này vẫn là tin mới; tin cũ hơn là lịch sử trang Zalo tải lại.
    /// </summary>
    internal static readonly TimeSpan PersonalNewMessageGrace = TimeSpan.FromMinutes(5);

    private async Task<bool> IngestCoreAsync(ZaloOaIncomingMessage dto, Guid? personalDeviceId, CancellationToken ct)
    {
        var isRecall = personalDeviceId.HasValue && dto.IsRecall;
        if (isRecall) dto = dto with { Text = "Tin nhắn đã được thu hồi", AttachmentsJson = null };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == dto.SocialChannelId
                && x.Platform == SocialPlatform.Zalo
                && (personalDeviceId.HasValue ? x.ChannelType == SocialChannelType.ZaloPersonal : x.ChannelType != SocialChannelType.ZaloPersonal), ct)
            ?? throw new InvalidOperationException("Zalo channel no longer exists.");
        DateTime? selectedAt = null;
        string? chatAvatar = null; // kênh cá nhân: ảnh tiện ích gửi kèm danh sách chat, thường tới trước tin đầu tiên
        if (personalDeviceId is { } deviceId)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channel.Id} FOR UPDATE", ct);
            var activeDevice = await (from d in db.ZaloPersonalDevices
                join c in db.SocialChannels on d.SocialChannelId equals c.Id
                where d.Id == deviceId && d.SocialChannelId == channel.Id && d.RevokedAt == null
                    && c.IsActive && !c.IsDeleted && c.ExternalPageId == dto.OaExternalId
                select d.Id).AnyAsync(ct);
            if (!activeDevice) throw new ZaloPersonalDeviceRevokedException();
            var selectedChat = await ZaloPersonalSendGate.ReceivedChats(db, channel.Id).Where(x => x.ThreadId == dto.ConversationExternalId
                && x.IsGroup == (dto.Kind == ZaloOaIncomingMessageKind.GmfGroup))
                .Select(x => new { x.SelectedAt, x.Name, x.AvatarUrl }).SingleOrDefaultAsync(ct);
            if (selectedChat is null) return false;
            selectedAt = selectedChat.SelectedAt;
            chatAvatar = selectedChat.AvatarUrl;
            dto = dto with { ConversationName = selectedChat.Name };
        }

        var kind = dto.Kind == ZaloOaIncomingMessageKind.GmfGroup
            ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct;
        // Kênh cá nhân: tin trước lúc chọn chat (trừ khoảng PersonalNewMessageGrace) là lịch sử, chỉ để xem. Tự chia chờ tới tin mới đầu tiên của khách.
        var countsAsNew = !personalDeviceId.HasValue || (!isRecall && dto.SentAt >= selectedAt - PersonalNewMessageGrace);
        var conversation = await FindOrCreateZaloConversationAsync(channel.Id, kind,
            Limit(dto.ConversationExternalId, 200)!, ct, autoAssign: !personalDeviceId.HasValue);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {conversation.Id} FOR UPDATE", ct);
        await db.Entry(conversation).ReloadAsync(ct);
        if (chatAvatar is not null) conversation.ParticipantAvatarUrl = chatAvatar;
        if (personalDeviceId.HasValue && !string.IsNullOrWhiteSpace(dto.ConversationName))
        {
            // Chỉ điền khi chưa có tên, và không bao giờ lấy tên của chính mình (tin tự gửi) làm tên khách.
            if (kind == ZaloConversationKind.GmfGroup
                && (string.IsNullOrWhiteSpace(conversation.GroupName) || conversation.GroupName == dto.ConversationExternalId))
                conversation.GroupName = Limit(RemoveNul(dto.ConversationName), 300);
            else if (kind == ZaloConversationKind.Direct
                && (string.IsNullOrWhiteSpace(conversation.ParticipantName) || conversation.ParticipantName == dto.ConversationExternalId))
                conversation.ParticipantName = Limit(RemoveNul(
                    !dto.IsFromOa && !string.IsNullOrWhiteSpace(dto.SenderName) ? dto.SenderName : dto.ConversationName), 300);
        }
        var senderName = dto.SenderName;
        if (kind == ZaloConversationKind.GmfGroup && string.IsNullOrWhiteSpace(senderName))
            senderName = await db.ZaloOaGroupMembers.AsNoTracking()
                .Where(x => x.PageConversationId == conversation.Id && x.UserExternalId == dto.SenderExternalId)
                .Select(x => x.DisplayName).FirstOrDefaultAsync(ct);
        var messageId = Limit(dto.MessageId, 500) ?? string.Empty;
        var quoteId = Limit(dto.QuotedExternalMessageId, 500);
        if (string.IsNullOrWhiteSpace(quoteId)) quoteId = null;
        var safeAttachments = SanitizeAttachmentUrls(dto.AttachmentsJson);
        int? insertedEcho = null;
        if (dto.IsFromOa)
        {
            var id = Guid.NewGuid();
            var createdAt = clock.GetUtcNow().UtcDateTime;
            var sender = Limit(dto.SenderExternalId, 200) ?? string.Empty;
            var recipient = Limit(dto.ConversationExternalId, 200);
            var cleanText = RemoveNul(dto.Text);
            var cleanName = Limit(RemoveNul(senderName), 300);
            insertedEcho = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PageMessages" ("Id", "PageConversationId", "SocialChannelId", "Platform", "ExternalMessageId", "QuotedExternalMessageId", "SenderExternalId", "SenderName", "RecipientExternalId", "Text", "AttachmentsJson", "IsFromPage", "IsEcho", "IsDelivered", "IsRead", "SentAt", "CreatedAt", "IsDeleted")
                VALUES ({id}, {conversation.Id}, {channel.Id}, {(int)SocialPlatform.Zalo}, {messageId}, {quoteId}, {sender}, {cleanName}, {recipient}, {cleanText}, {safeAttachments}, true, {dto.IsEcho}, false, false, {dto.SentAt}, {createdAt}, false)
                ON CONFLICT DO NOTHING
                """, ct);
        }
        var message = await db.PageMessages.SingleOrDefaultAsync(x => x.SocialChannelId == channel.Id
                && x.Platform == SocialPlatform.Zalo && x.ExternalMessageId == messageId && !x.IsDeleted, ct);
        var isNew = insertedEcho.HasValue ? insertedEcho == 1 : message is null;
        // Mã tin thuộc chat khác: không được sửa tin của chat đó qua chat đang gửi lên.
        if (personalDeviceId.HasValue && message is not null && message.PageConversationId != conversation.Id) return false;
        var firstCustomerMessage = conversation.LastCustomerMessageAt is null;
        if (message is null)
        {
            message = new PageMessageModel
            {
                Id = Guid.NewGuid(), PageConversationId = conversation.Id, SocialChannelId = channel.Id,
                Platform = SocialPlatform.Zalo, ExternalMessageId = messageId,
                CreatedAt = clock.GetUtcNow().UtcDateTime
            };
            db.PageMessages.Add(message);
        }

        if (isNew)
        {
            message.SenderExternalId = Limit(dto.SenderExternalId, 200) ?? string.Empty;
            message.QuotedExternalMessageId = quoteId;
            message.SenderName = Limit(RemoveNul(senderName), 300);
            message.RecipientExternalId = Limit(dto.IsFromOa ? dto.ConversationExternalId : dto.OaExternalId, 200);
            message.Text = RemoveNul(dto.Text);
            message.AttachmentsJson = safeAttachments;
            message.IsFromPage = dto.IsFromOa || dto.IsEcho;
            message.IsEcho = dto.IsEcho;
            message.SentAt = dto.SentAt;
            message.IsRead = !countsAsNew;
            message.UpdatedAt = clock.GetUtcNow().UtcDateTime;

            if (!message.IsFromPage && !message.IsEcho && countsAsNew)
            {
                if (!conversation.LastCustomerMessageAt.HasValue || dto.SentAt > conversation.LastCustomerMessageAt.Value)
                    conversation.LastCustomerMessageAt = dto.SentAt;
                if (message.CreatedAt > (conversation.LastReadAtUtc ?? DateTime.MinValue))
                    conversation.UnreadCount++;
            }
            if (message.IsFromPage && (!conversation.LastPageMessageAt.HasValue || dto.SentAt > conversation.LastPageMessageAt.Value))
                conversation.LastPageMessageAt = dto.SentAt;
            if (!conversation.LastMessageAt.HasValue || dto.SentAt >= conversation.LastMessageAt.Value)
            {
                conversation.LastMessageAt = dto.SentAt;
                conversation.Snippet = RemoveNul(dto.Text) ?? (safeAttachments is null ? "Tin nhắn" : "Tệp đính kèm");
                if (kind == ZaloConversationKind.GmfGroup)
                {
                    var names = await db.ZaloOaGroupMembers.AsNoTracking().Where(x => x.PageConversationId == conversation.Id && !x.IsDeleted)
                        .ToDictionaryAsync(x => x.UserExternalId, x => x.DisplayName, ct);
                    if (!string.IsNullOrWhiteSpace(senderName)) names[dto.SenderExternalId] = senderName;
                    conversation.Snippet = ZaloOaMentionFormatter.Format(conversation.Snippet,
                        conversation.ParticipantExternalId, channel.ExternalPageId, channel.PageName, names);
                }
            }
            conversation.MessageCount = await db.PageMessages.CountAsync(x =>
                x.PageConversationId == conversation.Id && !x.IsDeleted, ct) + (insertedEcho.HasValue ? 0 : 1);
            conversation.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        }
        if (isRecall)
        {
            message.Text = "Tin nhắn đã được thu hồi";
            message.AttachmentsJson = null;
            message.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            // Hai tin cùng giờ gửi: đoạn xem trước là của tin vào sau, thu hồi tin vào trước thì giữ nguyên.
            if (conversation.LastMessageAt == message.SentAt && !await db.PageMessages.AnyAsync(x => x.PageConversationId == conversation.Id
                    && x.Id != message.Id && !x.IsDeleted && x.SentAt == message.SentAt && x.CreatedAt > message.CreatedAt, ct))
                conversation.Snippet = message.Text;
        }
        if (!isNew && quoteId is not null)
            await db.PageMessages.Where(x => x.Id == message.Id && x.QuotedExternalMessageId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.QuotedExternalMessageId, quoteId), ct);
        await db.SaveChangesAsync(ct);

        if (isNew && countsAsNew && !message.IsFromPage && !message.IsEcho)
        {
            await ApplyReopenAsync(conversation, dto.SentAt);
            if (personalDeviceId.HasValue && firstCustomerMessage)
                await AutoAssignNewConversationAsync(conversation, ct);
        }

        if (isNew && countsAsNew && kind == ZaloConversationKind.Direct && !message.IsFromPage && !message.IsEcho)
        {
            var customerId = await customerLink.LinkParticipantAsync(SocialPlatform.Zalo, channel.Id,
                Limit(dto.SenderExternalId, 200)!, Limit(senderName, 300), chatAvatar, ct);
            if (customerId != Guid.Empty)
                await customerLink.SuggestPhonesFromMessageAsync(customerId, RemoveNul(dto.Text), message.Id, ct);
        }
        else if (isNew && countsAsNew && kind == ZaloConversationKind.GmfGroup && !message.IsFromPage && !message.IsEcho)
        {
            // A group id identifies the conversation, never a customer. Each human sender gets its own identity.
            var customerId = await customerLink.LinkParticipantAsync(SocialPlatform.Zalo, channel.Id,
                Limit(dto.SenderExternalId, 200)!, Limit(senderName, 300), null, ct);
            if (customerId != Guid.Empty)
                await customerLink.SuggestPhonesFromMessageAsync(customerId, RemoveNul(dto.Text), message.Id, ct);
            await UpsertGroupMemberAsync(conversation.Id, Limit(dto.SenderExternalId, 200)!, Limit(senderName, 300), null,
                dto.SentAt, ct);
        }
        await db.SaveChangesAsync(ct);
        // Tin mình gửi từ Zalo là câu trả lời: kênh cá nhân không có lượt gửi OA để đối soát, nên đánh dấu ngay tại đây.
        if (personalDeviceId.HasValue && isNew && countsAsNew && message.IsFromPage)
        {
            var preview = message.Text ?? (safeAttachments is null ? "Tin nhắn" : "Tệp đính kèm");
            // Tin chiến dịch không phải câu trả lời, và đã đánh dấu thì không hoàn lại được.
            if (personalSend is not null && await personalSend.IsCampaignEchoAsync(conversation.Id, messageId, message.Text,
                    message.AttachmentsJson, dto.SentAt, ct))
                await ZaloOaConversationReplyState.TouchAsync(db, conversation.Id, preview, dto.SentAt, clock.GetUtcNow().UtcDateTime, ct);
            else
                await ZaloOaConversationReplyState.ApplyAsync(db, conversation.Id, preview, dto.SentAt, clock.GetUtcNow().UtcDateTime, ct);
        }
        // Có thể là bản thấy lại của một tin gửi từ CRM mà chưa có kết quả.
        if (personalDeviceId.HasValue && isNew && message.IsFromPage && personalSend is not null)
            await personalSend.RematchAsync(conversation.Id, ct);
        await transaction.CommitAsync(ct);
        await transaction.DisposeAsync();
        if (!personalDeviceId.HasValue && dto.IsFromOa && !string.IsNullOrWhiteSpace(dto.Text))
            await new EfZaloOaOutboundStore(db).SettleByEchoAsync(conversation.Id, messageId,
                ZaloOaOutboundContentHash.Compute(conversation.Id, dto.Text), dto.SentAt, clock.GetUtcNow().UtcDateTime, ct);
        return true;
    }

    private async Task<PageConversationResponse> RecordZaloOutboundAsync(SocialChannelModel channel,
        PageConversationModel conversation, string? messageId, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(messageId)) throw new InvalidOperationException("Thiếu mã tin Zalo.");
        var now = clock.GetUtcNow().UtcDateTime;
        var messageGuid = Guid.NewGuid();
        var attempt = await db.ZaloOaOutboundAttempts.AsNoTracking()
            .Where(x => x.SocialChannelId == channel.Id && x.ProviderMessageId == messageId)
            .SingleOrDefaultAsync(ct);
        if (attempt is null)
        {
            var contentHash = ZaloOaOutboundContentHash.Compute(conversation.Id, text);
            attempt = await db.ZaloOaOutboundAttempts.AsNoTracking()
                .Where(x => x.PageConversationId == conversation.Id && x.ContentHash == contentHash && x.ProviderMessageId == null)
                .OrderByDescending(x => x.StartedAt)
                .FirstOrDefaultAsync(ct);
        }
        var sentTime = attempt?.StartedAt ?? now;
        var quoteId = attempt?.QuotedExternalMessageId;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageMessages" ("Id", "PageConversationId", "SocialChannelId", "Platform", "ExternalMessageId", "QuotedExternalMessageId", "SenderExternalId", "RecipientExternalId", "Text", "IsFromPage", "IsEcho", "IsDelivered", "IsRead", "SentAt", "CreatedAt", "IsDeleted")
            VALUES ({messageGuid}, {conversation.Id}, {channel.Id}, {(int)SocialPlatform.Zalo}, {messageId}, {quoteId}, {channel.ExternalPageId}, {conversation.ParticipantExternalId}, {text}, true, true, false, false, {sentTime}, {now}, false)
            ON CONFLICT DO NOTHING
            """, ct);
        if (quoteId is not null)
            await db.PageMessages.Where(x => x.PageConversationId == conversation.Id && x.SocialChannelId == channel.Id
                    && x.ExternalMessageId == messageId && !x.IsDeleted && x.QuotedExternalMessageId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.QuotedExternalMessageId, quoteId), ct);
        // The provider timestamp wins when an echo arrived first.
        var sentAt = await db.PageMessages.AsNoTracking()
            .Where(x => x.SocialChannelId == channel.Id && x.ExternalMessageId == messageId && !x.IsDeleted)
            .Select(x => x.SentAt ?? x.CreatedAt)
            .SingleAsync(ct);
        await ZaloOaConversationReplyState.ApplyAsync(db, conversation.Id, text, sentAt, now, ct);
        return (await new EfPageConversationReadStore(db, replyState).GetAsync(conversation.Id, ct))!;
    }

    public async Task RecordGroupMembersAsync(Guid socialChannelId, string groupId,
        IReadOnlyCollection<(string UserId, string? Name, string? Avatar)> members,
        DateTime observedAt, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var channelExists = await db.SocialChannels.AnyAsync(x => x.Id == socialChannelId
            && x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal, ct);
        if (!channelExists) return;
        var conversation = await db.PageConversations.FirstOrDefaultAsync(x => !x.IsDeleted
            && x.SocialChannelId == socialChannelId && x.ConversationKind == ZaloConversationKind.GmfGroup
            && x.ParticipantExternalId == groupId, ct);
        if (conversation is null) return;
        foreach (var member in members.Where(x => !string.IsNullOrWhiteSpace(x.UserId)))
        {
            await UpsertGroupMemberAsync(conversation.Id, member.UserId, member.Name,
                member.Avatar, observedAt, ct);
            var hasSpoken = await db.PageMessages.AnyAsync(x => x.PageConversationId == conversation.Id
                && x.SenderExternalId == member.UserId && !x.IsFromPage && !x.IsEcho && !x.IsDeleted, ct);
            if (hasSpoken)
            {
                await customerLink.LinkParticipantAsync(SocialPlatform.Zalo, socialChannelId,
                    Limit(member.UserId, 200)!, Limit(member.Name, 300), ValidAvatar(member.Avatar, 500), ct);
                if (!string.IsNullOrWhiteSpace(member.Name))
                    await db.PageMessages.Where(x => x.PageConversationId == conversation.Id
                            && x.SenderExternalId == member.UserId && string.IsNullOrWhiteSpace(x.SenderName))
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.SenderName, Limit(RemoveNul(member.Name), 300)), ct);
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<bool> ShouldRefreshProfileAsync(Guid socialChannelId, string participantId, bool group,
        DateTime now, CancellationToken ct, string? groupMemberId = null)
    {
        var conversation = await db.PageConversations.AsNoTracking().FirstOrDefaultAsync(x => !x.IsDeleted
            && x.SocialChannelId == socialChannelId
            && x.ConversationKind == (group ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct)
            && x.ParticipantExternalId == participantId, ct);
        if (conversation is null) return false;
        if (group && !string.IsNullOrWhiteSpace(groupMemberId))
        {
            var memberHasName = await db.ZaloOaGroupMembers.AsNoTracking().AnyAsync(x =>
                x.PageConversationId == conversation.Id && x.UserExternalId == groupMemberId
                && !string.IsNullOrWhiteSpace(x.DisplayName) && x.DisplayName != groupMemberId, ct);
            if (!memberHasName) return true;
        }
        var displayName = group ? conversation.GroupName : conversation.ParticipantName;
        return string.IsNullOrWhiteSpace(displayName) || displayName == participantId
            || conversation.ProfileFetchedAt == null || conversation.ProfileFetchedAt <= now.AddHours(-24);
    }

    public async Task EnrichParticipantAsync(Guid socialChannelId, string participantId,
        string? displayName, string? avatarUrl, bool group, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(displayName) && string.IsNullOrWhiteSpace(avatarUrl)) return;
        var kind = group ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct;
        var conversation = await db.PageConversations.FirstOrDefaultAsync(x => !x.IsDeleted
            && x.SocialChannelId == socialChannelId && x.ConversationKind == kind
            && x.ParticipantExternalId == participantId, ct);
        if (conversation is null) return;
        if (group)
        {
            // Keep names that an operator has already replaced in CRM.
            if (!string.IsNullOrWhiteSpace(displayName)
                && (string.IsNullOrWhiteSpace(conversation.GroupName)
                    || string.Equals(conversation.GroupName, participantId, StringComparison.Ordinal)))
                conversation.GroupName = Limit(displayName, 300);
        }
        else if (!string.IsNullOrWhiteSpace(displayName)
                 && (string.IsNullOrWhiteSpace(conversation.ParticipantName)
                     || string.Equals(conversation.ParticipantName, participantId, StringComparison.Ordinal)))
        {
            conversation.ParticipantName = Limit(displayName, 300);
        }
        if (!group)
            await customerLink.LinkParticipantAsync(SocialPlatform.Zalo, socialChannelId,
                Limit(participantId, 200)!, Limit(displayName, 300), ValidAvatar(avatarUrl, 500), ct);
        if (ValidAvatar(avatarUrl, 1000) is { } validAvatar)
            conversation.ParticipantAvatarUrl = validAvatar;
        conversation.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        conversation.ProfileFetchedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    private async Task<PageConversationModel> FindOrCreateZaloConversationAsync(Guid channelId,
        ZaloConversationKind kind, string externalId, CancellationToken ct, bool autoAssign = true)
    {
        var externalConversationId = Limit(kind == ZaloConversationKind.GmfGroup ? $"zalo-group:{externalId}" : $"zalo-direct:{externalId}", 300)!;
        var conversation = await db.PageConversations.FirstOrDefaultAsync(x => !x.IsDeleted
            && x.SocialChannelId == channelId && x.ExternalConversationId == externalConversationId, ct);
        if (conversation is not null) return conversation;

        var created = new PageConversationModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channelId, ConversationKind = kind,
            ExternalConversationId = externalConversationId,
            ParticipantExternalId = Limit(externalId, 200),
            ParticipantName = kind == ZaloConversationKind.Direct ? Limit(externalId, 300) : null,
            GroupName = kind == ZaloConversationKind.GmfGroup ? Limit(externalId, 300) : null,
            InboxStatus = MessageInboxStatus.New,
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageConversations" ("Id", "SocialChannelId", "ConversationKind", "ExternalConversationId", "ParticipantExternalId", "ParticipantName", "GroupName", "UnreadCount", "MessageCount", "InboxStatus", "CreatedAt", "IsDeleted")
            VALUES ({created.Id}, {created.SocialChannelId}, {(int)created.ConversationKind}, {created.ExternalConversationId}, {created.ParticipantExternalId}, {created.ParticipantName}, {created.GroupName}, 0, 0, {(int)created.InboxStatus}, {created.CreatedAt}, false)
            ON CONFLICT ("SocialChannelId", "ExternalConversationId") WHERE "ExternalConversationId" LIKE 'zalo-%' AND "IsDeleted" = false DO NOTHING
            """, ct);
        conversation = await db.PageConversations.SingleAsync(x => !x.IsDeleted
            && x.SocialChannelId == channelId && x.ExternalConversationId == externalConversationId, ct);
        if (inserted == 1 && autoAssign) await AutoAssignNewConversationAsync(conversation, ct);
        return conversation;
    }

    private async Task UpsertGroupMemberAsync(Guid conversationId, string userId, string? name,
        string? avatar, DateTime seenAt, CancellationToken ct)
    {
        userId = Limit(userId, 200) ?? string.Empty;
        name = Limit(name, 300);
        var member = await db.ZaloOaGroupMembers.FirstOrDefaultAsync(x =>
            x.PageConversationId == conversationId && x.UserExternalId == userId, ct);
        if (member is null)
        {
            member = new ZaloOaGroupMemberModel
            {
                Id = Guid.NewGuid(), PageConversationId = conversationId, UserExternalId = userId,
                FirstSeenAt = seenAt, LastSeenAt = seenAt, CreatedAt = clock.GetUtcNow().UtcDateTime
            };
            db.ZaloOaGroupMembers.Add(member);
        }
        else if (seenAt > member.LastSeenAt) member.LastSeenAt = seenAt;
        if (!string.IsNullOrWhiteSpace(name)
            && (string.IsNullOrWhiteSpace(member.DisplayName)
                || string.Equals(member.DisplayName, userId, StringComparison.Ordinal)))
            member.DisplayName = Limit(RemoveNul(name), 300);
        if (ValidAvatar(avatar, 1000) is { } validAvatar) member.AvatarUrl = validAvatar;
        member.UpdatedAt = clock.GetUtcNow().UtcDateTime;
    }

    private static string? SanitizeAttachmentUrls(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            SanitizeNode(node);
            return node?.ToJsonString();
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static void SanitizeNode(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                if (IsUrlKey(pair.Key))
                {
                    var value = pair.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text)
                        ? text : null;
                    if (!IsAbsoluteHttpUrl(value, 1000))
                        obj.Remove(pair.Key);
                }
                else if (pair.Value is JsonValue anyScalar && anyScalar.TryGetValue<string>(out var scalarText)
                    && IsDangerousScheme(scalarText)) obj.Remove(pair.Key);
                else SanitizeNode(pair.Value);
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array[i] is JsonValue scalar && scalar.TryGetValue<string>(out var text)
                    && IsDangerousScheme(text)) array.RemoveAt(i);
                else SanitizeNode(array[i]);
            }
        }
    }

    private static bool IsUrlKey(string key)
        => key is "url" or "thumbnail" or "href" or "link" or "file_url"
           || key.EndsWith("_url", StringComparison.OrdinalIgnoreCase)
           || key.EndsWith("Url", StringComparison.Ordinal);

    /// <summary>Chỉ http/https tuyệt đối: "//host/..." (cùng giao thức), đường dẫn tương đối hay khoảng trắng đầu đều bị bỏ.</summary>
    private static bool IsAbsoluteHttpUrl(string? value, int maxLength)
        => !string.IsNullOrEmpty(value) && value.Length <= maxLength
           && (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
               || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
           && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static bool IsDangerousScheme(string value)
    {
        value = value.TrimStart();
        var colon = value.IndexOf(':');
        if (colon <= 0 || !Uri.CheckSchemeName(value[..colon])) return false;
        return value[..colon].ToLowerInvariant() is "javascript" or "data" or "file" or "vbscript" or "blob";
    }

    [return: NotNullIfNotNull(nameof(value))]
    private static string? RemoveNul(string? value) => value?.Replace("\0", string.Empty, StringComparison.Ordinal);
    private static string? ValidAvatar(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength && !value.Contains('\0')
        && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? value : null;
    [return: NotNullIfNotNull(nameof(value))]
    private static string? Limit(string? value, int length)
    {
        value = RemoveNul(value);
        return value is { Length: > 0 } && value.Length > length ? value[..length] : value;
    }
}
