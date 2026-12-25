using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPersonalSend : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExtensionVersion",
                table: "ZaloPersonalDevices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SendPollBusy",
                table: "ZaloPersonalDevices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "SendPollStartedAt",
                table: "ZaloPersonalDevices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ZaloPersonalSendAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EncryptedText = table.Column<string>(type: "text", nullable: true),
                    StaffUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ClientMessageId = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Resolution = table.Column<int>(type: "integer", nullable: false),
                    MatchedBy = table.Column<int>(type: "integer", nullable: false),
                    IsOpen = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ErrorCode = table.Column<int>(type: "integer", nullable: true),
                    Nonce = table.Column<Guid>(type: "uuid", nullable: true),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SettledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ZaloMessageId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedByName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    RetryOfAttemptId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalSendAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalSendAttempts_PageConversations_PageConversation~",
                        column: x => x.PageConversationId,
                        principalTable: "PageConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalSendAttempts_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalSendRefusedNonces",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nonce = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalSendRefusedNonces", x => new { x.SocialChannelId, x.Nonce });
                    table.ForeignKey(
                        name: "FK_ZaloPersonalSendRefusedNonces_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalSendStates",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    PauseReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PausedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Day = table.Column<DateOnly>(type: "date", nullable: true),
                    ClaimedToday = table.Column<int>(type: "integer", nullable: false),
                    LastClaimAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnknownStreak = table.Column<int>(type: "integer", nullable: false),
                    TurnAttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    TurnIdleMs = table.Column<int>(type: "integer", nullable: false),
                    TurnCheckedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalSendStates", x => x.SocialChannelId);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalSendStates_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_MessageId",
                table: "ZaloPersonalSendAttempts",
                column: "MessageId",
                unique: true,
                filter: "\"MessageId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_PageConversationId",
                table: "ZaloPersonalSendAttempts",
                column: "PageConversationId",
                unique: true,
                filter: "\"IsOpen\"");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_PageConversationId_CreatedAt",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "PageConversationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId",
                table: "ZaloPersonalSendAttempts",
                column: "SocialChannelId",
                unique: true,
                filter: "\"Status\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId_ClientMessageId",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "SocialChannelId", "ClientMessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId_CreatedAt",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "SocialChannelId", "CreatedAt" },
                filter: "\"IsOpen\" OR \"EncryptedText\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId_Nonce",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "SocialChannelId", "Nonce" },
                unique: true,
                filter: "\"Nonce\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId_RequestId",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "SocialChannelId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSendAttempts_SocialChannelId_Status_CreatedAt",
                table: "ZaloPersonalSendAttempts",
                columns: new[] { "SocialChannelId", "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalSendAttempts");

            migrationBuilder.DropTable(
                name: "ZaloPersonalSendRefusedNonces");

            migrationBuilder.DropTable(
                name: "ZaloPersonalSendStates");

            migrationBuilder.DropColumn(
                name: "ExtensionVersion",
                table: "ZaloPersonalDevices");

            migrationBuilder.DropColumn(
                name: "SendPollBusy",
                table: "ZaloPersonalDevices");

            migrationBuilder.DropColumn(
                name: "SendPollStartedAt",
                table: "ZaloPersonalDevices");
        }
    }
}
