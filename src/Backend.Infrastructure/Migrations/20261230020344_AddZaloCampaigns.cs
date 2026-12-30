using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloCampaigns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CampaignClaimedToday",
                table: "ZaloPersonalSendStates",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "CampaignNotBefore",
                table: "ZaloPersonalSendStates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CampaignItemId",
                table: "ZaloPersonalSendAttempts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCampaign",
                table: "ZaloPersonalSendAttempts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ZaloCampaigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PauseReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PausedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Template = table.Column<string>(type: "text", nullable: false),
                    FallbackName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HasImage = table.Column<bool>(type: "boolean", nullable: false),
                    CreatorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatorName = table.Column<string>(type: "text", nullable: false),
                    AccountName = table.Column<string>(type: "text", nullable: false),
                    SenderUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderName = table.Column<string>(type: "text", nullable: false),
                    StartAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FromMinute = table.Column<int>(type: "integer", nullable: false),
                    ToMinute = table.Column<int>(type: "integer", nullable: false),
                    StopAfter = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloCampaigns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloCampaigns_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloCampaignImages",
                columns: table => new
                {
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    Extension = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Size = table.Column<int>(type: "integer", nullable: false),
                    EncryptedContent = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloCampaignImages", x => x.CampaignId);
                    table.ForeignKey(
                        name: "FK_ZaloCampaignImages_ZaloCampaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "ZaloCampaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloCampaignItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsGroup = table.Column<bool>(type: "boolean", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    EverUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    ResentManually = table.Column<bool>(type: "boolean", nullable: false),
                    Gone = table.Column<bool>(type: "boolean", nullable: false),
                    FirstUnreceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloCampaignItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloCampaignItems_ZaloCampaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "ZaloCampaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_CampaignItemId",
                table: "ZaloPersonalSendAttempts",
                column: "CampaignItemId",
                filter: "\"CampaignItemId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloCampaignItems_CampaignId_PageConversationId",
                table: "ZaloCampaignItems",
                columns: new[] { "CampaignId", "PageConversationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloCampaignItems_SocialChannelId_Status",
                table: "ZaloCampaignItems",
                columns: new[] { "SocialChannelId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloCampaigns_CreatorUserId_RequestId",
                table: "ZaloCampaigns",
                columns: new[] { "CreatorUserId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloCampaigns_SocialChannelId_Status",
                table: "ZaloCampaigns",
                columns: new[] { "SocialChannelId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloCampaignImages");

            migrationBuilder.DropTable(
                name: "ZaloCampaignItems");

            migrationBuilder.DropTable(
                name: "ZaloCampaigns");

            migrationBuilder.DropIndex(
                name: "IX_ZaloPersonalSendAttempts_CampaignItemId",
                table: "ZaloPersonalSendAttempts");

            migrationBuilder.DropColumn(
                name: "CampaignClaimedToday",
                table: "ZaloPersonalSendStates");

            migrationBuilder.DropColumn(
                name: "CampaignNotBefore",
                table: "ZaloPersonalSendStates");

            migrationBuilder.DropColumn(
                name: "CampaignItemId",
                table: "ZaloPersonalSendAttempts");

            migrationBuilder.DropColumn(
                name: "IsCampaign",
                table: "ZaloPersonalSendAttempts");
        }
    }
}
