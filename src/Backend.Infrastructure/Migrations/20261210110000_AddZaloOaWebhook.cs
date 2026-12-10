using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloOaWebhook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Platform",
                table: "PageMessages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SenderName",
                table: "PageMessages",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.Sql("UPDATE \"PageMessages\" AS message SET \"Platform\" = channel.\"Platform\" FROM \"SocialChannels\" AS channel WHERE message.\"SocialChannelId\" = channel.\"Id\"");

            migrationBuilder.AddColumn<int>(
                name: "ConversationKind",
                table: "PageConversations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "GroupName",
                table: "PageConversations",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProfileFetchedAt",
                table: "PageConversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ZaloOaGroupMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    AvatarUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_ZaloOaGroupMembers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZaloOaVerifiedInteractions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OaExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UserExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    ProviderOccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_ZaloOaVerifiedInteractions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZaloOaWebhookEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    OaExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DeduplicationKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ConversationKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EncryptedPayload = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeaseOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PayloadExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_ZaloOaWebhookEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PageMessages_ZaloUniqueExternalMessage",
                table: "PageMessages",
                columns: new[] { "SocialChannelId", "ExternalMessageId" },
                unique: true,
                filter: "\"Platform\" = 6 AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaGroupMembers_PageConversationId_UserExternalId",
                table: "ZaloOaGroupMembers",
                columns: new[] { "PageConversationId", "UserExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaGroupMembers_UserExternalId",
                table: "ZaloOaGroupMembers",
                column: "UserExternalId");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaVerifiedInteractions_OaExternalId_UserExternalId_Kind",
                table: "ZaloOaVerifiedInteractions",
                columns: new[] { "OaExternalId", "UserExternalId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaWebhookEvents_ConversationKey_CreatedAt_Id",
                table: "ZaloOaWebhookEvents",
                columns: new[] { "ConversationKey", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaWebhookEvents_DeduplicationKey",
                table: "ZaloOaWebhookEvents",
                column: "DeduplicationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaWebhookEvents_PayloadExpiresAt",
                table: "ZaloOaWebhookEvents",
                column: "PayloadExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloOaWebhookEvents_Status_NextAttemptAt_CreatedAt",
                table: "ZaloOaWebhookEvents",
                columns: new[] { "Status", "NextAttemptAt", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloOaGroupMembers");

            migrationBuilder.DropTable(
                name: "ZaloOaVerifiedInteractions");

            migrationBuilder.DropTable(
                name: "ZaloOaWebhookEvents");

            migrationBuilder.DropIndex(
                name: "IX_PageMessages_ZaloUniqueExternalMessage",
                table: "PageMessages");

            migrationBuilder.DropColumn(
                name: "Platform",
                table: "PageMessages");

            migrationBuilder.DropColumn(
                name: "SenderName",
                table: "PageMessages");

            migrationBuilder.DropColumn(
                name: "ConversationKind",
                table: "PageConversations");

            migrationBuilder.DropColumn(
                name: "GroupName",
                table: "PageConversations");

            migrationBuilder.DropColumn(
                name: "ProfileFetchedAt",
                table: "PageConversations");

        }
    }
}
