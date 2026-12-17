using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPersonalPurgeJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ZaloPersonalPurgeJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Cutoff = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastErrorCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConversationsDeleted = table.Column<int>(type: "integer", nullable: false),
                    MessagesDeleted = table.Column<int>(type: "integer", nullable: false),
                    OtherRowsDeleted = table.Column<int>(type: "integer", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalPurgeJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalPurgeJobs_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrmCustomerPhoneSuggestions_SourceMessageId",
                table: "CrmCustomerPhoneSuggestions",
                column: "SourceMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPurgeJobs_OneOpenPerChannel",
                table: "ZaloPersonalPurgeJobs",
                column: "SocialChannelId",
                unique: true,
                filter: "\"Status\" <> 'xong'");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPurgeJobs_SocialChannelId_Status",
                table: "ZaloPersonalPurgeJobs",
                columns: new[] { "SocialChannelId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPurgeJobs_Status_NextAttemptAt",
                table: "ZaloPersonalPurgeJobs",
                columns: new[] { "Status", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalPurgeJobs");

            migrationBuilder.DropIndex(
                name: "IX_CrmCustomerPhoneSuggestions_SourceMessageId",
                table: "CrmCustomerPhoneSuggestions");
        }
    }
}
