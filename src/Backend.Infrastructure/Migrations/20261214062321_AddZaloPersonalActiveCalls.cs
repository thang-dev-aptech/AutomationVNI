using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPersonalActiveCalls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ZaloPersonalActiveCalls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nonce = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    GrantedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NotAfter = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ErrorCode = table.Column<int>(type: "integer", nullable: true),
                    ResultAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalActiveCalls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalActiveCalls_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalActiveCalls_ZaloPersonalDevices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "ZaloPersonalDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalActiveCallStates",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    HaltReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    HaltSeq = table.Column<int>(type: "integer", nullable: false),
                    HaltAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LegacyQuietUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalActiveCallStates", x => x.SocialChannelId);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalActiveCallStates_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalHandoffs",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    HadLegacy = table.Column<bool>(type: "boolean", nullable: false),
                    HaltReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalHandoffs", x => x.DeviceId);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalHandoffs_ZaloPersonalDevices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "ZaloPersonalDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalActiveCalls_DeviceId",
                table: "ZaloPersonalActiveCalls",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalActiveCalls_SocialChannelId_GrantedAt",
                table: "ZaloPersonalActiveCalls",
                columns: new[] { "SocialChannelId", "GrantedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalActiveCalls_SocialChannelId_Nonce",
                table: "ZaloPersonalActiveCalls",
                columns: new[] { "SocialChannelId", "Nonce" },
                unique: true);

            // Thiết bị đã bị thu hồi trước khi có sổ lời gọi có thể đã chạy tiện ích 1.3 mà CRM không có bằng chứng.
            // Kênh nào có thiết bị như vậy bị dừng an toàn và phải chờ qua giờ + ngày Việt Nam mới, tính theo giờ migration.
            migrationBuilder.Sql("""
                INSERT INTO "ZaloPersonalActiveCallStates"
                    ("SocialChannelId", "HaltReason", "HaltSeq", "HaltAt", "UpdatedAt", "LegacyQuietUntil")
                SELECT c."Id", 'chua-ban-giao', 1, now(), now(),
                    (date_trunc('day', (now() + interval '65 minutes') AT TIME ZONE 'Asia/Ho_Chi_Minh') + interval '1 day')
                        AT TIME ZONE 'Asia/Ho_Chi_Minh'
                FROM "SocialChannels" c
                WHERE EXISTS (SELECT 1 FROM "ZaloPersonalDevices" d
                              WHERE d."SocialChannelId" = c."Id" AND d."RevokedAt" IS NOT NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalActiveCalls");

            migrationBuilder.DropTable(
                name: "ZaloPersonalActiveCallStates");

            migrationBuilder.DropTable(
                name: "ZaloPersonalHandoffs");
        }
    }
}
