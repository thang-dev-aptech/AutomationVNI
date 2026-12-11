using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPersonal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ZaloPersonalDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalPairingCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalPairingCodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalSelectedChats",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ThreadId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    IsGroup = table.Column<bool>(type: "boolean", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SelectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SelectedByDeviceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalSelectedChats", x => new { x.SocialChannelId, x.IsGroup, x.ThreadId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalDevices_SocialChannelId_RevokedAt",
                table: "ZaloPersonalDevices",
                columns: new[] { "SocialChannelId", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalDevices_TokenHash",
                table: "ZaloPersonalDevices",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPairingCodes_CodeHash",
                table: "ZaloPersonalPairingCodes",
                column: "CodeHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPairingCodes_ExpiresAt_UsedAt",
                table: "ZaloPersonalPairingCodes",
                columns: new[] { "ExpiresAt", "UsedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalSelectedChats_SocialChannelId_IsGroup_ThreadId",
                table: "ZaloPersonalSelectedChats",
                columns: new[] { "SocialChannelId", "IsGroup", "ThreadId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalDevices");

            migrationBuilder.DropTable(
                name: "ZaloPersonalPairingCodes");

            migrationBuilder.DropTable(
                name: "ZaloPersonalSelectedChats");
        }
    }
}
