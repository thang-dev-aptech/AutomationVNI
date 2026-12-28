using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPersonalPeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FromPersonId",
                table: "ZaloPersonalSendAttempts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ZaloPersonalPeople",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    ZaloUserId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SearchName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AvatarUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsFriend = table.Column<bool>(type: "boolean", nullable: false),
                    PhotoBlocked = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalPeople", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalPeople_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZaloPersonalPeopleShares",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Choice = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ChangedByDeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastListGrantedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalPeopleShares", x => x.SocialChannelId);
                    table.ForeignKey(
                        name: "FK_ZaloPersonalPeopleShares_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPeople_SocialChannelId_ZaloUserId",
                table: "ZaloPersonalPeople",
                columns: new[] { "SocialChannelId", "ZaloUserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalPeople");

            migrationBuilder.DropTable(
                name: "ZaloPersonalPeopleShares");

            migrationBuilder.DropColumn(
                name: "FromPersonId",
                table: "ZaloPersonalSendAttempts");
        }
    }
}
