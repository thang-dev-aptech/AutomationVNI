using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.ApiLog;
using Backend.Modules.Campaign.FullMedia;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.ScheduledMessages;
using Backend.Modules.Crm.Tags;
using Backend.Modules.GenerationJob;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaCaption;
using Backend.Modules.MediaFolder;
using Backend.Modules.PageContext;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMetrics;
using Backend.Modules.Post;
using Backend.Modules.PromptTemplate;
using Backend.Modules.PublishLog;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialComment;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Data;

public interface IAppDbContext
{
    DbSet<ZaloPersonalPanelGrantModel> ZaloPersonalPanelGrants { get; }
    DbSet<ZaloPersonalPanelTokenModel> ZaloPersonalPanelTokens { get; }
    DbSet<ZaloPersonalPanelRevocationModel> ZaloPersonalPanelRevocations { get; }
    DbSet<ZaloPersonalPanelRevokedSessionModel> ZaloPersonalPanelRevokedSessions { get; }
    DbSet<ApiLogModel> ApiLogs { get; }
    DbSet<ChannelMetricDailyModel> ChannelMetricDaily { get; }
    DbSet<CrmCustomerActionLogModel> CrmCustomerActionLogs { get; }
    DbSet<CrmCustomerIdentityModel> CrmCustomerIdentities { get; }
    DbSet<CrmCustomerMergeRecordModel> CrmCustomerMergeRecords { get; }
    DbSet<CrmCustomerNoteModel> CrmCustomerNotes { get; }
    DbSet<CrmCustomerPhoneSuggestionModel> CrmCustomerPhoneSuggestions { get; }
    DbSet<CrmCustomerReminderModel> CrmCustomerReminders { get; }
    DbSet<CrmCustomerTagLinkModel> CrmCustomerTagLinks { get; }
    DbSet<CrmCustomerModel> CrmCustomers { get; }
    DbSet<CrmOpportunityModel> CrmOpportunities { get; }
    DbSet<CrmOpportunityStageModel> CrmOpportunityStages { get; }
    DbSet<CrmScheduledMessageModel> CrmScheduledMessages { get; }
    DbSet<CrmTagLinkModel> CrmTagLinks { get; }
    DbSet<CrmTagModel> CrmTags { get; }
    DbSet<FriendInviteBatchModel> FriendInviteBatches { get; }
    DbSet<FriendInviteItemModel> FriendInviteItems { get; }
    DbSet<FriendInviteMarkModel> FriendInviteMarks { get; }
    DbSet<FriendInviteMemberMarkModel> FriendInviteMemberMarks { get; }
    DbSet<GenerationJobModel> GenerationJobs { get; }
    DbSet<MediaAssetModel> MediaAssets { get; }
    DbSet<MediaCaptionJobItemModel> MediaCaptionJobItems { get; }
    DbSet<MediaCaptionJobModel> MediaCaptionJobs { get; }
    DbSet<MediaFolderModel> MediaFolders { get; }
    DbSet<MediaVisionProfileModel> MediaVisionProfiles { get; }
    DbSet<PageContextModel> PageContexts { get; }
    DbSet<PageConversationModel> PageConversations { get; }
    DbSet<PageMessageModel> PageMessages { get; }
    DbSet<PostMediaModel> PostMedias { get; }
    DbSet<PostModel> Posts { get; }
    DbSet<PromptTemplateModel> PromptTemplates { get; }
    DbSet<PublishLogModel> PublishLogs { get; }
    DbSet<SocialChannelModel> SocialChannels { get; }
    DbSet<SocialCommentModel> SocialComments { get; }
    DbSet<SocialPostModel> SocialPosts { get; }

    DbSet<TEntity> Set<TEntity>() where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;
    void ClearChangeTracker();
}
