using Backend.Modules.ApiLog;
using Backend.Modules.Campaign;
using Backend.Modules.Category;
using Backend.Modules.ChannelGroup;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.QuickReplies.Infrastructure;
using Backend.Modules.Crm.Tags;
using Backend.Modules.GenerationJob;
using Backend.Modules.GoogleDrive;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaCaption;
using Backend.Modules.MediaEmbedding;
using Backend.Modules.MediaFolder;
using Backend.Modules.MusicTrack;
using Backend.Modules.PageContext;
using Backend.Modules.PageMessage;
using Backend.Modules.Post;
using Backend.Modules.PromptTemplate;
using Backend.Modules.PublishLog;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Modules.ShortLink;
using Backend.Modules.SocialConnection;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Shared.Querying;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Data;

public partial class AppDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>, IAppDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>()
            .HaveConversion<UtcDateTimeConverter>()
            .HaveColumnType("timestamp with time zone");
        configurationBuilder.Properties<DateTime?>()
            .HaveConversion<NullableUtcDateTimeConverter>()
            .HaveColumnType("timestamp with time zone");
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<UtcDateTimeOffsetConverter>()
            .HaveColumnType("timestamp with time zone");
    }

    /// <summary>Hàm SQL <c>lower</c> cho truy vấn LINQ.</summary>
    public static string ViLower(string? value)
        => VietnameseDbFunctions.ViLower(value);

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Database.BeginTransactionAsync(cancellationToken);

    public void ClearChangeTracker() => ChangeTracker.Clear();

    public DbSet<CategoryModel> Categories => Set<CategoryModel>();
    public DbSet<SocialChannelModel> SocialChannels => Set<SocialChannelModel>();
    public DbSet<ChannelGroupModel> ChannelGroups => Set<ChannelGroupModel>();
    public DbSet<ChannelGroupMemberModel> ChannelGroupMembers => Set<ChannelGroupMemberModel>();
    public DbSet<CampaignModel> Campaigns => Set<CampaignModel>();
    public DbSet<CampaignChannelModel> CampaignChannels => Set<CampaignChannelModel>();
    public DbSet<CampaignChannelGroupModel> CampaignChannelGroups => Set<CampaignChannelGroupModel>();
    public DbSet<Backend.Modules.Campaign.FullMedia.MediaVisionProfileModel> MediaVisionProfiles
        => Set<Backend.Modules.Campaign.FullMedia.MediaVisionProfileModel>();
    public DbSet<Backend.Modules.Campaign.FullMedia.CampaignMediaEvaluationModel> CampaignMediaEvaluations
        => Set<Backend.Modules.Campaign.FullMedia.CampaignMediaEvaluationModel>();
    public DbSet<Backend.Modules.Campaign.FullMedia.CampaignMediaScoreModel> CampaignMediaScores
        => Set<Backend.Modules.Campaign.FullMedia.CampaignMediaScoreModel>();
    public DbSet<SocialConnectionModel> SocialConnections => Set<SocialConnectionModel>();
    public DbSet<PageContextModel> PageContexts => Set<PageContextModel>();
    public DbSet<PostModel> Posts => Set<PostModel>();
    public DbSet<MediaAssetModel> MediaAssets => Set<MediaAssetModel>();
    public DbSet<MediaFolderModel> MediaFolders => Set<MediaFolderModel>();
    public DbSet<MediaCaptionJobModel> MediaCaptionJobs => Set<MediaCaptionJobModel>();
    public DbSet<MediaCaptionJobItemModel> MediaCaptionJobItems => Set<MediaCaptionJobItemModel>();
    public DbSet<PostMediaModel> PostMedias => Set<PostMediaModel>();
    public DbSet<MusicTrackModel> MusicTracks => Set<MusicTrackModel>();
    public DbSet<GenerationJobModel> GenerationJobs => Set<GenerationJobModel>();
    public DbSet<PublishLogModel> PublishLogs => Set<PublishLogModel>();
    public DbSet<MediaEmbeddingModel> MediaEmbeddings => Set<MediaEmbeddingModel>();
    public DbSet<ApiLogModel> ApiLogs => Set<ApiLogModel>();
    public DbSet<PromptTemplateModel> PromptTemplates => Set<PromptTemplateModel>();
    public DbSet<SocialPostModel> SocialPosts => Set<SocialPostModel>();
    public DbSet<Backend.Modules.PageMetrics.ChannelMetricDailyModel> ChannelMetricDaily
        => Set<Backend.Modules.PageMetrics.ChannelMetricDailyModel>();
    public DbSet<SocialCommentModel> SocialComments => Set<SocialCommentModel>();
    public DbSet<CommentActionLogModel> CommentActionLogs => Set<CommentActionLogModel>();
    public DbSet<WebhookEventModel> WebhookEvents => Set<WebhookEventModel>();
    public DbSet<PageConversationModel> PageConversations => Set<PageConversationModel>();
    public DbSet<PageMessageModel> PageMessages => Set<PageMessageModel>();
    public DbSet<MessageActionLogModel> MessageActionLogs => Set<MessageActionLogModel>();
    public DbSet<CrmTagModel> CrmTags => Set<CrmTagModel>();
    public DbSet<CrmTagLinkModel> CrmTagLinks => Set<CrmTagLinkModel>();
    public DbSet<CrmAutoAssignSettingsModel> CrmAutoAssignSettings => Set<CrmAutoAssignSettingsModel>();
    public DbSet<CrmCustomerModel> CrmCustomers => Set<CrmCustomerModel>();
    public DbSet<CrmCustomerIdentityModel> CrmCustomerIdentities => Set<CrmCustomerIdentityModel>();
    public DbSet<CrmCustomerNoteModel> CrmCustomerNotes => Set<CrmCustomerNoteModel>();
    public DbSet<CrmCustomerReminderModel> CrmCustomerReminders => Set<CrmCustomerReminderModel>();
    public DbSet<CrmCustomerTagLinkModel> CrmCustomerTagLinks => Set<CrmCustomerTagLinkModel>();
    public DbSet<CrmCustomerPhoneSuggestionModel> CrmCustomerPhoneSuggestions
        => Set<CrmCustomerPhoneSuggestionModel>();
    public DbSet<CrmCustomerActionLogModel> CrmCustomerActionLogs => Set<CrmCustomerActionLogModel>();
    public DbSet<CrmCustomerMergeRecordModel> CrmCustomerMergeRecords => Set<CrmCustomerMergeRecordModel>();
    public DbSet<Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel> CrmOpportunityStages
        => Set<Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel>();
    public DbSet<Backend.Modules.Crm.Opportunities.CrmOpportunityModel> CrmOpportunities
        => Set<Backend.Modules.Crm.Opportunities.CrmOpportunityModel>();
    public DbSet<Backend.Modules.Crm.ScheduledMessages.CrmScheduledMessageModel> CrmScheduledMessages
        => Set<Backend.Modules.Crm.ScheduledMessages.CrmScheduledMessageModel>();
    public DbSet<Backend.Modules.Crm.Opportunities.CrmOpportunityWatcherModel> CrmOpportunityWatchers
        => Set<Backend.Modules.Crm.Opportunities.CrmOpportunityWatcherModel>();
    public DbSet<GoogleDriveSyncStateModel> GoogleDriveSyncStates
        => Set<GoogleDriveSyncStateModel>();
    public DbSet<GoogleDriveImportFailureModel> GoogleDriveImportFailures
        => Set<GoogleDriveImportFailureModel>();
    public DbSet<GoogleDriveKnownFolderModel> GoogleDriveKnownFolders
        => Set<GoogleDriveKnownFolderModel>();
    public DbSet<ShortLinkModel> ShortLinks => Set<ShortLinkModel>();
    public DbSet<Backend.Modules.Notification.AppNotificationModel> AppNotifications
        => Set<Backend.Modules.Notification.AppNotificationModel>();
    public DbSet<UserManagementAuditModel> UserManagementAudits => Set<UserManagementAuditModel>();
    public DbSet<ZaloOaOAuthStateModel> ZaloOaOAuthStates => Set<ZaloOaOAuthStateModel>();
    public DbSet<ZaloOaTokenModel> ZaloOaTokens => Set<ZaloOaTokenModel>();
    public DbSet<ZaloOaWebhookEventModel> ZaloOaWebhookEvents => Set<ZaloOaWebhookEventModel>();
    public DbSet<ZaloOaOutboundAttemptModel> ZaloOaOutboundAttempts => Set<ZaloOaOutboundAttemptModel>();
    public DbSet<ZaloOaGroupMemberModel> ZaloOaGroupMembers => Set<ZaloOaGroupMemberModel>();
    public DbSet<ZaloOaVerifiedInteractionModel> ZaloOaVerifiedInteractions => Set<ZaloOaVerifiedInteractionModel>();
    public DbSet<ZaloPersonalDeviceModel> ZaloPersonalDevices => Set<ZaloPersonalDeviceModel>();
    public DbSet<ZaloPersonalPanelGrantModel> ZaloPersonalPanelGrants => Set<ZaloPersonalPanelGrantModel>();
    public DbSet<ZaloPersonalPanelTokenModel> ZaloPersonalPanelTokens => Set<ZaloPersonalPanelTokenModel>();
    public DbSet<ZaloPersonalPanelRevocationModel> ZaloPersonalPanelRevocations => Set<ZaloPersonalPanelRevocationModel>();
    public DbSet<ZaloPersonalPanelRevokedSessionModel> ZaloPersonalPanelRevokedSessions => Set<ZaloPersonalPanelRevokedSessionModel>();
    public DbSet<ZaloPersonalPairingCodeModel> ZaloPersonalPairingCodes => Set<ZaloPersonalPairingCodeModel>();
    public DbSet<ZaloPersonalSelectedChatModel> ZaloPersonalSelectedChats => Set<ZaloPersonalSelectedChatModel>();
    public DbSet<ZaloPersonalActiveCallStateModel> ZaloPersonalActiveCallStates => Set<ZaloPersonalActiveCallStateModel>();
    public DbSet<ZaloPersonalActiveCallModel> ZaloPersonalActiveCalls => Set<ZaloPersonalActiveCallModel>();
    public DbSet<ZaloPersonalHandoffModel> ZaloPersonalHandoffs => Set<ZaloPersonalHandoffModel>();
    public DbSet<ZaloPersonalProfileModel> ZaloPersonalProfiles => Set<ZaloPersonalProfileModel>();
    public DbSet<ZaloPersonalSendAttemptModel> ZaloPersonalSendAttempts => Set<ZaloPersonalSendAttemptModel>();
    public DbSet<ZaloPersonalSendImageModel> ZaloPersonalSendImages => Set<ZaloPersonalSendImageModel>();
    public DbSet<ZaloPersonalSendStateModel> ZaloPersonalSendStates => Set<ZaloPersonalSendStateModel>();
    public DbSet<ZaloPersonalSendRefusedNonceModel> ZaloPersonalSendRefusedNonces => Set<ZaloPersonalSendRefusedNonceModel>();
    public DbSet<ZaloPersonalPersonModel> ZaloPersonalPeople => Set<ZaloPersonalPersonModel>();
    public DbSet<ZaloCampaignModel> ZaloCampaigns => Set<ZaloCampaignModel>();
    public DbSet<ZaloCampaignItemModel> ZaloCampaignItems => Set<ZaloCampaignItemModel>();
    public DbSet<ZaloCampaignImageModel> ZaloCampaignImages => Set<ZaloCampaignImageModel>();
    public DbSet<ZaloPersonalPeopleShareModel> ZaloPersonalPeopleShares => Set<ZaloPersonalPeopleShareModel>();
    public DbSet<ZaloPersonalPairerModel> ZaloPersonalPairers => Set<ZaloPersonalPairerModel>();
    public DbSet<ZaloPersonalAuditEntryModel> ZaloPersonalAuditEntries => Set<ZaloPersonalAuditEntryModel>();
    public DbSet<ZaloPersonalStaffChannelModel> ZaloPersonalStaffChannels => Set<ZaloPersonalStaffChannelModel>();
    public DbSet<ZaloPersonalPurgeJobModel> ZaloPersonalPurgeJobs => Set<ZaloPersonalPurgeJobModel>();
    public DbSet<ZaloPersonalPurgeTraceModel> ZaloPersonalPurgeTraces => Set<ZaloPersonalPurgeTraceModel>();

    public DbSet<FriendInviteBatchModel> FriendInviteBatches => Set<FriendInviteBatchModel>();
    public DbSet<FriendInviteItemModel> FriendInviteItems => Set<FriendInviteItemModel>();
    public DbSet<FriendInviteMarkModel> FriendInviteMarks => Set<FriendInviteMarkModel>();
    public DbSet<FriendInviteMemberMarkModel> FriendInviteMemberMarks => Set<FriendInviteMemberMarkModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<ZaloPersonalPanelGrantModel>(e =>
        {
            e.ToTable("ZaloPersonalPanelGrants"); e.HasKey(x => x.Id);
            e.HasIndex(x => x.CodeHash).IsUnique();
            e.Property(x => x.CodeHash).HasMaxLength(64);
            e.Property(x => x.Challenge).HasMaxLength(43);
            e.Property(x => x.SessionVersion).HasMaxLength(64);
            e.Property(x => x.Jti).HasMaxLength(64);
        });
        modelBuilder.Entity<ZaloPersonalPanelTokenModel>(e =>
        {
            e.ToTable("ZaloPersonalPanelTokens"); e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.DeviceId });
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.SessionVersion).HasMaxLength(64);
        });
        modelBuilder.Entity<ZaloPersonalPanelRevocationModel>(e =>
        {
            e.ToTable("ZaloPersonalPanelRevocations"); e.HasKey(x => x.UserId);
        });
        modelBuilder.Entity<ZaloPersonalPanelRevokedSessionModel>(e =>
        {
            e.ToTable("ZaloPersonalPanelRevokedSessions"); e.HasKey(x => x.Jti);
            e.Property(x => x.Jti).HasMaxLength(64);
        });

        modelBuilder.Entity<UserManagementAuditModel>(e =>
        {
            e.ToTable("UserManagementAudits");
            e.HasKey(x => x.Id);
            e.Property(x => x.ActorName).HasMaxLength(320);
            e.Property(x => x.TargetEmail).HasMaxLength(320);
            e.Property(x => x.TargetName).HasMaxLength(320);
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.RolesBefore).HasMaxLength(200);
            e.Property(x => x.RolesAfter).HasMaxLength(200);
            e.HasIndex(x => x.CreatedAt);
        });
        modelBuilder.HasCollation(PageOrdering.VietnameseCollation, "vi-VN", provider: "icu", deterministic: true);
        modelBuilder.HasCollation("ci_icu", "und-u-ks-level2", provider: "icu", deterministic: false);
        modelBuilder.ApplyConfiguration(new CrmQuickReplyConfiguration());

        modelBuilder.Entity<ZaloPersonalDeviceModel>(e =>
        {
            e.ToTable("ZaloPersonalDevices"); e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.SocialChannelId, x.RevokedAt });
            e.Property(x => x.ExtensionVersion).HasMaxLength(20);
        });
        modelBuilder.Entity<ZaloPersonalPairingCodeModel>(e =>
        {
            e.ToTable("ZaloPersonalPairingCodes"); e.HasKey(x => x.Id);
            e.Property(x => x.CodeHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.CodeHash).IsUnique();
            e.HasIndex(x => new { x.ExpiresAt, x.UsedAt });
            e.Property(x => x.Challenge).HasMaxLength(43);
        });
        modelBuilder.Entity<ZaloPersonalPairerModel>(e =>
        {
            e.ToTable("ZaloPersonalPairers");
            e.HasKey(x => x.UserId);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalAuditEntryModel>(e =>
        {
            e.ToTable("ZaloPersonalAuditEntries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Action).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.At);
        });
        modelBuilder.Entity<ZaloPersonalStaffChannelModel>(e =>
        {
            e.ToTable("ZaloPersonalStaffChannels");
            e.HasKey(x => x.SocialChannelId);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalSelectedChatModel>(e =>
        {
            e.ToTable("ZaloPersonalSelectedChats");
            e.HasKey(x => new { x.SocialChannelId, x.IsGroup, x.ThreadId });
            e.Property(x => x.ThreadId).HasMaxLength(300).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.AvatarUrl).HasMaxLength(500);
            e.HasIndex(x => new { x.SocialChannelId, x.IsGroup, x.ThreadId }).IsUnique();
        });
        modelBuilder.Entity<ZaloPersonalActiveCallStateModel>(e =>
        {
            e.ToTable("ZaloPersonalActiveCallStates");
            e.HasKey(x => x.SocialChannelId);
            e.Property(x => x.HaltReason).HasMaxLength(40);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalActiveCallModel>(e =>
        {
            e.ToTable("ZaloPersonalActiveCalls");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(16);
            e.HasIndex(x => new { x.SocialChannelId, x.Nonce }).IsUnique();
            e.HasIndex(x => new { x.SocialChannelId, x.GrantedAt });
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ZaloPersonalDeviceModel>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalPersonModel>(e =>
        {
            e.ToTable("ZaloPersonalPeople"); e.HasKey(x => x.Id);
            e.Property(x => x.ZaloUserId).HasMaxLength(30).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.SearchName).HasMaxLength(200).IsRequired();
            e.Property(x => x.AvatarUrl).HasMaxLength(500);
            e.HasIndex(x => new { x.SocialChannelId, x.ZaloUserId }).IsUnique();
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalPeopleShareModel>(e =>
        {
            e.ToTable("ZaloPersonalPeopleShares"); e.HasKey(x => x.SocialChannelId);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalSendAttemptModel>(e =>
        {
            e.ToTable("ZaloPersonalSendAttempts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            e.Property(x => x.StaffName).HasMaxLength(300).IsRequired();
            e.Property(x => x.ResolvedByName).HasMaxLength(300);
            e.Property(x => x.Reason).HasMaxLength(40);
            e.Property(x => x.ZaloMessageId).HasMaxLength(30);
            e.HasIndex(x => new { x.SocialChannelId, x.RequestId }).IsUnique();
            e.HasIndex(x => new { x.SocialChannelId, x.Nonce }).IsUnique().HasFilter("\"Nonce\" IS NOT NULL");
            e.HasIndex(x => new { x.SocialChannelId, x.ClientMessageId }).IsUnique();
            // Mỗi tài khoản tối đa một lượt "đã nhận", mỗi hội thoại tối đa một lượt đang mở.
            e.HasIndex(x => x.SocialChannelId).IsUnique().HasFilter("\"Status\" = 1");
            e.HasIndex(x => x.PageConversationId).IsUnique().HasFilter("\"IsOpen\"");
            e.HasIndex(x => x.MessageId).IsUnique().HasFilter("\"MessageId\" IS NOT NULL");
            e.HasIndex(x => x.CampaignItemId).HasFilter("\"CampaignItemId\" IS NOT NULL");
            e.HasIndex(x => new { x.SocialChannelId, x.Status, x.CreatedAt });
            // Chỉ mục lọc "IsOpen" không phủ lượt đã đóng.
            e.HasIndex(x => new { x.PageConversationId, x.CreatedAt });
            // Việc nền tìm tài khoản có lượt tới hạn: chỉ những lượt còn mở hoặc còn nội dung.
            e.HasIndex(x => new { x.SocialChannelId, x.CreatedAt }).HasFilter("\"IsOpen\" OR \"EncryptedText\" IS NOT NULL");
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
            // Restrict: không việc dọn nào được xoá mất lượt trong im lặng.
            e.HasOne<PageConversationModel>().WithMany().HasForeignKey(x => x.PageConversationId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ZaloPersonalSendImageModel>(e =>
        {
            e.ToTable("ZaloPersonalSendImages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Extension).HasMaxLength(8).IsRequired();
            e.HasIndex(x => x.AttemptId).IsUnique();
            e.HasOne<ZaloPersonalSendAttemptModel>().WithMany().HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalSendStateModel>(e =>
        {
            e.ToTable("ZaloPersonalSendStates");
            e.HasKey(x => x.SocialChannelId);
            e.Property(x => x.PauseReason).HasMaxLength(40);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalSendRefusedNonceModel>(e =>
        {
            e.ToTable("ZaloPersonalSendRefusedNonces");
            e.HasKey(x => new { x.SocialChannelId, x.Nonce });
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloCampaignModel>(e =>
        {
            e.ToTable("ZaloCampaigns");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.PauseReason).HasMaxLength(40);
            e.Property(x => x.PausedByName).HasMaxLength(200);
            e.Property(x => x.Template).HasColumnType("text").IsRequired();
            e.Property(x => x.FallbackName).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.CreatorUserId, x.RequestId }).IsUnique();
            e.HasIndex(x => new { x.SocialChannelId, x.Status });
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloCampaignItemModel>(e =>
        {
            e.ToTable("ZaloCampaignItems");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Reason).HasMaxLength(40);
            e.HasIndex(x => new { x.CampaignId, x.PageConversationId }).IsUnique();
            e.HasIndex(x => new { x.SocialChannelId, x.Status });
            e.HasOne<ZaloCampaignModel>().WithMany().HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloCampaignImageModel>(e =>
        {
            e.ToTable("ZaloCampaignImages");
            e.HasKey(x => x.CampaignId);
            e.Property(x => x.Extension).HasMaxLength(8).IsRequired();
            e.HasOne<ZaloCampaignModel>().WithOne().HasForeignKey<ZaloCampaignImageModel>(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalHandoffModel>(e =>
        {
            e.ToTable("ZaloPersonalHandoffs");
            e.HasKey(x => x.DeviceId);
            e.Property(x => x.HaltReason).HasMaxLength(40);
            e.HasOne<ZaloPersonalDeviceModel>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalPurgeJobModel>(e =>
        {
            e.ToTable("ZaloPersonalPurgeJobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.Property(x => x.LastErrorCode).HasMaxLength(120);
            e.HasIndex(x => new { x.SocialChannelId, x.Status });
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            // Một kênh có tối đa một lần xoá chưa xong: bấm hai lần hay hai người bấm cùng lúc vẫn chỉ một job.
            e.HasIndex(x => x.SocialChannelId).IsUnique().HasFilter("\"Status\" <> 'xong'")
                .HasDatabaseName("IX_ZaloPersonalPurgeJobs_OneOpenPerChannel");
            // Mặc định ở DB dành cho job của bản cũ: phạm vi "lich-su", không ghi dấu vết.
            e.Property(x => x.Scope).HasMaxLength(16).IsRequired().HasDefaultValue(ZaloPersonalPurgeScope.History);
            e.Property(x => x.CustomersDeleted).HasDefaultValue(0);
            e.Property(x => x.TracksCustomers).HasDefaultValue(false);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalPurgeTraceModel>(e =>
        {
            e.ToTable("ZaloPersonalPurgeTraces");
            e.HasKey(x => new { x.SocialChannelId, x.Kind, x.RefId });
            e.Property(x => x.Kind).HasMaxLength(8).IsRequired();
            e.HasIndex(x => new { x.Kind, x.RefId });
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ZaloPersonalProfileModel>(e =>
        {
            e.ToTable("ZaloPersonalProfiles");
            e.HasKey(x => x.SocialChannelId);
            e.Property(x => x.AvatarUrl).HasMaxLength(500);
            e.Property(x => x.PhoneStatus).HasMaxLength(16);
            e.Property(x => x.PhoneE164).HasMaxLength(20);
            e.HasOne<SocialChannelModel>().WithMany().HasForeignKey(x => x.SocialChannelId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.HasDbFunction(typeof(AppDbContext).GetMethod(nameof(ViLower), [typeof(string)])!)
            .HasName("lower").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(VietnameseDbFunctions).GetMethod(nameof(VietnameseDbFunctions.ViLower), [typeof(string)])!)
            .HasName("lower").IsBuiltIn();

        modelBuilder.Entity<CategoryModel>(e =>
        {
            e.ToTable("Categories");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasIndex(x => x.ParentCategoryId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Slug).HasMaxLength(200);
        });

        modelBuilder.Entity<MediaFolderModel>(e =>
        {
            e.ToTable("MediaFolders");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ParentFolderId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.IsDeleted);
            // Một Page chỉ một folder "Ảnh AI" active ngay dưới folder gốc.
            e.HasIndex(x => new { x.SocialChannelId, x.ParentFolderId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false AND \"ParentFolderId\" IS NOT NULL AND \"Name\" = 'Ảnh AI'")
                .HasDatabaseName("IX_MediaFolders_OneActiveAiFolder");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(500);
        });

        modelBuilder.Entity<MediaCaptionJobModel>(e =>
        {
            e.ToTable("MediaCaptionJobs");
            e.HasKey(x => x.Id);
            // Partial unique index: một folder chỉ có một job đang chờ/chạy;
            // lịch sử Completed vẫn được giữ để ListRecentAsync hiển thị.
            e.HasIndex(x => x.FolderId).IsUnique().HasFilter("\"IsDeleted\" = false AND \"Status\" IN (0, 1)");
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.FolderName).HasMaxLength(200);
        });

        modelBuilder.Entity<MediaCaptionJobItemModel>(e =>
        {
            e.ToTable("MediaCaptionJobItems");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.JobId, x.Status });
            e.HasIndex(x => x.MediaAssetId);
            e.Property(x => x.FileName).HasMaxLength(500);
            e.Property(x => x.Error).HasMaxLength(500);
        });

        modelBuilder.Entity<PromptTemplateModel>(e =>
        {
            e.ToTable("PromptTemplates");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TemplateType);
            e.HasIndex(x => x.IsDefault);
            e.HasIndex(x => x.IsActive);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Body).HasColumnType("text");
            e.Property(x => x.TextBody).HasColumnType("text");
            e.Property(x => x.ImageBody).HasColumnType("text");
        });

        modelBuilder.Entity<SocialChannelModel>(e =>
        {
            e.ToTable("SocialChannels");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Platform);
            e.HasIndex(x => x.ChannelType);
            e.HasIndex(x => x.SocialConnectionId);
            e.HasIndex(x => new { x.Platform, x.ExternalPageId }).IsUnique()
                .HasFilter("\"Platform\" = 6 AND \"IsDeleted\" = false")
                .HasDatabaseName("IX_SocialChannels_ActiveZaloOaId");
            e.HasIndex(x => x.IsActive);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.PageName).HasMaxLength(300);
            e.Property(x => x.ExternalPageId).HasMaxLength(200);
            e.Property(x => x.AccessToken).HasColumnType("text");
            e.Property(x => x.RefreshToken).HasColumnType("text");
        });

        // Nhóm kênh — không FK constraint; unique tên/cặp member enforce ở repo + index.
        modelBuilder.Entity<ChannelGroupModel>(e =>
        {
            e.ToTable("ChannelGroups");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(500);
        });

        modelBuilder.Entity<ChannelGroupMemberModel>(e =>
        {
            e.ToTable("ChannelGroupMembers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ChannelGroupId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.ChannelGroupId, x.SocialChannelId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false")
                .HasDatabaseName("IX_ChannelGroupMembers_Group_Channel_Active");
        });

        modelBuilder.Entity<SocialConnectionModel>(e =>
        {
            e.ToTable("SocialConnections");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Provider);
            e.HasIndex(x => new { x.Provider, x.ExternalUserId });
            e.HasIndex(x => x.IsActive);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.ExternalUserId).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(300);
            e.Property(x => x.AvatarUrl).HasMaxLength(1000);
            e.Property(x => x.Scopes).HasColumnType("text");
        });

        modelBuilder.Entity<ZaloOaOAuthStateModel>(e =>
        {
            e.ToTable("ZaloOaOAuthStates");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StateHash).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
            e.Property(x => x.StateHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.BrowserBindingHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.EncryptedCodeVerifier).HasColumnType("text").IsRequired();
        });
        modelBuilder.Entity<ZaloOaTokenModel>(e =>
        {
            e.ToTable("ZaloOaTokens");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialChannelId).IsUnique();
            e.HasIndex(x => new { x.NeedsReconnect, x.AccessTokenExpiresAt, x.NextRefreshAttemptAt });
            e.Property(x => x.EncryptedAccessToken).HasColumnType("text").IsRequired();
            e.Property(x => x.EncryptedRefreshToken).HasColumnType("text").IsRequired();
        });

        modelBuilder.Entity<PageContextModel>(e =>
        {
            e.ToTable("PageContexts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.LogoMediaId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.BrandName).HasMaxLength(300);
            e.Property(x => x.CtaText).HasMaxLength(500);
            e.Property(x => x.CtaUrl).HasMaxLength(1000);
            e.Property(x => x.Hotline).HasMaxLength(50);
            e.Property(x => x.Website).HasMaxLength(500);
            e.Property(x => x.BrandColors).HasMaxLength(200);
            e.Property(x => x.ToneOfVoice).HasColumnType("text");
            e.Property(x => x.PromptTemplateText).HasColumnType("text");
            e.Property(x => x.PromptTemplateImage).HasColumnType("text");
        });

        // FULLMEDIA t2 — lưu đệm mô tả Vision; không FK.
        modelBuilder.Entity<Backend.Modules.Campaign.FullMedia.MediaVisionProfileModel>(e =>
        {
            e.ToTable("MediaVisionProfiles");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.MediaAssetId, x.FileHash, x.Pass })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
            e.HasIndex(x => x.MediaAssetId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.FileHash).HasMaxLength(64);
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.DescriptionJson).HasColumnType("text");
        });

        // Chiến dịch — không FK constraint; JSON lịch + junction kênh/nhóm.
        modelBuilder.Entity<CampaignModel>(e =>
        {
            e.ToTable("Campaigns");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.CreatedByUserId);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.WeekdaysJson).HasColumnType("text");
            e.Property(x => x.PublishTimesJson).HasColumnType("text");
        });

        modelBuilder.Entity<CampaignChannelModel>(e =>
        {
            e.ToTable("CampaignChannels");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CampaignId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.CampaignId, x.SocialChannelId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false")
                .HasDatabaseName("IX_CampaignChannels_Campaign_Channel_Active");
        });

        modelBuilder.Entity<CampaignChannelGroupModel>(e =>
        {
            e.ToTable("CampaignChannelGroups");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CampaignId);
            e.HasIndex(x => x.ChannelGroupId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.CampaignId, x.ChannelGroupId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false")
                .HasDatabaseName("IX_CampaignChannelGroups_Campaign_Group_Active");
        });

        modelBuilder.Entity<Backend.Modules.Campaign.FullMedia.CampaignMediaEvaluationModel>(e =>
        {
            e.ToTable("CampaignMediaEvaluations");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CampaignId, x.MediaAssetId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false")
                .HasDatabaseName("IX_CampaignMediaEvaluations_Campaign_Media_Active");
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.ReasonCode).HasMaxLength(100);
            e.Property(x => x.InputHash).HasMaxLength(64);
            e.Property(x => x.CostUsd).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Backend.Modules.Campaign.FullMedia.CampaignMediaScoreModel>(e =>
        {
            e.ToTable("CampaignMediaScores");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CampaignId, x.MediaAssetId, x.SocialChannelId, x.Pass })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false")
                .HasDatabaseName("IX_CampaignMediaScores_Campaign_Media_Channel_Pass_Active");
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.CostUsd).HasPrecision(18, 6);
            e.Property(x => x.ProfileHash).HasMaxLength(64);
        });

        modelBuilder.Entity<PostModel>(e =>
        {
            e.ToTable("Posts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.CategoryId);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.ScheduledPublishAt);
            e.HasIndex(x => x.BatchId);
            e.HasIndex(x => x.CampaignId);
            e.HasIndex(x => x.IsDeleted);
            // Idempotent khe chiến dịch — chỉ khi CampaignId có giá trị.
            e.HasIndex(x => new { x.CampaignId, x.SocialChannelId, x.CampaignSlotAt })
                .IsUnique()
                .HasFilter("\"CampaignId\" IS NOT NULL")
                .HasDatabaseName("IX_Posts_Campaign_Channel_Slot");
            e.Property(x => x.Title).HasMaxLength(500);
            e.Property(x => x.Content).HasColumnType("text");
            e.Property(x => x.ExternalPostId).HasMaxLength(500);
            e.Property(x => x.PublishedUrl).HasMaxLength(1000);
            e.Property(x => x.GenerationError).HasColumnType("text");
            e.Property(x => x.RejectionReason).HasColumnType("text");
            e.Property(x => x.ApprovedBy).HasMaxLength(200);
            e.Property(x => x.ScheduleTimezone).HasMaxLength(100);
        });

        modelBuilder.Entity<MediaAssetModel>(e =>
        {
            e.ToTable("MediaAssets");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Source);
            e.HasIndex(x => x.CategoryId);
            e.HasIndex(x => x.FolderId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.CategoryIds).HasColumnType("text");
            e.Property(x => x.FileName).HasMaxLength(500);
            e.Property(x => x.OriginalFileName).HasMaxLength(500);
            e.Property(x => x.StoragePath).HasMaxLength(1000);
            e.Property(x => x.PublicUrl).HasMaxLength(1000);
            e.Property(x => x.MimeType).HasMaxLength(100);
            e.Property(x => x.AltText).HasMaxLength(500);
            e.Property(x => x.Description).HasColumnType("text");
            e.Property(x => x.Tags).HasColumnType("text");
            e.Property(x => x.GoogleDriveFileId).HasMaxLength(200);
            // PostgreSQL coi mỗi NULL là khác biệt trong chỉ mục UNIQUE, nên upload/AI/overlay
            // (GoogleDriveFileId=null) không đụng ràng buộc — chỉ chặn trùng file Drive thật.
            e.HasIndex(x => x.GoogleDriveFileId).IsUnique();
        });

        modelBuilder.Entity<PostMediaModel>(e =>
        {
            e.ToTable("PostMedias");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PostId, x.MediaId });
            e.HasIndex(x => x.PostId);
            e.HasIndex(x => x.MediaId);
        });

        modelBuilder.Entity<MusicTrackModel>(e =>
        {
            e.ToTable("MusicTracks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.DisplayName).HasMaxLength(300);
            e.Property(x => x.FileName).HasMaxLength(500);
            e.Property(x => x.StoragePath).HasMaxLength(1000);
            e.Property(x => x.MimeType).HasMaxLength(100);
        });

        modelBuilder.Entity<GenerationJobModel>(e =>
        {
            e.ToTable("GenerationJobs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PostId);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.JobType);
            e.HasIndex(x => x.ScheduledAt);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.IdempotencyKey);
            e.Property(x => x.InputPayload).HasColumnType("text");
            e.Property(x => x.OutputPayload).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.ErrorCode).HasMaxLength(100);
        });

        modelBuilder.Entity<PublishLogModel>(e =>
        {
            e.ToTable("PublishLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PostId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => x.IdempotencyKey);
            e.Property(x => x.ExternalPostId).HasMaxLength(500);
            e.Property(x => x.PublishedUrl).HasMaxLength(1000);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.ErrorCode).HasMaxLength(100);
            e.Property(x => x.RequestPayload).HasColumnType("text");
            e.Property(x => x.ResponsePayload).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
        });

        modelBuilder.Entity<MediaEmbeddingModel>(e =>
        {
            e.ToTable("MediaEmbeddings");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.MediaAssetId).IsUnique();
            e.Property(x => x.ModelName).HasMaxLength(200);
            e.Property(x => x.Embedding).HasColumnType("bytea");
            e.Property(x => x.SourceText).HasColumnType("text");
        });

        modelBuilder.Entity<ApiLogModel>(e =>
        {
            e.ToTable("ApiLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => x.Endpoint);
            e.Property(x => x.Endpoint).HasMaxLength(500);
            e.Property(x => x.Controller).HasMaxLength(200);
            e.Property(x => x.Action).HasMaxLength(200);
            e.Property(x => x.HttpMethod).HasMaxLength(20);
            e.Property(x => x.RequestPayload).HasColumnType("text");
            e.Property(x => x.ResponsePayload).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
        });

        modelBuilder.Entity<SocialPostModel>(e =>
        {
            e.ToTable("SocialPosts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.Platform);
            e.HasIndex(x => x.LocalPostId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.SocialChannelId, x.ExternalPostId });
            e.Property(x => x.ExternalPostId).HasMaxLength(200);
            e.Property(x => x.PermalinkUrl).HasMaxLength(1000);
            e.Property(x => x.Message).HasColumnType("text");
            e.Property(x => x.SyncCursor).HasMaxLength(500);
            // Dashboard sắp bài theo tương tác giảm dần để lấy "bài tốt nhất" — không có chỉ mục
            // thì mỗi lần mở là quét toàn bảng.
            e.HasIndex(x => x.PostedAt);
        });

        modelBuilder.Entity<Backend.Modules.PageMetrics.ChannelMetricDailyModel>(e =>
        {
            e.ToTable("ChannelMetricDaily");
            e.HasKey(x => x.Id);
            // Mỗi page mỗi ngày ĐÚNG một dòng. Ràng buộc ở tầng CSDL chứ không chỉ trong code:
            // worker có thể chạy lại sau khi lỗi giữa chừng, và hai dòng cùng ngày sẽ làm biểu đồ
            // xu hướng nhảy gấp đôi mà nhìn số tổng vẫn thấy hợp lý.
            e.HasIndex(x => new { x.SocialChannelId, x.Date }).IsUnique();
            e.HasIndex(x => x.Date);
            e.Property(x => x.SyncError).HasMaxLength(500);
        });

        modelBuilder.Entity<SocialCommentModel>(e =>
        {
            e.ToTable("SocialComments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.SocialPostId);
            e.HasIndex(x => x.Platform);
            e.HasIndex(x => x.InboxStatus);
            e.HasIndex(x => x.ParentCommentId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.SocialChannelId, x.ExternalCommentId });
            e.Property(x => x.ExternalCommentId).HasMaxLength(200);
            e.Property(x => x.ParentExternalCommentId).HasMaxLength(200);
            e.Property(x => x.AuthorExternalId).HasMaxLength(200);
            e.Property(x => x.AuthorName).HasMaxLength(300);
            e.Property(x => x.AuthorUsername).HasMaxLength(200);
            e.Property(x => x.PermalinkUrl).HasMaxLength(1000);
            e.Property(x => x.AssignedTo).HasMaxLength(200);
            e.HasIndex(x => x.AssignedUserId);
            e.HasIndex(x => x.LastReadAtUtc);
            e.Property(x => x.Message).HasColumnType("text");
            e.Property(x => x.InternalNote).HasColumnType("text");
        });

        modelBuilder.Entity<CommentActionLogModel>(e =>
        {
            e.ToTable("CommentActionLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialCommentId);
            e.HasIndex(x => x.ActionType);
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.ActorUserName).HasMaxLength(200);
            e.Property(x => x.ExternalResultId).HasMaxLength(200);
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
        });

        modelBuilder.Entity<WebhookEventModel>(e =>
        {
            e.ToTable("WebhookEvents");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.EventKey);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Platform);
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.EventKey).HasMaxLength(500);
            e.Property(x => x.ObjectId).HasMaxLength(200);
            e.Property(x => x.Verb).HasMaxLength(50);
            e.Property(x => x.Item).HasMaxLength(50);
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
        });

        modelBuilder.Entity<PageConversationModel>(e =>
        {
            e.ToTable("PageConversations");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.ExternalConversationId);
            e.HasIndex(x => new { x.SocialChannelId, x.ParticipantExternalId });
            e.HasIndex(x => new { x.SocialChannelId, x.ExternalConversationId })
                .IsUnique().HasDatabaseName("IX_PageConversations_ZaloUniqueExternalConversation")
                .HasFilter("\"ExternalConversationId\" LIKE 'zalo-%' AND \"IsDeleted\" = false");
            e.HasIndex(x => x.InboxStatus);
            e.HasIndex(x => x.LastMessageAt);
            e.HasIndex(x => x.LastReadAtUtc);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.ExternalConversationId).HasMaxLength(300);
            e.Property(x => x.GroupName).HasMaxLength(300);
            e.Property(x => x.ProfileFetchedAt);
            e.Property(x => x.ParticipantExternalId).HasMaxLength(200);
            e.Property(x => x.ParticipantName).HasMaxLength(300);
            e.Property(x => x.ParticipantAvatarUrl).HasMaxLength(1000);
            e.Property(x => x.Snippet).HasColumnType("text");
            e.Property(x => x.AssignedTo).HasMaxLength(200);
            e.HasIndex(x => x.AssignedUserId);
            e.Property(x => x.InternalNote).HasColumnType("text");
        });

        modelBuilder.Entity<PageMessageModel>(e =>
        {
            e.ToTable("PageMessages");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PageConversationId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => new { x.SocialChannelId, x.ExternalMessageId });
            e.HasIndex(x => new { x.SocialChannelId, x.ExternalMessageId }, "IX_PageMessages_ZaloUniqueExternalMessage").IsUnique()
                .HasFilter("\"Platform\" = 6 AND \"IsDeleted\" = false")
                .HasDatabaseName("IX_PageMessages_ZaloUniqueExternalMessage");
            e.HasIndex(x => x.SentAt);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.ExternalMessageId).HasMaxLength(500);
            e.Property(x => x.QuotedExternalMessageId).HasMaxLength(500);
            e.Property(x => x.SenderExternalId).HasMaxLength(200);
            e.Property(x => x.SenderName).HasMaxLength(300);
            e.Property(x => x.RecipientExternalId).HasMaxLength(200);
            e.Property(x => x.Text).HasColumnType("text");
            e.Property(x => x.AttachmentsJson).HasColumnType("text");
        });

        modelBuilder.Entity<ZaloOaOutboundAttemptModel>(e =>
        {
            e.ToTable("ZaloOaOutboundAttempts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PageConversationId, "IX_ZaloOaOutboundAttempts_Open").IsUnique()
                .HasFilter("\"Status\" IN (0, 3)");
            e.HasIndex(x => new { x.PageConversationId, x.ClientRequestId }).IsUnique()
                .HasFilter("\"ClientRequestId\" IS NOT NULL");
            e.HasIndex(x => new { x.SocialChannelId, x.ProviderMessageId }).IsUnique()
                .HasFilter("\"ProviderMessageId\" IS NOT NULL");
            e.HasIndex(x => new { x.Status, x.StartedAt });
            e.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.EncryptedContent).HasColumnType("text");
            e.Property(x => x.ProviderMessageId).HasMaxLength(500);
            e.Property(x => x.QuotedExternalMessageId).HasMaxLength(500);
            e.Property(x => x.ResultCode).HasMaxLength(100);
        });

        modelBuilder.Entity<ZaloOaWebhookEventModel>(e =>
        {
            e.ToTable("ZaloOaWebhookEvents");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.DeduplicationKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
            e.HasIndex(x => new { x.ConversationKey, x.CreatedAt, x.Id });
            e.HasIndex(x => x.PayloadExpiresAt);
            e.Property(x => x.OaExternalId).HasMaxLength(200);
            e.Property(x => x.EventName).HasMaxLength(100);
            e.Property(x => x.DeduplicationKey).HasMaxLength(64);
            e.Property(x => x.ConversationKey).HasMaxLength(64);
            e.Property(x => x.EncryptedPayload).HasColumnType("text");
            e.Property(x => x.FailureCode).HasMaxLength(100);
        });

        modelBuilder.Entity<ZaloOaGroupMemberModel>(e =>
        {
            e.ToTable("ZaloOaGroupMembers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PageConversationId, x.UserExternalId }).IsUnique();
            e.HasIndex(x => x.UserExternalId);
            e.Property(x => x.UserExternalId).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(300);
            e.Property(x => x.AvatarUrl).HasMaxLength(1000);
        });

        modelBuilder.Entity<ZaloOaVerifiedInteractionModel>(e =>
        {
            e.ToTable("ZaloOaVerifiedInteractions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.OaExternalId, x.UserExternalId, x.Kind }).IsUnique();
            e.Property(x => x.OaExternalId).HasMaxLength(200);
            e.Property(x => x.UserExternalId).HasMaxLength(200);
        });

        modelBuilder.Entity<MessageActionLogModel>(e =>
        {
            e.ToTable("MessageActionLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PageConversationId);
            e.HasIndex(x => x.ActionType);
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.ActorUserName).HasMaxLength(200);
            e.Property(x => x.ExternalResultId).HasMaxLength(500);
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.ErrorMessage).HasColumnType("text");
        });

        modelBuilder.Entity<FriendInviteBatchModel>(e =>
        {
            e.ToTable("FriendInviteBatches");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.CreatedByName).HasMaxLength(200);
            e.Property(x => x.PauseReason).HasMaxLength(100);
            e.HasIndex(x => x.ClientRequestId).IsUnique();
            e.HasIndex(x => x.SocialChannelId).IsUnique().HasFilter("\"Status\" IN ('running', 'paused')");
        });
        modelBuilder.Entity<FriendInviteItemModel>(e =>
        {
            e.ToTable("FriendInviteItems", t => t.HasCheckConstraint("CK_FriendInviteItems_Person",
                "(\"CrmCustomerId\" IS NOT NULL AND \"PhoneE164\" IS NOT NULL AND \"GroupThreadId\" IS NULL) OR "
                + "(\"CrmCustomerId\" IS NULL AND \"PhoneE164\" IS NULL AND \"PeerId\" IS NOT NULL AND \"GroupThreadId\" IS NOT NULL)"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.PhoneE164).HasMaxLength(16);
            e.Property(x => x.MemberName).HasMaxLength(300);
            e.Property(x => x.GroupThreadId).HasMaxLength(200);
            e.Property(x => x.Message).HasMaxLength(150);
            e.Property(x => x.PeerId).HasMaxLength(30);
            e.HasIndex(x => new { x.BatchId, x.Position });
            e.HasIndex(x => x.CrmCustomerId);
        });
        modelBuilder.Entity<FriendInviteMarkModel>(e =>
        {
            e.ToTable("FriendInviteMarks");
            e.HasKey(x => x.PhoneE164);
            e.Property(x => x.PhoneE164).HasMaxLength(16);
            e.Property(x => x.PeerId).HasMaxLength(30);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => new { x.SocialChannelId, x.PeerId }).IsUnique().HasFilter("\"PeerId\" IS NOT NULL");
        });
        modelBuilder.Entity<FriendInviteMemberMarkModel>(e =>
        {
            e.ToTable("FriendInviteMemberMarks");
            e.HasKey(x => new { x.SocialChannelId, x.PeerId });
            e.Property(x => x.PeerId).HasMaxLength(30);
        });

        modelBuilder.Entity<CrmTagModel>(e =>
        {
            e.ToTable("CrmTags");
            e.Property(x => x.SystemKey).HasMaxLength(100);
            e.HasIndex(x => x.SystemKey).IsUnique().HasFilter("\"SystemKey\" IS NOT NULL");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Color).HasMaxLength(16);
        });

        modelBuilder.Entity<CrmTagLinkModel>(e =>
        {
            e.ToTable("CrmTagLinks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmTagId);
            e.HasIndex(x => new { x.TargetType, x.TargetId });
            e.HasIndex(x => new { x.CrmTagId, x.TargetType, x.TargetId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
            e.HasIndex(x => x.IsDeleted);
        });

        modelBuilder.Entity<CrmAutoAssignSettingsModel>(e =>
        {
            e.ToTable("CrmAutoAssignSettings");
            e.HasKey(x => x.Id);
            e.Property(x => x.IsEnabled).HasDefaultValue(false);
            e.Property(x => x.AssigneeUserIdsJson).HasColumnType("text");
            e.HasData(new CrmAutoAssignSettingsModel
            {
                Id = CrmAutoAssignSettingsModel.SingletonId,
                IsEnabled = false,
                AssigneeUserIdsJson = "[]",
                NextIndex = 0,
                CreatedAt = new DateTime(2026, 10, 7, 0, 0, 0, DateTimeKind.Utc)
            });
        });

        modelBuilder.Entity<CrmCustomerModel>(e =>
        {
            e.ToTable("CrmCustomers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.PhoneE164);
            e.HasIndex(x => x.DisplayName);
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.PhoneE164).HasMaxLength(20);
        });

        modelBuilder.Entity<CrmCustomerIdentityModel>(e =>
        {
            e.ToTable("CrmCustomerIdentities");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.SocialChannelId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => new { x.Platform, x.SocialChannelId, x.ExternalId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
            e.Property(x => x.ExternalId).HasMaxLength(128);
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.AvatarUrl).HasMaxLength(500);
        });

        modelBuilder.Entity<CrmCustomerNoteModel>(e =>
        {
            e.ToTable("CrmCustomerNotes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.CrmOpportunityId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Body).HasColumnType("text");
        });

        modelBuilder.Entity<CrmCustomerReminderModel>(e =>
        {
            e.ToTable("CrmCustomerReminders");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.AssigneeUserId);
            e.HasIndex(x => x.CrmOpportunityId);
            e.HasIndex(x => x.DueAtUtc);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.NotifiedAtUtc);
            e.Property(x => x.Title).HasMaxLength(300);
        });

        modelBuilder.Entity<CrmCustomerTagLinkModel>(e =>
        {
            e.ToTable("CrmCustomerTagLinks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.CrmTagId);
            e.HasIndex(x => new { x.CrmCustomerId, x.CrmTagId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
            e.HasIndex(x => x.IsDeleted);
        });

        modelBuilder.Entity<CrmCustomerPhoneSuggestionModel>(e =>
        {
            e.ToTable("CrmCustomerPhoneSuggestions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.PhoneE164);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.PhoneE164).HasMaxLength(20);
            e.Property(x => x.RawMatched).HasMaxLength(40);
            e.Property(x => x.DeletedByStaff).HasDefaultValue(false);
            // Xoá lịch sử Zalo cá nhân gỡ nguồn tin theo danh sách Id tin; không có chỉ số thì mỗi lô quét cả bảng.
            e.HasIndex(x => x.SourceMessageId);
        });

        modelBuilder.Entity<CrmCustomerActionLogModel>(e =>
        {
            e.ToTable("CrmCustomerActionLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.ActionType);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.ActionType).HasMaxLength(64);
            e.Property(x => x.ActorUserName).HasMaxLength(200);
            e.Property(x => x.PayloadJson).HasColumnType("text");
        });

        modelBuilder.Entity<CrmCustomerMergeRecordModel>(e =>
        {
            e.ToTable("CrmCustomerMergeRecords");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.KeptCustomerId);
            e.HasIndex(x => x.MergedCustomerId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.SnapshotJson).HasColumnType("text");
        });

        modelBuilder.Entity<Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel>(e =>
        {
            e.ToTable("CrmOpportunityStages");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.SortOrder);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Color).HasMaxLength(32);
            e.HasData(
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.Moi,
                    Name = "Mới",
                    Color = "#3B82F6",
                    SortOrder = 1,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Open,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                },
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.DuDieuKien,
                    Name = "Đủ điều kiện",
                    Color = "#8B5CF6",
                    SortOrder = 2,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Open,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                },
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.BamDuoi,
                    Name = "Bám đuổi",
                    Color = "#F59E0B",
                    SortOrder = 3,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Open,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                },
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.DamPhanChot,
                    Name = "Đàm phán chốt",
                    Color = "#10B981",
                    SortOrder = 4,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Open,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                },
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.DaMua,
                    Name = "Đã mua",
                    Color = "#059669",
                    SortOrder = 5,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Won,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                },
                new Backend.Modules.Crm.Opportunities.CrmOpportunityStageModel
                {
                    Id = Backend.Modules.Crm.Opportunities.CrmOpportunityStageIds.ThatBai,
                    Name = "Thất bại",
                    Color = "#EF4444",
                    SortOrder = 6,
                    Kind = Backend.Modules.Crm.Opportunities.CrmOpportunityStageKind.Lost,
                    CreatedAt = new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBy = "seed"
                });
        });

        modelBuilder.Entity<Backend.Modules.Crm.Opportunities.CrmOpportunityModel>(e =>
        {
            e.ToTable("CrmOpportunities");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.StageId, x.IsDeleted });
            e.HasIndex(x => x.AssigneeUserId);
            e.HasIndex(x => x.CrmCustomerId);
            e.HasIndex(x => x.IsDeleted);
            e.HasIndex(x => x.LastActivityAtUtc);
            e.HasIndex(x => x.PageConversationId)
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false AND \"IsArchived\" = false AND \"Status\" = 1 AND \"PageConversationId\" IS NOT NULL");
            e.HasIndex(x => x.SocialCommentId)
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false AND \"IsArchived\" = false AND \"Status\" = 1 AND \"SocialCommentId\" IS NOT NULL");
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.AssignedTo).HasMaxLength(200);
            e.Property(x => x.LostReason).HasMaxLength(500);
            e.Property(x => x.ExpectedValue).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Backend.Modules.Crm.ScheduledMessages.CrmScheduledMessageModel>(e =>
        {
            e.ToTable("CrmScheduledMessages");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PageConversationId, x.Status });
            e.HasIndex(x => new { x.Status, x.ScheduledAtUtc });
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Text).HasMaxLength(2000);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.Property(x => x.SentMessageId).HasMaxLength(200);
        });

        modelBuilder.Entity<Backend.Modules.Crm.Opportunities.CrmOpportunityWatcherModel>(e =>
        {
            e.ToTable("CrmOpportunityWatchers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OpportunityId);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.OpportunityId, x.UserId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
            e.HasIndex(x => x.IsDeleted);
        });

        modelBuilder.Entity<GoogleDriveSyncStateModel>(e =>
        {
            e.ToTable("GoogleDriveSyncState");
            e.HasKey(x => x.Id);
            e.Property(x => x.IsEnabled).HasDefaultValue(true);
            e.Property(x => x.UpdatedByUserName).HasMaxLength(200);
            e.Property(x => x.PageToken).HasMaxLength(1000);
            e.HasData(new GoogleDriveSyncStateModel
            {
                Id = GoogleDriveSyncStateModel.SingletonId,
                IsEnabled = true,
                CreatedAt = new DateTime(2026, 9, 28, 0, 0, 0, DateTimeKind.Utc)
            });
        });

        modelBuilder.Entity<GoogleDriveImportFailureModel>(e =>
        {
            e.ToTable("GoogleDriveImportFailures");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.GoogleDriveFileId).IsUnique();
            e.HasIndex(x => x.AttemptCount);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.GoogleDriveFileId).HasMaxLength(200);
            e.Property(x => x.FileName).HasMaxLength(500);
            e.Property(x => x.MimeType).HasMaxLength(100);
            e.Property(x => x.LastError).HasColumnType("text");
            e.Property(x => x.DriveParentId).HasMaxLength(200);
        });

        modelBuilder.Entity<GoogleDriveKnownFolderModel>(e =>
        {
            e.ToTable("GoogleDriveKnownFolders");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.FolderId).IsUnique();
            e.HasIndex(x => x.MediaFolderId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.FolderId).HasMaxLength(200);
            e.Property(x => x.DriveParentId).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(500);
        });

        modelBuilder.Entity<Backend.Modules.Notification.AppNotificationModel>(e =>
        {
            e.ToTable("AppNotifications");
            e.HasKey(x => x.Id);
            // Chuông chỉ hỏi hai câu: 30 dòng mới nhất, và đếm số chưa đọc. Hai index này
            // phục vụ đúng hai câu đó, không thêm gì.
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => x.ReadAt);
            e.Property(x => x.Actor).HasMaxLength(100);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Message).HasColumnType("text");
            e.Property(x => x.LinkUrl).HasMaxLength(500);
        });

        modelBuilder.Entity<ShortLinkModel>(e =>
        {
            e.ToTable("ShortLinks");
            e.HasKey(x => x.Id);
            // Tra cứu theo Code chạy trên MỌI lượt bấm của độc giả nên phải có index.
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.PostId);
            e.HasIndex(x => x.IsDeleted);
            e.Property(x => x.Code).HasMaxLength(16);
            e.Property(x => x.TargetUrl).HasMaxLength(1000);
        });

    }
}
