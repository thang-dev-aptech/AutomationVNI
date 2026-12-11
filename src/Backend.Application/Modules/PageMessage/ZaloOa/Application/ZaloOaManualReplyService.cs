using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel;
using Backend.Shared.Repositories;
using Microsoft.Extensions.Logging;

namespace Backend.Modules.PageMessage.ZaloOa.Application;

public interface IZaloOaManualReplyService
{
    Task<PageConversationResponse> ReplyAsync(PageConversationModel conversation, SocialChannelModel channel,
        SendPageMessageRequest request, CancellationToken requestCt);
}

public sealed class DisabledZaloOaManualReplyService : IZaloOaManualReplyService
{
    public Task<PageConversationResponse> ReplyAsync(PageConversationModel conversation, SocialChannelModel channel,
        SendPageMessageRequest request, CancellationToken requestCt)
        => throw new ZaloReplyPolicyException("ZaloOaDisabled", "Tích hợp Zalo OA chưa sẵn sàng.");
}

public sealed class ZaloOaManualReplyService(
    IZaloOaOutboundStore outbound, IZaloOaWebhookStore webhook, IPageMessageReplyPolicy policy,
    IZaloOaManualGateway gateway, IZaloOaWebhookPayloadProtector protector, IPageConversationStore conversations,
    IPageMessageEchoRecorder recorder, IUserContext user, IMessagingModePolicy mode, TimeProvider clock,
    ILogger<ZaloOaManualReplyService> logger) : IZaloOaManualReplyService
{
    private const string ResolvedMessage = "Lượt gửi trước đã có kết quả, hãy tải lại hội thoại trước khi gửi.";
    private const string UncertainMessage = "Chưa rõ khách đã nhận hay chưa, hãy kiểm tra trên Zalo trước khi gửi lại.";

    public async Task<PageConversationResponse> ReplyAsync(PageConversationModel conversation, SocialChannelModel channel,
        SendPageMessageRequest request, CancellationToken requestCt)
    {
        if (request.ClientRequestId is null || request.ClientRequestId == Guid.Empty)
            throw Error("ClientRequestRequired", "Thiếu mã yêu cầu gửi tin, hãy tải lại trang rồi gửi lại.");

        ZaloOaOutboundAttemptModel? existing = null;
        if (request.ClientRequestId is { } requestId)
            existing = await outbound.FindRequestAsync(conversation.Id, requestId, requestCt);
        var text = request.Text?.Trim() ?? "";
        var emptyText = text.Length == 0;
        var group = conversation.ConversationKind == ZaloConversationKind.GmfGroup;
        string? quoteId = null;
        if (request.ReplyToMessageId is { } replyId)
        {
            var target = await outbound.FindReplyTargetAsync(conversation.Id, replyId, requestCt);
            var invalid = target is null || target.IsDeleted || target.IsFromPage || target.IsEcho
                || string.IsNullOrWhiteSpace(target.ExternalMessageId)
                || (group && (string.IsNullOrEmpty(target.SenderExternalId)
                    || target.SenderExternalId.Any(c => c is < '0' or > '9')));
            if (target is null || (invalid && existing is null))
                throw Error(existing is null ? "ReplyTargetInvalid" : "ClientRequestMismatch",
                    existing is null ? "Tin được trả lời không còn hợp lệ." : "Mã yêu cầu đã được dùng với nội dung khác.");
            if (group)
            {
                if (string.IsNullOrEmpty(target.SenderExternalId) || target.SenderExternalId.Any(c => c is < '0' or > '9'))
                    throw Error("ClientRequestMismatch", "Mã yêu cầu đã được dùng với nội dung khác.");
                text = $"[@{target.SenderExternalId}] {text}";
            }
            else quoteId = target.ExternalMessageId;
        }
        var hash = ZaloOaOutboundContentHash.Compute(conversation.Id, text);
        if (existing is not null)
            return await ExistingAsync(existing, hash, quoteId, conversation.Id, requestCt);
        if (emptyText || text.Length > 2000)
            throw Error("InvalidText", "Nội dung phải có từ 1 đến 2.000 ký tự.");
        if (mode.ModeFor(channel) != MessagingMode.Live)
            throw Error("ZaloOaDisabled", "Kênh thử nghiệm không thể gửi tin Zalo.");
        if (!channel.IsActive || channel.IsDeleted)
            throw Error("ReconnectRequired", "OA cần kết nối lại.");
        var now = clock.GetUtcNow().UtcDateTime;
        await outbound.ExpireSendingAsync(now.AddMinutes(-2), requestCt);
        var open = await outbound.FindOpenAsync(conversation.Id, requestCt);
        if (open?.Status == ZaloOaOutboundStatus.Sending)
            throw Error("SendInProgress", "Một lượt gửi đang được xử lý.");
        if (request.ConfirmUncertain && open is null)
            throw Error("UncertainAlreadyResolved", ResolvedMessage);
        if (request.UncertainAttemptId is { } seenId && seenId != open?.Id)
            throw Error("UncertainAlreadyResolved", ResolvedMessage);
        if (open is not null && !request.ConfirmUncertain)
            throw Error("DeliveryUncertain", UncertainMessage);

        if (!group)
        {
            if (conversation.ConversationKind != ZaloConversationKind.Direct)
                throw Error("ConversationTypeUnknown", "Không xác định được loại hội thoại Zalo.");
            var evidence = await webhook.GetVerifiedInteractionsAsync(channel.ExternalPageId, conversation.ParticipantExternalId, requestCt);
            var verified = evidence.Select(x => new VerifiedOaUidInteraction(x.OaExternalId, x.UserExternalId,
                new DateTimeOffset(DateTime.SpecifyKind(x.ProviderOccurredAt, DateTimeKind.Utc)), x.Kind)).ToArray();
            var decision = policy.Evaluate(channel, conversation, new(ZaloConversationKind.Direct, verified));
            if (!decision.CanReply)
            {
                if (decision.ReasonCode == "ReplyWindowClosed")
                    throw new ReplyWindowClosedException("Cửa sổ trả lời Zalo Direct đã đóng sau 7 ngày.");
                throw Error(decision.ReasonCode ?? "DirectInteractionUnverified", "Chưa xác minh được tương tác của khách với OA.");
            }
            if (decision.DirectFeeWarning && !request.AcknowledgeFee)
                throw Error("FeeAcknowledgementRequired", "Vui lòng xác nhận phí trước khi gửi tin.");
        }
        var actor = user.GetCurrentUserId();
        if (open is not null && actor is null)
            throw Error("ConfirmationRequired", "Không xác định được nhân viên xác nhận gửi lại.");
        var encrypted = protector.Protect(text);
        requestCt.ThrowIfCancellationRequested();
        var claim = open is null
            ? await outbound.ClaimAsync(conversation.Id, channel.Id, request.ClientRequestId,
                hash, encrypted, quoteId, now, CancellationToken.None)
            : await outbound.ConfirmAndClaimAsync(conversation.Id, channel.Id, request.ClientRequestId,
                hash, encrypted, actor!.Value, open.Id, quoteId, now, CancellationToken.None);
        if (claim.Kind == ZaloOaOutboundClaimKind.Existing)
            return await ExistingAsync(claim.Attempt!, hash, quoteId, conversation.Id, requestCt);
        if (claim.Kind == ZaloOaOutboundClaimKind.UncertainAlreadyResolved)
            throw Error("UncertainAlreadyResolved", ResolvedMessage);
        if (claim.Kind == ZaloOaOutboundClaimKind.ContentMismatch)
            throw Error("ClientRequestMismatch", "Mã yêu cầu đã được dùng với nội dung khác.");
        if (claim.Kind != ZaloOaOutboundClaimKind.Claimed)
            throw Error("SendInProgress", "Một lượt gửi khác đang được xử lý hoặc chưa rõ kết quả.");
        var ct = CancellationToken.None;
        var attempt = claim.Attempt!;
        try { await outbound.SetSenderAsync(attempt.Id, actor, user.GetCurrentUserName(), ct); }
        catch (Exception)
        {
            try
            {
                await outbound.FinishAsync(attempt.Id, ZaloOaOutboundStatus.Failed, null, "SenderRecordFailed",
                    clock.GetUtcNow().UtcDateTime, ct);
            }
            catch (Exception)
            {
                // The attempt stays Sending and expires into Uncertain; nothing was sent.
            }
            throw Error("SenderRecordFailed", "Không thể ghi nhận nhân viên gửi tin.");
        }
        if (attempt.ReplacesAttemptId is not null)
        {
            try
            {
                await conversations.AddActionLogAsync(conversation.Id, MessageActionType.Reply, "ConfirmUncertain",
                    true, null, null, ct);
            }
            catch (Exception)
            {
                logger.LogWarning("Không thể ghi nhật ký xác nhận lượt gửi Zalo.");
                await outbound.FinishAsync(attempt.Id, ZaloOaOutboundStatus.Uncertain, null, "ConfirmationLogFailed",
                    clock.GetUtcNow().UtcDateTime, ct);
                throw Error("ConfirmationLogFailed", "Không thể ghi nhận xác nhận gửi lại.");
            }
        }
        ZaloOaSendResult result;
        try
        {
            result = await gateway.SendManualAsync(channel.Id, conversation.ParticipantExternalId, text, group, ct, quoteId);
        }
        catch (Exception)
        {
            result = new(ZaloOaSendDisposition.Uncertain, "DeliveryUncertain", UncertainMessage);
        }
        if (result.Disposition != ZaloOaSendDisposition.Sent || string.IsNullOrWhiteSpace(result.MessageId))
        {
            var uncertain = result.Disposition != ZaloOaSendDisposition.Failed;
            var finishStatus = uncertain ? ZaloOaOutboundStatus.Uncertain : ZaloOaOutboundStatus.Failed;
            var finishCode = uncertain ? "DeliveryUncertain" : result.Code;
            try
            {
                await outbound.FinishAsync(attempt.Id, finishStatus, null, finishCode, clock.GetUtcNow().UtcDateTime, ct);
            }
            catch (Exception)
            {
                logger.LogWarning("Không thể ghi kết quả lượt gửi Zalo.");
                if (uncertain) throw Error("DeliveryUncertain", UncertainMessage);
            }
            if (uncertain)
            {
                var reconciled = false;
                try
                {
                    reconciled = await outbound.ReconcileAsync(attempt.Id, clock.GetUtcNow().UtcDateTime, ct);
                }
                catch (Exception)
                {
                    logger.LogWarning("Không thể đối chiếu lượt gửi Zalo chưa rõ kết quả.");
                }
                if (reconciled)
                {
                    try
                    {
                        await outbound.RecordSuccessLogAsync(attempt.Id, clock.GetUtcNow().UtcDateTime, ct);
                    }
                    catch (Exception)
                    {
                        logger.LogWarning("Không thể ghi nhật ký lượt gửi Zalo.");
                    }
                    return await conversations.GetAsync(conversation.Id, ct)
                        ?? new PageConversationResponse { Id = conversation.Id };
                }
                throw Error("DeliveryUncertain", UncertainMessage);
            }
            try
            {
                await conversations.AddActionLogAsync(conversation.Id, MessageActionType.Reply, null, false,
                    result.Code, null, ct);
            }
            catch (Exception)
            {
                logger.LogWarning("Không thể ghi nhật ký lượt gửi Zalo.");
            }
            if (result.Code == "ReplyWindowClosed") throw new ReplyWindowClosedException(result.Message);
            throw Error(result.Code, result.Message);
        }
        try
        {
            await outbound.FinishAsync(attempt.Id, ZaloOaOutboundStatus.Sent, result.MessageId, result.Code,
                clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception)
        {
            logger.LogWarning("Không thể ghi trạng thái lượt gửi Zalo đã được chấp nhận.");
        }
        PageConversationResponse? response = null;
        try
        {
            // The Zalo recorder updates the conversation itself; the callback exists for other platforms.
            response = await recorder.RecordAsync(channel, conversation, result.MessageId, text, static () => { }, ct);
            await outbound.MarkRecordedAsync(attempt.Id, clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception)
        {
            logger.LogWarning("Không thể ghi tin Zalo đã được chấp nhận.");
        }
        try
        {
            await outbound.RecordSuccessLogAsync(attempt.Id, clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception)
        {
            logger.LogWarning("Không thể ghi nhật ký lượt gửi Zalo đã được chấp nhận.");
        }
        if (response is not null) return response;
        try
        {
            return await conversations.GetAsync(conversation.Id, ct)
                ?? new PageConversationResponse { Id = conversation.Id };
        }
        catch (Exception)
        {
            return new PageConversationResponse { Id = conversation.Id };
        }
    }

    private async Task<PageConversationResponse> ExistingAsync(ZaloOaOutboundAttemptModel row, string hash, string? quoteId,
        Guid conversationId, CancellationToken ct)
    {
        if (row.ContentHash != hash || row.QuotedExternalMessageId != quoteId) throw Error("ClientRequestMismatch", "Mã yêu cầu đã được dùng với nội dung khác.");
        if (row.Status == ZaloOaOutboundStatus.Sent)
            return await conversations.GetAsync(conversationId, ct)
                ?? throw Error("ConversationUnavailable", "Không tìm thấy hội thoại.");
        if (row.Status == ZaloOaOutboundStatus.Failed)
        {
            if (row.ResultCode == "ReplyWindowClosed") throw new ReplyWindowClosedException("Cửa sổ trả lời Zalo đã đóng.");
            throw Error(row.ResultCode ?? "SendFailed", "Lượt gửi trước đã thất bại.");
        }
        if (row.Status == ZaloOaOutboundStatus.Sending && row.StartedAt > clock.GetUtcNow().UtcDateTime.AddMinutes(-2))
            throw Error("SendInProgress", "Một lượt gửi đang được xử lý.");
        throw Error("DeliveryUncertain", UncertainMessage);
    }

    private static ZaloReplyPolicyException Error(string code, string message) => new(code, message);
}
