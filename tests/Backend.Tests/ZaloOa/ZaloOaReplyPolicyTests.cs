using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaReplyPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 5, 0, 0, TimeSpan.Zero);
    private static readonly SocialChannelModel Channel = new()
    {
        Id = Guid.NewGuid(),
        ExternalPageId = "oa-verified",
        Platform = SocialPlatform.Zalo,
    };
    private static readonly PageConversationModel Conversation = new()
    {
        SocialChannelId = Channel.Id,
        ParticipantExternalId = "uid-verified",
    };

    [Fact]
    public void Direct_6Days23HoursIsAllowed_AndWarnsAboutPossibleFee()
    {
        var decision = EvaluateDirect(Now.AddDays(-6).AddHours(-23));

        Assert.True(decision.IsApplicable);
        Assert.True(decision.CanReply);
        Assert.True(decision.DirectFeeWarning);
        Assert.Null(decision.ReasonCode);
    }

    [Fact]
    public void Direct_Exactly48HoursHasNoFeeWarning_OneTickLaterWarns()
    {
        var atBoundary = EvaluateDirect(Now.AddHours(-48));
        var beyondBoundary = EvaluateDirect(Now.AddHours(-48).AddTicks(-1));

        Assert.True(atBoundary.CanReply);
        Assert.False(atBoundary.DirectFeeWarning);
        Assert.True(beyondBoundary.CanReply);
        Assert.True(beyondBoundary.DirectFeeWarning);
    }

    [Theory]
    [InlineData(ZaloOaVerifiedInteractionKind.Follow)]
    [InlineData(ZaloOaVerifiedInteractionKind.UserClickChatNow)]
    public void Direct_NonMessageInteractionOpensWindowButDoesNotProveFreeDelivery(ZaloOaVerifiedInteractionKind kind)
    {
        var decision = Policy().Evaluate(Channel, Conversation, new ZaloReplyPolicyContext(
            ZaloConversationKind.Direct,
            VerifiedDirectInteractions: [new("oa-verified", "uid-verified", Now.AddMinutes(-1), kind)]));
        Assert.True(decision.CanReply);
        Assert.True(decision.DirectFeeWarning);
    }

    [Fact]
    public void Direct_Exactly7DaysIsClosed_OneTickBeforeRemainsOpen()
    {
        var atBoundary = EvaluateDirect(Now.AddDays(-7));
        var beforeBoundary = EvaluateDirect(Now.AddDays(-7).AddTicks(1));

        Assert.False(atBoundary.CanReply);
        Assert.Equal("ReplyWindowClosed", atBoundary.ReasonCode);
        Assert.True(beforeBoundary.CanReply);
    }

    [Fact]
    public void Direct_UsesNewestMatchingOaUidProviderTimestampRegardlessOfArrivalOrder()
    {
        var interactions = new[]
        {
            Evidence("oa-verified", "uid-verified", Now.AddDays(-7)),
            Evidence("oa-other", "uid-verified", Now.AddMinutes(-1)),
            Evidence("oa-verified", "uid-other", Now.AddMinutes(-2)),
            Evidence("oa-verified", "uid-verified", Now.AddDays(-1)),
        };

        var decision = Policy().Evaluate(Channel, Conversation, new ZaloReplyPolicyContext(
            ZaloConversationKind.Direct,
            VerifiedDirectInteractions: interactions));

        Assert.True(decision.CanReply);
        Assert.False(decision.DirectFeeWarning);
    }

    [Theory]
    [InlineData("oa-other", "uid-verified")]
    [InlineData("oa-verified", "uid-other")]
    public void Direct_MixedOaOrUidEvidenceFailsClosed(string oaId, string uid)
    {
        var decision = EvaluateDirect(Now.AddMinutes(-1), oaId, uid);

        Assert.False(decision.CanReply);
        Assert.Equal("DirectInteractionUnverified", decision.ReasonCode);
    }

    [Fact]
    public void Direct_MissingOrFutureProviderTimestampFailsClosed()
    {
        var missing = Policy().Evaluate(Channel, Conversation, new ZaloReplyPolicyContext(ZaloConversationKind.Direct));
        var future = EvaluateDirect(Now.AddTicks(1));

        Assert.False(missing.CanReply);
        Assert.Equal("DirectInteractionUnverified", missing.ReasonCode);
        Assert.False(future.CanReply);
        Assert.Equal("DirectInteractionUnverified", future.ReasonCode);
    }

    [Theory]
    [InlineData(true, true, true, null)]
    [InlineData(false, true, false, "GmfOaNotGroupLeader")]
    [InlineData(true, false, false, "GmfSendPermissionMissing")]
    public void Gmf_UsesIndependentGroupPermissionsWithoutDirectWindow(
        bool isLeader,
        bool canSend,
        bool expectedCanReply,
        string? expectedReason)
    {
        var staleDirectInteraction = Evidence("oa-verified", "uid-verified", Now.AddDays(-30));
        var decision = Policy().Evaluate(Channel, Conversation, new ZaloReplyPolicyContext(
            ZaloConversationKind.GmfGroup,
            VerifiedDirectInteractions: [staleDirectInteraction],
            GmfPermissions: new ZaloGmfReplyPermissions(isLeader, canSend)));

        Assert.Equal(expectedCanReply, decision.CanReply);
        Assert.Equal(expectedReason, decision.ReasonCode);
        Assert.False(decision.DirectFeeWarning);
    }

    [Fact]
    public void NonZaloConversationIsNotChangedByZaloPolicy()
    {
        var facebook = new SocialChannelModel { Platform = SocialPlatform.Facebook, ExternalPageId = "page" };
        var decision = Policy().Evaluate(facebook, Conversation, new ZaloReplyPolicyContext(ZaloConversationKind.Direct));

        Assert.False(decision.IsApplicable);
        Assert.True(decision.CanReply);
    }

    [Fact]
    public async Task PageConversationCommand_BlocksMissingVerificationBeforeGateway()
    {
        var unverifiedGateway = new RecordingGateway();
        var unverified = ConversationAt(lastCustomerAt: null);
        var unverifiedCommands = Commands(unverified, unverifiedGateway);
        var blocked = await Assert.ThrowsAsync<ZaloReplyPolicyException>(() => unverifiedCommands.SendWithMessageIdAsync(
            unverified.Id, new SendPageMessageRequest { Text = "xin chào" }, CancellationToken.None));
        Assert.Equal("ZaloManualReplyOnly", blocked.ReasonCode);
        Assert.Equal(0, unverifiedGateway.Calls);
    }

    [Fact]
    public async Task PageConversationCommand_DoesNotTreatFreshGenericUtcMessageTimeAsVerifiedOaUidEvidence()
    {
        var gateway = new RecordingGateway();
        var conversation = ConversationAt(Now.AddMinutes(-1));
        var commands = Commands(conversation, gateway);

        var blocked = await Assert.ThrowsAsync<ZaloReplyPolicyException>(() => commands.SendWithMessageIdAsync(
            conversation.Id, new SendPageMessageRequest { Text = "xin chào" }, CancellationToken.None));

        Assert.Equal("ZaloManualReplyOnly", blocked.ReasonCode);
        Assert.Equal("Tin Zalo chỉ được gửi bằng thao tác trả lời thủ công.", blocked.Message);
        Assert.Equal(0, gateway.Calls);
    }

    private static ZaloReplyPolicyDecision EvaluateDirect(DateTimeOffset occurredAt, string oaId = "oa-verified", string uid = "uid-verified")
        => Policy().Evaluate(Channel, Conversation, new ZaloReplyPolicyContext(
            ZaloConversationKind.Direct,
            VerifiedDirectInteractions: [Evidence(oaId, uid, occurredAt)]));

    private static VerifiedOaUidInteraction Evidence(string oaId, string uid, DateTimeOffset occurredAt)
        => new(oaId, uid, occurredAt, ZaloOaVerifiedInteractionKind.DirectMessage);

    private static PageMessageReplyPolicy Policy() => new(new FixedTimeProvider(Now));

    private static PageConversationModel ConversationAt(DateTimeOffset? lastCustomerAt)
        => new()
        {
            Id = Guid.NewGuid(),
            SocialChannelId = Channel.Id,
            ParticipantExternalId = Conversation.ParticipantExternalId,
            LastCustomerMessageAt = lastCustomerAt?.UtcDateTime,
        };

    private static PageConversationCommands Commands(PageConversationModel conversation, RecordingGateway gateway)
    {
        var store = new FakeConversationStore(Channel, conversation);
        var resolver = new MessagingGatewayResolver([gateway], new LiveOnlyModePolicy());
        return new PageConversationCommands(store, resolver, new FakeEchoRecorder());
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingGateway : IMessagingGateway
    {
        public int Calls { get; private set; }
        public SocialPlatform Platform => SocialPlatform.Zalo;
        public MessagingMode Mode => MessagingMode.Live;

        public Task<SendPageMessageResult> SendTextAsync(Guid conversationId, SocialChannelModel channel, string recipientId, string text, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new SendPageMessageResult { Success = true, MessageId = "zalo-msg-1" });
        }
    }

    private sealed class FakeConversationStore(SocialChannelModel channel, PageConversationModel conversation) : IPageConversationStore
    {
        public Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct) => Task.FromResult(conversation);
        public Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct) => Task.FromResult(channel);
        public Task<string> GetActiveUserDisplayNameAsync(Guid id, CancellationToken ct) => Task.FromResult("Test agent");
        public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
        public Task AddActionLogAsync(Guid id, MessageActionType action, string? payload, bool success, string? error, string? externalResultId, CancellationToken ct) => Task.CompletedTask;
        public Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult<PageConversationResponse?>(new PageConversationResponse { Id = id });
    }

    private sealed class FakeEchoRecorder : IPageMessageEchoRecorder
    {
        public Task<PageConversationResponse> RecordAsync(SocialChannelModel channel, PageConversationModel conversation, string? messageId, string text, Action updateConversation, CancellationToken ct)
        {
            updateConversation();
            return Task.FromResult(new PageConversationResponse { Id = conversation.Id });
        }
    }
}
