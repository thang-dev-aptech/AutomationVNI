using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloPurgeScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CustomersDeleted",
                table: "ZaloPersonalPurgeJobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "ZaloPersonalPurgeJobs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "lich-su");

            migrationBuilder.AddColumn<bool>(
                name: "TracksCustomers",
                table: "ZaloPersonalPurgeJobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ZaloPersonalPurgeTraces",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    RefId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToDelete = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZaloPersonalPurgeTraces", x => new { x.SocialChannelId, x.Kind, x.RefId });
                    table.ForeignKey(
                        name: "FK_ZaloPersonalPurgeTraces_SocialChannels_SocialChannelId",
                        column: x => x.SocialChannelId,
                        principalTable: "SocialChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZaloPersonalPurgeTraces_Kind_RefId",
                table: "ZaloPersonalPurgeTraces",
                columns: new[] { "Kind", "RefId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZaloPersonalPurgeTraces");

            migrationBuilder.DropColumn(
                name: "CustomersDeleted",
                table: "ZaloPersonalPurgeJobs");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "ZaloPersonalPurgeJobs");

            migrationBuilder.DropColumn(
                name: "TracksCustomers",
                table: "ZaloPersonalPurgeJobs");
        }
    }
}
