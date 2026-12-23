using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddFriendInviteMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "PhoneE164",
                table: "FriendInviteItems",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AlterColumn<Guid>(
                name: "CrmCustomerId",
                table: "FriendInviteItems",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "GroupThreadId",
                table: "FriendInviteItems",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MemberName",
                table: "FriendInviteItems",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FriendInviteMemberMarks",
                columns: table => new
                {
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeerId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nonce = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FriendInviteMemberMarks", x => new { x.SocialChannelId, x.PeerId });
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_FriendInviteItems_Person",
                table: "FriendInviteItems",
                sql: "(\"CrmCustomerId\" IS NOT NULL AND \"PhoneE164\" IS NOT NULL AND \"GroupThreadId\" IS NULL) OR (\"CrmCustomerId\" IS NULL AND \"PhoneE164\" IS NULL AND \"PeerId\" IS NOT NULL AND \"GroupThreadId\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dòng mời từ nhóm không có khách và số: bản cũ không đọc được, nên bỏ thay vì gán khách giả.
            migrationBuilder.Sql("DELETE FROM \"FriendInviteItems\" WHERE \"CrmCustomerId\" IS NULL;");

            migrationBuilder.DropTable(
                name: "FriendInviteMemberMarks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FriendInviteItems_Person",
                table: "FriendInviteItems");

            migrationBuilder.DropColumn(
                name: "GroupThreadId",
                table: "FriendInviteItems");

            migrationBuilder.DropColumn(
                name: "MemberName",
                table: "FriendInviteItems");

            migrationBuilder.AlterColumn<string>(
                name: "PhoneE164",
                table: "FriendInviteItems",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CrmCustomerId",
                table: "FriendInviteItems",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
