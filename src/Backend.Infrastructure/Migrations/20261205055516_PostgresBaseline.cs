using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class PostgresBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:ci_icu", "und-u-ks-level2,und-u-ks-level2,icu,False")
                .Annotation("Npgsql:CollationDefinition:vi_icu", "vi-VN,vi-VN,icu,True");

            migrationBuilder.CreateTable(
                name: "ApiLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Controller = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Action = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    HttpMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestPayload = table.Column<string>(type: "text", nullable: true),
                    ResponsePayload = table.Column<string>(type: "text", nullable: true),
                    ResponseStatus = table.Column<int>(type: "integer", nullable: false),
                    TimelineMs = table.Column<long>(type: "bigint", nullable: false),
                    CallByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CallByUserName = table.Column<string>(type: "text", nullable: true),
                    IpAddress = table.Column<string>(type: "text", nullable: true),
                    UserAgent = table.Column<string>(type: "text", nullable: true),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppNotifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "text", nullable: true),
                    LinkUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RefId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReadAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppNotifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUsers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedUserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EmailConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    SecurityStamp = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true),
                    PhoneNumber = table.Column<string>(type: "text", nullable: true),
                    PhoneNumberConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    TwoFactorEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LockoutEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LockoutEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    AccessFailedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUsers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CampaignChannelGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignChannelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CampaignChannels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignChannels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CampaignMediaEvaluations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BestScore = table.Column<double>(type: "double precision", nullable: true),
                    BestChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EvaluatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InputHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignMediaEvaluations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CampaignMediaScores",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Pass = table.Column<int>(type: "integer", nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    Passed = table.Column<bool>(type: "boolean", nullable: false),
                    ScoredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ProfileHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VotesYes = table.Column<int>(type: "integer", nullable: true),
                    VotesCast = table.Column<int>(type: "integer", nullable: true),
                    VotesTotal = table.Column<int>(type: "integer", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignMediaScores", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Campaigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    MediaType = table.Column<int>(type: "integer", nullable: false),
                    ImageStrategy = table.Column<int>(type: "integer", nullable: true),
                    ScheduleMode = table.Column<int>(type: "integer", nullable: false),
                    WeekdaysJson = table.Column<string>(type: "text", nullable: false),
                    PublishTimesJson = table.Column<string>(type: "text", nullable: false),
                    JitterMinutes = table.Column<int>(type: "integer", nullable: false),
                    StartDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    SourceFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    QualityPausedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QualityPauseReason = table.Column<string>(type: "text", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Campaigns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Categories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Slug = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    ParentCategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Categories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ChannelGroupMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelGroupMembers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ChannelGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ChannelMetricDaily",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Followers = table.Column<int>(type: "integer", nullable: false),
                    PostsPublished = table.Column<int>(type: "integer", nullable: false),
                    TotalLikes = table.Column<int>(type: "integer", nullable: false),
                    TotalComments = table.Column<int>(type: "integer", nullable: false),
                    TotalShares = table.Column<int>(type: "integer", nullable: false),
                    SyncError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelMetricDaily", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommentActionLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialCommentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActionType = table.Column<int>(type: "integer", nullable: false),
                    ActorUserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    PayloadJson = table.Column<string>(type: "text", nullable: true),
                    Success = table.Column<bool>(type: "boolean", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ExternalResultId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommentActionLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContentCrawlPipelineState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    UpdatedByUserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentCrawlPipelineState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContentFingerprints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SimHash = table.Column<long>(type: "bigint", nullable: false),
                    Band0 = table.Column<int>(type: "integer", nullable: false),
                    Band1 = table.Column<int>(type: "integer", nullable: false),
                    Band2 = table.Column<int>(type: "integer", nullable: false),
                    Band3 = table.Column<int>(type: "integer", nullable: false),
                    TitleSnippet = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ContentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentFingerprints", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrawledArticles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrawlSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CrawlRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: true),
                    Content = table.Column<string>(type: "text", nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    NormalizedUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SourceGuid = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SourceCategory = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ThumbnailUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FetchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SimHash = table.Column<long>(type: "bigint", nullable: false),
                    DuplicateOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    DuplicateTarget = table.Column<int>(type: "integer", nullable: false),
                    DuplicateScore = table.Column<double>(type: "double precision", nullable: true),
                    DuplicateMethod = table.Column<int>(type: "integer", nullable: false),
                    DuplicateReason = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DedupAttemptCount = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    RejectReason = table.Column<string>(type: "text", nullable: true),
                    ReviewedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResultBatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResultPostCount = table.Column<int>(type: "integer", nullable: false),
                    ShortCode = table.Column<int>(type: "integer", nullable: true),
                    CategorySlug = table.Column<string>(type: "text", nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    QualityScore = table.Column<int>(type: "integer", nullable: true),
                    ScreenTopic = table.Column<string>(type: "text", nullable: true),
                    ScreenReason = table.Column<string>(type: "text", nullable: true),
                    ScreenSummary = table.Column<string>(type: "text", nullable: true),
                    EventKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    TelegramChatId = table.Column<long>(type: "bigint", nullable: true),
                    TelegramMessageId = table.Column<int>(type: "integer", nullable: true),
                    AutoPublishRequested = table.Column<bool>(type: "boolean", nullable: false),
                    TelegramResultAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrawledArticles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrawlRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrawlSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ItemsFetched = table.Column<int>(type: "integer", nullable: false),
                    ItemsNew = table.Column<int>(type: "integer", nullable: false),
                    ItemsDuplicate = table.Column<int>(type: "integer", nullable: false),
                    ItemsFiltered = table.Column<int>(type: "integer", nullable: false),
                    DurationMs = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    TriggerSource = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrawlRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrawlSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SourceType = table.Column<int>(type: "integer", nullable: false),
                    Url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    SiteDomain = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CrawlTimes = table.Column<string>(type: "text", nullable: true),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    MaxItemsPerRun = table.Column<int>(type: "integer", nullable: false),
                    LookbackHours = table.Column<int>(type: "integer", nullable: false),
                    LastRunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    IncludeKeywords = table.Column<string>(type: "text", nullable: true),
                    ExcludeKeywords = table.Column<string>(type: "text", nullable: true),
                    DefaultChannelIds = table.Column<string>(type: "text", nullable: true),
                    BrowserProfile = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrawlSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmAutoAssignSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    AssigneeUserIdsJson = table.Column<string>(type: "text", nullable: false),
                    NextIndex = table.Column<int>(type: "integer", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmAutoAssignSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerActionLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActionType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorUserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PayloadJson = table.Column<string>(type: "text", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerActionLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerIdentities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AvatarUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerIdentities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerMergeRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KeptCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    MergedCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    IsUndone = table.Column<bool>(type: "boolean", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerMergeRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    CrmOpportunityId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerNotes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerPhoneSuggestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    PhoneE164 = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RawMatched = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SourceMessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceCommentId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDismissed = table.Column<bool>(type: "boolean", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerPhoneSuggestions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerReminders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmOpportunityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    DueAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssigneeUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsCompleted = table.Column<bool>(type: "boolean", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NotifiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerReminders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PhoneE164 = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmCustomerTagLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmTagId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmCustomerTagLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmOpportunities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    StageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    AssigneeUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedTo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SocialCommentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpectedValue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    LostReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastActivityAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmOpportunities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmOpportunityStages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Color = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmOpportunityStages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmOpportunityWatchers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmOpportunityWatchers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmQuickReply",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Shortcut = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, collation: "ci_icu"),
                    Content = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmQuickReply", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmScheduledMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    ScheduledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SentMessageId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClaimedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmScheduledMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmTagLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmTagId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetType = table.Column<int>(type: "integer", nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmTagLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CrmTags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Color = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrmTags", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GenerationJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobType = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    FlowType = table.Column<int>(type: "integer", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    RetryCount = table.Column<int>(type: "integer", nullable: false),
                    MaxRetries = table.Column<int>(type: "integer", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ScheduledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    InputPayload = table.Column<string>(type: "text", nullable: true),
                    OutputPayload = table.Column<string>(type: "text", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GenerationJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GoogleDriveImportFailures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GoogleDriveFileId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    MimeType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    DriveParentId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleDriveImportFailures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GoogleDriveKnownFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FolderId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MediaFolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    DriveParentId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    DiscoveredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleDriveKnownFolders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GoogleDriveSyncState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    UpdatedByUserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PageToken = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    LastSyncAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastImportedCount = table.Column<int>(type: "integer", nullable: false),
                    DedicatedFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    FullTreeReconciledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InitialSnapshotCompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleDriveSyncState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    OriginalFileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    StoragePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    PublicUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    MimeType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    FolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    CategoryIds = table.Column<string>(type: "text", nullable: true),
                    AltText = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Tags = table.Column<string>(type: "text", nullable: true),
                    Caption = table.Column<string>(type: "text", nullable: true),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    GoogleDriveFileId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaAssets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaCaptionJobItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaCaptionJobItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaCaptionJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    FolderName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    Succeeded = table.Column<int>(type: "integer", nullable: false),
                    Failed = table.Column<int>(type: "integer", nullable: false),
                    Skipped = table.Column<int>(type: "integer", nullable: false),
                    InitialSkipped = table.Column<int>(type: "integer", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaCaptionJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaEmbeddings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    ModelName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Dimensions = table.Column<int>(type: "integer", nullable: false),
                    Embedding = table.Column<byte[]>(type: "bytea", nullable: false),
                    SourceText = table.Column<string>(type: "text", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaEmbeddings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ParentFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaFolders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaVisionProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Pass = table.Column<int>(type: "integer", nullable: false),
                    DescriptionJson = table.Column<string>(type: "text", nullable: false),
                    Confidence = table.Column<double>(type: "double precision", nullable: false),
                    Unclear = table.Column<bool>(type: "boolean", nullable: false),
                    Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaVisionProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MessageActionLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActionType = table.Column<int>(type: "integer", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorUserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PayloadJson = table.Column<string>(type: "text", nullable: true),
                    Success = table.Column<bool>(type: "boolean", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ExternalResultId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageActionLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MusicTracks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    MimeType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MusicTracks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NewsArticles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Sapo = table.Column<string>(type: "text", nullable: true),
                    BodyHtml = table.Column<string>(type: "text", nullable: false),
                    KeyPointsJson = table.Column<string>(type: "text", nullable: true),
                    TimelineJson = table.Column<string>(type: "text", nullable: true),
                    CategorySlug = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReadMinutes = table.Column<int>(type: "integer", nullable: false),
                    SourceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastBuiltAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ViewCount = table.Column<int>(type: "integer", nullable: false),
                    CrawledArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                    ComposeAttemptCount = table.Column<int>(type: "integer", nullable: false),
                    ImageUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ImageCredit = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    EventKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    DuplicateOfNewsId = table.Column<Guid>(type: "uuid", nullable: true),
                    NewsletterSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NewsArticles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NewsSubscribers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    UnsubscribeToken = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UnsubscribedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NewsSubscribers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PageContexts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    BrandName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ToneOfVoice = table.Column<string>(type: "text", nullable: true),
                    LogoMediaId = table.Column<Guid>(type: "uuid", nullable: true),
                    CtaText = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CtaUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Hotline = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Website = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BrandColors = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Topics = table.Column<string>(type: "text", nullable: true),
                    Exclusions = table.Column<string>(type: "text", nullable: true),
                    DefaultHashtags = table.Column<string>(type: "text", nullable: true),
                    PromptTemplateText = table.Column<string>(type: "text", nullable: true),
                    PromptTemplateImage = table.Column<string>(type: "text", nullable: true),
                    DefaultTextTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    DefaultImageTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PageContexts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PageConversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalConversationId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ParticipantExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ParticipantName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ParticipantAvatarUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Snippet = table.Column<string>(type: "text", nullable: true),
                    LastMessageAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCustomerMessageAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastPageMessageAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastReadAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnreadCount = table.Column<int>(type: "integer", nullable: false),
                    MessageCount = table.Column<int>(type: "integer", nullable: false),
                    InboxStatus = table.Column<int>(type: "integer", nullable: false),
                    AssignedUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedTo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    InternalNote = table.Column<string>(type: "text", nullable: true),
                    LastSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PageConversations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PageMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalMessageId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    SenderExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RecipientExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Text = table.Column<string>(type: "text", nullable: true),
                    AttachmentsJson = table.Column<string>(type: "text", nullable: true),
                    IsFromPage = table.Column<bool>(type: "boolean", nullable: false),
                    IsEcho = table.Column<bool>(type: "boolean", nullable: false),
                    IsDelivered = table.Column<bool>(type: "boolean", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PageMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PostMedias",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaRole = table.Column<int>(type: "integer", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PostMedias", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Posts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Content = table.Column<string>(type: "text", nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    GenerationFlow = table.Column<int>(type: "integer", nullable: false),
                    ImageCount = table.Column<int>(type: "integer", nullable: true),
                    TextTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ImageTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourcePostId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignSlotAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NewsArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ScheduledPublishAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScheduleTimezone = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExternalPostId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    GenerationError = table.Column<string>(type: "text", nullable: true),
                    RejectionReason = table.Column<string>(type: "text", nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TikTokPostMode = table.Column<int>(type: "integer", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Posts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PromptTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TemplateType = table.Column<int>(type: "integer", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    TextBody = table.Column<string>(type: "text", nullable: false),
                    ImageBody = table.Column<string>(type: "text", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromptTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PublishLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ExternalPostId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RequestPayload = table.Column<string>(type: "text", nullable: true),
                    ResponsePayload = table.Column<string>(type: "text", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublishLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ShortLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TargetUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ClickCount = table.Column<int>(type: "integer", nullable: false),
                    LastClickedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PostId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShortLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SocialChannels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    ChannelType = table.Column<int>(type: "integer", nullable: false),
                    PageName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ExternalPageId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AccessToken = table.Column<string>(type: "text", nullable: false),
                    RefreshToken = table.Column<string>(type: "text", nullable: true),
                    TokenExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SocialConnectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SocialChannels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SocialComments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialPostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    ExternalCommentId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ParentExternalCommentId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ParentCommentId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AuthorName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    AuthorUsername = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    PermalinkUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CommentedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    IsFromPage = table.Column<bool>(type: "boolean", nullable: false),
                    IsPending = table.Column<bool>(type: "boolean", nullable: false),
                    IsDeletedOnPlatform = table.Column<bool>(type: "boolean", nullable: false),
                    LikeCount = table.Column<int>(type: "integer", nullable: false),
                    ReplyCount = table.Column<int>(type: "integer", nullable: false),
                    InboxStatus = table.Column<int>(type: "integer", nullable: false),
                    AssignedUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedTo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    InternalNote = table.Column<string>(type: "text", nullable: true),
                    RepliedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastReadAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SocialComments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SocialConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<int>(type: "integer", nullable: false),
                    ExternalUserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    AvatarUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Scopes = table.Column<string>(type: "text", nullable: true),
                    ConnectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SocialConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SocialPosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    ExternalPostId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    LocalPostId = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    PermalinkUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CommentCount = table.Column<int>(type: "integer", nullable: false),
                    LastCommentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SyncCursor = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LikeCount = table.Column<int>(type: "integer", nullable: false),
                    ShareCount = table.Column<int>(type: "integer", nullable: false),
                    PlatformCommentCount = table.Column<int>(type: "integer", nullable: false),
                    MetricsSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SocialPosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WebhookEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    EventKey = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ObjectId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Verb = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Item = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebhookEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetRoleClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoleClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetRoleClaims_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetUserClaims_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserLogins",
                columns: table => new
                {
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    ProviderKey = table.Column<string>(type: "text", nullable: false),
                    ProviderDisplayName = table.Column<string>(type: "text", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserLogins", x => new { x.LoginProvider, x.ProviderKey });
                    table.ForeignKey(
                        name: "FK_AspNetUserLogins_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserRoles",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserRoles", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserTokens",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserTokens", x => new { x.UserId, x.LoginProvider, x.Name });
                    table.ForeignKey(
                        name: "FK_AspNetUserTokens_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "ContentCrawlPipelineState",
                columns: new[] { "Id", "CreatedAt", "CreatedBy", "DeletedAt", "DeletedBy", "ExtraJson", "IsDeleted", "IsEnabled", "UpdatedAt", "UpdatedBy", "UpdatedByUserName" },
                values: new object[] { new Guid("8dff99ee-b1a0-4ff6-b7a5-ea9f32b13e63"), new DateTime(2026, 9, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, null, null, null, false, true, null, null, null });

            migrationBuilder.InsertData(
                table: "CrmAutoAssignSettings",
                columns: new[] { "Id", "AssigneeUserIdsJson", "CreatedAt", "CreatedBy", "DeletedAt", "DeletedBy", "ExtraJson", "IsDeleted", "NextIndex", "UpdatedAt", "UpdatedBy" },
                values: new object[] { new Guid("c1a7e0b2-4d5f-4a8e-9b3c-1d2e3f4a5b6c"), "[]", new DateTime(2026, 10, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, null, null, null, false, 0, null, null });

            migrationBuilder.InsertData(
                table: "CrmOpportunityStages",
                columns: new[] { "Id", "Color", "CreatedAt", "CreatedBy", "DeletedAt", "DeletedBy", "ExtraJson", "IsDeleted", "Kind", "Name", "SortOrder", "UpdatedAt", "UpdatedBy" },
                values: new object[,]
                {
                    { new Guid("11111111-1111-1111-1111-111111111101"), "#3B82F6", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 1, "Mới", 1, null, null },
                    { new Guid("11111111-1111-1111-1111-111111111102"), "#8B5CF6", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 1, "Đủ điều kiện", 2, null, null },
                    { new Guid("11111111-1111-1111-1111-111111111103"), "#F59E0B", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 1, "Bám đuổi", 3, null, null },
                    { new Guid("11111111-1111-1111-1111-111111111104"), "#10B981", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 1, "Đàm phán chốt", 4, null, null },
                    { new Guid("11111111-1111-1111-1111-111111111105"), "#059669", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 2, "Đã mua", 5, null, null },
                    { new Guid("11111111-1111-1111-1111-111111111106"), "#EF4444", new DateTime(2026, 10, 8, 0, 0, 0, 0, DateTimeKind.Utc), "seed", null, null, null, false, 3, "Thất bại", 6, null, null }
                });

            migrationBuilder.InsertData(
                table: "GoogleDriveSyncState",
                columns: new[] { "Id", "CreatedAt", "CreatedBy", "DedicatedFolderId", "DeletedAt", "DeletedBy", "ExtraJson", "FullTreeReconciledAt", "InitialSnapshotCompletedAt", "IsDeleted", "IsEnabled", "LastImportedCount", "LastSyncAt", "PageToken", "UpdatedAt", "UpdatedBy", "UpdatedByUserName" },
                values: new object[] { new Guid("b3e6c8a1-6d1e-4f5c-9a34-6d2f1e8b9c02"), new DateTime(2026, 9, 28, 0, 0, 0, 0, DateTimeKind.Utc), null, null, null, null, null, null, null, false, true, 0, null, null, null, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_ApiLogs_CreatedAt",
                table: "ApiLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ApiLogs_Endpoint",
                table: "ApiLogs",
                column: "Endpoint");

            migrationBuilder.CreateIndex(
                name: "IX_AppNotifications_CreatedAt",
                table: "AppNotifications",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AppNotifications_ReadAt",
                table: "AppNotifications",
                column: "ReadAt");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetRoleClaims_RoleId",
                table: "AspNetRoleClaims",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "RoleNameIndex",
                table: "AspNetRoles",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserClaims_UserId",
                table: "AspNetUserClaims",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserLogins_UserId",
                table: "AspNetUserLogins",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserRoles_RoleId",
                table: "AspNetUserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");

            migrationBuilder.CreateIndex(
                name: "UserNameIndex",
                table: "AspNetUsers",
                column: "NormalizedUserName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelGroups_Campaign_Group_Active",
                table: "CampaignChannelGroups",
                columns: new[] { "CampaignId", "ChannelGroupId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelGroups_CampaignId",
                table: "CampaignChannelGroups",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelGroups_ChannelGroupId",
                table: "CampaignChannelGroups",
                column: "ChannelGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelGroups_IsDeleted",
                table: "CampaignChannelGroups",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannels_Campaign_Channel_Active",
                table: "CampaignChannels",
                columns: new[] { "CampaignId", "SocialChannelId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannels_CampaignId",
                table: "CampaignChannels",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannels_IsDeleted",
                table: "CampaignChannels",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannels_SocialChannelId",
                table: "CampaignChannels",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignMediaEvaluations_Campaign_Media_Active",
                table: "CampaignMediaEvaluations",
                columns: new[] { "CampaignId", "MediaAssetId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignMediaEvaluations_IsDeleted",
                table: "CampaignMediaEvaluations",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignMediaEvaluations_Status_NextAttemptAt",
                table: "CampaignMediaEvaluations",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignMediaScores_Campaign_Media_Channel_Pass_Active",
                table: "CampaignMediaScores",
                columns: new[] { "CampaignId", "MediaAssetId", "SocialChannelId", "Pass" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignMediaScores_IsDeleted",
                table: "CampaignMediaScores",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Campaigns_CreatedByUserId",
                table: "Campaigns",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Campaigns_IsDeleted",
                table: "Campaigns",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Campaigns_Status",
                table: "Campaigns",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_IsDeleted",
                table: "Categories",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_ParentCategoryId",
                table: "Categories",
                column: "ParentCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_Slug",
                table: "Categories",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChannelGroupMembers_ChannelGroupId",
                table: "ChannelGroupMembers",
                column: "ChannelGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelGroupMembers_Group_Channel_Active",
                table: "ChannelGroupMembers",
                columns: new[] { "ChannelGroupId", "SocialChannelId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelGroupMembers_IsDeleted",
                table: "ChannelGroupMembers",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelGroupMembers_SocialChannelId",
                table: "ChannelGroupMembers",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelGroups_IsDeleted",
                table: "ChannelGroups",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelMetricDaily_Date",
                table: "ChannelMetricDaily",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelMetricDaily_SocialChannelId_Date",
                table: "ChannelMetricDaily",
                columns: new[] { "SocialChannelId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommentActionLogs_ActionType",
                table: "CommentActionLogs",
                column: "ActionType");

            migrationBuilder.CreateIndex(
                name: "IX_CommentActionLogs_CreatedAt",
                table: "CommentActionLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_CommentActionLogs_SocialCommentId",
                table: "CommentActionLogs",
                column: "SocialCommentId");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_Band0",
                table: "ContentFingerprints",
                column: "Band0");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_Band1",
                table: "ContentFingerprints",
                column: "Band1");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_Band2",
                table: "ContentFingerprints",
                column: "Band2");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_Band3",
                table: "ContentFingerprints",
                column: "Band3");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_ContentAt",
                table: "ContentFingerprints",
                column: "ContentAt");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_ContentHash",
                table: "ContentFingerprints",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_IsDeleted",
                table: "ContentFingerprints",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_ContentFingerprints_OwnerType_OwnerId",
                table: "ContentFingerprints",
                columns: new[] { "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_ContentHash",
                table: "CrawledArticles",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_CrawlRunId",
                table: "CrawledArticles",
                column: "CrawlRunId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_CrawlSourceId",
                table: "CrawledArticles",
                column: "CrawlSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_CrawlSourceId_SourceGuid",
                table: "CrawledArticles",
                columns: new[] { "CrawlSourceId", "SourceGuid" });

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_DuplicateOfId",
                table: "CrawledArticles",
                column: "DuplicateOfId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_EventKey",
                table: "CrawledArticles",
                column: "EventKey");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_FetchedAt",
                table: "CrawledArticles",
                column: "FetchedAt");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_IsDeleted",
                table: "CrawledArticles",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_NormalizedUrl",
                table: "CrawledArticles",
                column: "NormalizedUrl");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_PublishedAt",
                table: "CrawledArticles",
                column: "PublishedAt");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_ResultBatchId",
                table: "CrawledArticles",
                column: "ResultBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_SimHash",
                table: "CrawledArticles",
                column: "SimHash");

            migrationBuilder.CreateIndex(
                name: "IX_CrawledArticles_Status",
                table: "CrawledArticles",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlRuns_CrawlSourceId",
                table: "CrawlRuns",
                column: "CrawlSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlRuns_IsDeleted",
                table: "CrawlRuns",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlRuns_StartedAt",
                table: "CrawlRuns",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlRuns_Status",
                table: "CrawlRuns",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSources_CategoryId",
                table: "CrawlSources",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSources_IsActive",
                table: "CrawlSources",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSources_IsDeleted",
                table: "CrawlSources",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSources_SourceType",
                table: "CrawlSources",
                column: "SourceType");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerActionLogs_ActionType",
                table: "CrmCustomerActionLogs",
                column: "ActionType");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerActionLogs_CrmCustomerId",
                table: "CrmCustomerActionLogs",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerActionLogs_IsDeleted",
                table: "CrmCustomerActionLogs",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerIdentities_CrmCustomerId",
                table: "CrmCustomerIdentities",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerIdentities_IsDeleted",
                table: "CrmCustomerIdentities",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerIdentities_Platform_SocialChannelId_ExternalId",
                table: "CrmCustomerIdentities",
                columns: new[] { "Platform", "SocialChannelId", "ExternalId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerIdentities_SocialChannelId",
                table: "CrmCustomerIdentities",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerMergeRecords_IsDeleted",
                table: "CrmCustomerMergeRecords",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerMergeRecords_KeptCustomerId",
                table: "CrmCustomerMergeRecords",
                column: "KeptCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerMergeRecords_MergedCustomerId",
                table: "CrmCustomerMergeRecords",
                column: "MergedCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerNotes_CrmCustomerId",
                table: "CrmCustomerNotes",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerNotes_CrmOpportunityId",
                table: "CrmCustomerNotes",
                column: "CrmOpportunityId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerNotes_IsDeleted",
                table: "CrmCustomerNotes",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerPhoneSuggestions_CrmCustomerId",
                table: "CrmCustomerPhoneSuggestions",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerPhoneSuggestions_IsDeleted",
                table: "CrmCustomerPhoneSuggestions",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerPhoneSuggestions_PhoneE164",
                table: "CrmCustomerPhoneSuggestions",
                column: "PhoneE164");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_AssigneeUserId",
                table: "CrmCustomerReminders",
                column: "AssigneeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_CrmCustomerId",
                table: "CrmCustomerReminders",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_CrmOpportunityId",
                table: "CrmCustomerReminders",
                column: "CrmOpportunityId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_DueAtUtc",
                table: "CrmCustomerReminders",
                column: "DueAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_IsDeleted",
                table: "CrmCustomerReminders",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerReminders_NotifiedAtUtc",
                table: "CrmCustomerReminders",
                column: "NotifiedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomers_DisplayName",
                table: "CrmCustomers",
                column: "DisplayName");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomers_IsDeleted",
                table: "CrmCustomers",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomers_PhoneE164",
                table: "CrmCustomers",
                column: "PhoneE164");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerTagLinks_CrmCustomerId",
                table: "CrmCustomerTagLinks",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerTagLinks_CrmCustomerId_CrmTagId",
                table: "CrmCustomerTagLinks",
                columns: new[] { "CrmCustomerId", "CrmTagId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerTagLinks_CrmTagId",
                table: "CrmCustomerTagLinks",
                column: "CrmTagId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerTagLinks_IsDeleted",
                table: "CrmCustomerTagLinks",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_AssigneeUserId",
                table: "CrmOpportunities",
                column: "AssigneeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_CrmCustomerId",
                table: "CrmOpportunities",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_IsDeleted",
                table: "CrmOpportunities",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_LastActivityAtUtc",
                table: "CrmOpportunities",
                column: "LastActivityAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_PageConversationId",
                table: "CrmOpportunities",
                column: "PageConversationId",
                unique: true,
                filter: "\"IsDeleted\" = false AND \"IsArchived\" = false AND \"Status\" = 1 AND \"PageConversationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_SocialCommentId",
                table: "CrmOpportunities",
                column: "SocialCommentId",
                unique: true,
                filter: "\"IsDeleted\" = false AND \"IsArchived\" = false AND \"Status\" = 1 AND \"SocialCommentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunities_StageId_IsDeleted",
                table: "CrmOpportunities",
                columns: new[] { "StageId", "IsDeleted" });

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityStages_IsDeleted",
                table: "CrmOpportunityStages",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityStages_SortOrder",
                table: "CrmOpportunityStages",
                column: "SortOrder");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityWatchers_IsDeleted",
                table: "CrmOpportunityWatchers",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityWatchers_OpportunityId",
                table: "CrmOpportunityWatchers",
                column: "OpportunityId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityWatchers_OpportunityId_UserId",
                table: "CrmOpportunityWatchers",
                columns: new[] { "OpportunityId", "UserId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CrmOpportunityWatchers_UserId",
                table: "CrmOpportunityWatchers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmQuickReply_Shortcut",
                table: "CrmQuickReply",
                column: "Shortcut",
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CrmScheduledMessages_IsDeleted",
                table: "CrmScheduledMessages",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmScheduledMessages_PageConversationId_Status",
                table: "CrmScheduledMessages",
                columns: new[] { "PageConversationId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CrmScheduledMessages_Status_ScheduledAtUtc",
                table: "CrmScheduledMessages",
                columns: new[] { "Status", "ScheduledAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CrmTagLinks_CrmTagId",
                table: "CrmTagLinks",
                column: "CrmTagId");

            migrationBuilder.CreateIndex(
                name: "IX_CrmTagLinks_CrmTagId_TargetType_TargetId",
                table: "CrmTagLinks",
                columns: new[] { "CrmTagId", "TargetType", "TargetId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CrmTagLinks_IsDeleted",
                table: "CrmTagLinks",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmTagLinks_TargetType_TargetId",
                table: "CrmTagLinks",
                columns: new[] { "TargetType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_CrmTags_IsDeleted",
                table: "CrmTags",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_CrmTags_Name",
                table: "CrmTags",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_IdempotencyKey",
                table: "GenerationJobs",
                column: "IdempotencyKey");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_IsDeleted",
                table: "GenerationJobs",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_JobType",
                table: "GenerationJobs",
                column: "JobType");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_PostId",
                table: "GenerationJobs",
                column: "PostId");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_ScheduledAt",
                table: "GenerationJobs",
                column: "ScheduledAt");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationJobs_Status",
                table: "GenerationJobs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveImportFailures_AttemptCount",
                table: "GoogleDriveImportFailures",
                column: "AttemptCount");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveImportFailures_GoogleDriveFileId",
                table: "GoogleDriveImportFailures",
                column: "GoogleDriveFileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveImportFailures_IsDeleted",
                table: "GoogleDriveImportFailures",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveKnownFolders_FolderId",
                table: "GoogleDriveKnownFolders",
                column: "FolderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveKnownFolders_IsDeleted",
                table: "GoogleDriveKnownFolders",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleDriveKnownFolders_MediaFolderId",
                table: "GoogleDriveKnownFolders",
                column: "MediaFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssets_CategoryId",
                table: "MediaAssets",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssets_FolderId",
                table: "MediaAssets",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssets_GoogleDriveFileId",
                table: "MediaAssets",
                column: "GoogleDriveFileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssets_IsDeleted",
                table: "MediaAssets",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssets_Source",
                table: "MediaAssets",
                column: "Source");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCaptionJobItems_JobId_Status",
                table: "MediaCaptionJobItems",
                columns: new[] { "JobId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaCaptionJobItems_MediaAssetId",
                table: "MediaCaptionJobItems",
                column: "MediaAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCaptionJobs_CreatedAt",
                table: "MediaCaptionJobs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCaptionJobs_FolderId",
                table: "MediaCaptionJobs",
                column: "FolderId",
                unique: true,
                filter: "\"IsDeleted\" = false AND \"Status\" IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_MediaEmbeddings_MediaAssetId",
                table: "MediaEmbeddings",
                column: "MediaAssetId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFolders_IsDeleted",
                table: "MediaFolders",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFolders_OneActiveAiFolder",
                table: "MediaFolders",
                columns: new[] { "SocialChannelId", "ParentFolderId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"ParentFolderId\" IS NOT NULL AND \"Name\" = 'Ảnh AI'");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFolders_ParentFolderId",
                table: "MediaFolders",
                column: "ParentFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFolders_SocialChannelId",
                table: "MediaFolders",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaVisionProfiles_IsDeleted",
                table: "MediaVisionProfiles",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_MediaVisionProfiles_MediaAssetId",
                table: "MediaVisionProfiles",
                column: "MediaAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaVisionProfiles_MediaAssetId_FileHash_Pass",
                table: "MediaVisionProfiles",
                columns: new[] { "MediaAssetId", "FileHash", "Pass" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_MessageActionLogs_ActionType",
                table: "MessageActionLogs",
                column: "ActionType");

            migrationBuilder.CreateIndex(
                name: "IX_MessageActionLogs_CreatedAt",
                table: "MessageActionLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MessageActionLogs_PageConversationId",
                table: "MessageActionLogs",
                column: "PageConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_MusicTracks_IsDeleted",
                table: "MusicTracks",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_CategorySlug",
                table: "NewsArticles",
                column: "CategorySlug");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_CrawledArticleId",
                table: "NewsArticles",
                column: "CrawledArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_EventKey",
                table: "NewsArticles",
                column: "EventKey");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_PublishedAt",
                table: "NewsArticles",
                column: "PublishedAt");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_Slug",
                table: "NewsArticles",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticles_Status",
                table: "NewsArticles",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_NewsSubscribers_Email",
                table: "NewsSubscribers",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NewsSubscribers_IsActive",
                table: "NewsSubscribers",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_NewsSubscribers_UnsubscribeToken",
                table: "NewsSubscribers",
                column: "UnsubscribeToken",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PageContexts_IsDeleted",
                table: "PageContexts",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_PageContexts_LogoMediaId",
                table: "PageContexts",
                column: "LogoMediaId");

            migrationBuilder.CreateIndex(
                name: "IX_PageContexts_SocialChannelId",
                table: "PageContexts",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_AssignedUserId",
                table: "PageConversations",
                column: "AssignedUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_ExternalConversationId",
                table: "PageConversations",
                column: "ExternalConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_InboxStatus",
                table: "PageConversations",
                column: "InboxStatus");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_IsDeleted",
                table: "PageConversations",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_LastMessageAt",
                table: "PageConversations",
                column: "LastMessageAt");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_LastReadAtUtc",
                table: "PageConversations",
                column: "LastReadAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_SocialChannelId",
                table: "PageConversations",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_PageConversations_SocialChannelId_ParticipantExternalId",
                table: "PageConversations",
                columns: new[] { "SocialChannelId", "ParticipantExternalId" });

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_IsDeleted",
                table: "PageMessages",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_PageConversationId",
                table: "PageMessages",
                column: "PageConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_SentAt",
                table: "PageMessages",
                column: "SentAt");

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_SocialChannelId",
                table: "PageMessages",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_SocialChannelId_ExternalMessageId",
                table: "PageMessages",
                columns: new[] { "SocialChannelId", "ExternalMessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_PostMedias_MediaId",
                table: "PostMedias",
                column: "MediaId");

            migrationBuilder.CreateIndex(
                name: "IX_PostMedias_PostId",
                table: "PostMedias",
                column: "PostId");

            migrationBuilder.CreateIndex(
                name: "IX_PostMedias_PostId_MediaId",
                table: "PostMedias",
                columns: new[] { "PostId", "MediaId" });

            migrationBuilder.CreateIndex(
                name: "IX_Posts_BatchId",
                table: "Posts",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_Campaign_Channel_Slot",
                table: "Posts",
                columns: new[] { "CampaignId", "SocialChannelId", "CampaignSlotAt" },
                unique: true,
                filter: "\"CampaignId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_CampaignId",
                table: "Posts",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_CategoryId",
                table: "Posts",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_IsDeleted",
                table: "Posts",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_ScheduledPublishAt",
                table: "Posts",
                column: "ScheduledPublishAt");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_SocialChannelId",
                table: "Posts",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_Status",
                table: "Posts",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_UserId",
                table: "Posts",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_PromptTemplates_IsActive",
                table: "PromptTemplates",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_PromptTemplates_IsDefault",
                table: "PromptTemplates",
                column: "IsDefault");

            migrationBuilder.CreateIndex(
                name: "IX_PromptTemplates_IsDeleted",
                table: "PromptTemplates",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_PromptTemplates_TemplateType",
                table: "PromptTemplates",
                column: "TemplateType");

            migrationBuilder.CreateIndex(
                name: "IX_PublishLogs_CreatedAt",
                table: "PublishLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PublishLogs_IdempotencyKey",
                table: "PublishLogs",
                column: "IdempotencyKey");

            migrationBuilder.CreateIndex(
                name: "IX_PublishLogs_PostId",
                table: "PublishLogs",
                column: "PostId");

            migrationBuilder.CreateIndex(
                name: "IX_PublishLogs_SocialChannelId",
                table: "PublishLogs",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_Code",
                table: "ShortLinks",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_IsDeleted",
                table: "ShortLinks",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_PostId",
                table: "ShortLinks",
                column: "PostId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialChannels_ChannelType",
                table: "SocialChannels",
                column: "ChannelType");

            migrationBuilder.CreateIndex(
                name: "IX_SocialChannels_IsActive",
                table: "SocialChannels",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_SocialChannels_IsDeleted",
                table: "SocialChannels",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SocialChannels_Platform",
                table: "SocialChannels",
                column: "Platform");

            migrationBuilder.CreateIndex(
                name: "IX_SocialChannels_SocialConnectionId",
                table: "SocialChannels",
                column: "SocialConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_AssignedUserId",
                table: "SocialComments",
                column: "AssignedUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_InboxStatus",
                table: "SocialComments",
                column: "InboxStatus");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_IsDeleted",
                table: "SocialComments",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_LastReadAtUtc",
                table: "SocialComments",
                column: "LastReadAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_ParentCommentId",
                table: "SocialComments",
                column: "ParentCommentId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_Platform",
                table: "SocialComments",
                column: "Platform");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_SocialChannelId",
                table: "SocialComments",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_SocialChannelId_ExternalCommentId",
                table: "SocialComments",
                columns: new[] { "SocialChannelId", "ExternalCommentId" });

            migrationBuilder.CreateIndex(
                name: "IX_SocialComments_SocialPostId",
                table: "SocialComments",
                column: "SocialPostId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialConnections_IsActive",
                table: "SocialConnections",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_SocialConnections_IsDeleted",
                table: "SocialConnections",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SocialConnections_Provider",
                table: "SocialConnections",
                column: "Provider");

            migrationBuilder.CreateIndex(
                name: "IX_SocialConnections_Provider_ExternalUserId",
                table: "SocialConnections",
                columns: new[] { "Provider", "ExternalUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_IsDeleted",
                table: "SocialPosts",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_LocalPostId",
                table: "SocialPosts",
                column: "LocalPostId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_Platform",
                table: "SocialPosts",
                column: "Platform");

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_PostedAt",
                table: "SocialPosts",
                column: "PostedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_SocialChannelId",
                table: "SocialPosts",
                column: "SocialChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_SocialPosts_SocialChannelId_ExternalPostId",
                table: "SocialPosts",
                columns: new[] { "SocialChannelId", "ExternalPostId" });

            migrationBuilder.CreateIndex(
                name: "IX_WebhookEvents_CreatedAt",
                table: "WebhookEvents",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WebhookEvents_EventKey",
                table: "WebhookEvents",
                column: "EventKey");

            migrationBuilder.CreateIndex(
                name: "IX_WebhookEvents_Platform",
                table: "WebhookEvents",
                column: "Platform");

            migrationBuilder.CreateIndex(
                name: "IX_WebhookEvents_Status",
                table: "WebhookEvents",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApiLogs");

            migrationBuilder.DropTable(
                name: "AppNotifications");

            migrationBuilder.DropTable(
                name: "AspNetRoleClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserLogins");

            migrationBuilder.DropTable(
                name: "AspNetUserRoles");

            migrationBuilder.DropTable(
                name: "AspNetUserTokens");

            migrationBuilder.DropTable(
                name: "CampaignChannelGroups");

            migrationBuilder.DropTable(
                name: "CampaignChannels");

            migrationBuilder.DropTable(
                name: "CampaignMediaEvaluations");

            migrationBuilder.DropTable(
                name: "CampaignMediaScores");

            migrationBuilder.DropTable(
                name: "Campaigns");

            migrationBuilder.DropTable(
                name: "Categories");

            migrationBuilder.DropTable(
                name: "ChannelGroupMembers");

            migrationBuilder.DropTable(
                name: "ChannelGroups");

            migrationBuilder.DropTable(
                name: "ChannelMetricDaily");

            migrationBuilder.DropTable(
                name: "CommentActionLogs");

            migrationBuilder.DropTable(
                name: "ContentCrawlPipelineState");

            migrationBuilder.DropTable(
                name: "ContentFingerprints");

            migrationBuilder.DropTable(
                name: "CrawledArticles");

            migrationBuilder.DropTable(
                name: "CrawlRuns");

            migrationBuilder.DropTable(
                name: "CrawlSources");

            migrationBuilder.DropTable(
                name: "CrmAutoAssignSettings");

            migrationBuilder.DropTable(
                name: "CrmCustomerActionLogs");

            migrationBuilder.DropTable(
                name: "CrmCustomerIdentities");

            migrationBuilder.DropTable(
                name: "CrmCustomerMergeRecords");

            migrationBuilder.DropTable(
                name: "CrmCustomerNotes");

            migrationBuilder.DropTable(
                name: "CrmCustomerPhoneSuggestions");

            migrationBuilder.DropTable(
                name: "CrmCustomerReminders");

            migrationBuilder.DropTable(
                name: "CrmCustomers");

            migrationBuilder.DropTable(
                name: "CrmCustomerTagLinks");

            migrationBuilder.DropTable(
                name: "CrmOpportunities");

            migrationBuilder.DropTable(
                name: "CrmOpportunityStages");

            migrationBuilder.DropTable(
                name: "CrmOpportunityWatchers");

            migrationBuilder.DropTable(
                name: "CrmQuickReply");

            migrationBuilder.DropTable(
                name: "CrmScheduledMessages");

            migrationBuilder.DropTable(
                name: "CrmTagLinks");

            migrationBuilder.DropTable(
                name: "CrmTags");

            migrationBuilder.DropTable(
                name: "GenerationJobs");

            migrationBuilder.DropTable(
                name: "GoogleDriveImportFailures");

            migrationBuilder.DropTable(
                name: "GoogleDriveKnownFolders");

            migrationBuilder.DropTable(
                name: "GoogleDriveSyncState");

            migrationBuilder.DropTable(
                name: "MediaAssets");

            migrationBuilder.DropTable(
                name: "MediaCaptionJobItems");

            migrationBuilder.DropTable(
                name: "MediaCaptionJobs");

            migrationBuilder.DropTable(
                name: "MediaEmbeddings");

            migrationBuilder.DropTable(
                name: "MediaFolders");

            migrationBuilder.DropTable(
                name: "MediaVisionProfiles");

            migrationBuilder.DropTable(
                name: "MessageActionLogs");

            migrationBuilder.DropTable(
                name: "MusicTracks");

            migrationBuilder.DropTable(
                name: "NewsArticles");

            migrationBuilder.DropTable(
                name: "NewsSubscribers");

            migrationBuilder.DropTable(
                name: "PageContexts");

            migrationBuilder.DropTable(
                name: "PageConversations");

            migrationBuilder.DropTable(
                name: "PageMessages");

            migrationBuilder.DropTable(
                name: "PostMedias");

            migrationBuilder.DropTable(
                name: "Posts");

            migrationBuilder.DropTable(
                name: "PromptTemplates");

            migrationBuilder.DropTable(
                name: "PublishLogs");

            migrationBuilder.DropTable(
                name: "ShortLinks");

            migrationBuilder.DropTable(
                name: "SocialChannels");

            migrationBuilder.DropTable(
                name: "SocialComments");

            migrationBuilder.DropTable(
                name: "SocialConnections");

            migrationBuilder.DropTable(
                name: "SocialPosts");

            migrationBuilder.DropTable(
                name: "WebhookEvents");

            migrationBuilder.DropTable(
                name: "AspNetRoles");

            migrationBuilder.DropTable(
                name: "AspNetUsers");
        }
    }
}
