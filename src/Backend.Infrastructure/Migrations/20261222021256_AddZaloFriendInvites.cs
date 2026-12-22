using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddZaloFriendInvites : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SystemKey",
                table: "CrmTags",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FriendInviteBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ClientRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PauseReason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ConsentConfirmedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_FriendInviteBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FriendInviteItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    PhoneE164 = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Message = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PeerId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PossibleDuplicate = table.Column<bool>(type: "boolean", nullable: false),
                    StatusAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_FriendInviteItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FriendInviteMarks",
                columns: table => new
                {
                    PhoneE164 = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CrmCustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeerId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nonce = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FriendInviteMarks", x => x.PhoneE164);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrmTags_SystemKey",
                table: "CrmTags",
                column: "SystemKey",
                unique: true,
                filter: "\"SystemKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteBatches_ClientRequestId",
                table: "FriendInviteBatches",
                column: "ClientRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteBatches_SocialChannelId",
                table: "FriendInviteBatches",
                column: "SocialChannelId",
                unique: true,
                filter: "\"Status\" IN ('running', 'paused')");

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteItems_BatchId_Position",
                table: "FriendInviteItems",
                columns: new[] { "BatchId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteItems_CrmCustomerId",
                table: "FriendInviteItems",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteMarks_CrmCustomerId",
                table: "FriendInviteMarks",
                column: "CrmCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_FriendInviteMarks_SocialChannelId_PeerId",
                table: "FriendInviteMarks",
                columns: new[] { "SocialChannelId", "PeerId" },
                unique: true,
                filter: "\"PeerId\" IS NOT NULL");

            // Thẻ hệ thống "Không liên hệ Zalo": gắn khoá cho thẻ đang dùng cũ nhất cùng tên, không có thì tạo.
            // CRM cũ không chặn được hai thẻ cùng tên tạo cùng lúc: khách và hội thoại của các thẻ trùng được chuyển sang
            // thẻ hệ thống rồi mới gỡ thẻ trùng, để không ai đã xin đừng liên hệ bị bỏ sót.
            migrationBuilder.Sql("""
                UPDATE "CrmTags" SET "SystemKey" = 'zalo-no-contact'
                WHERE "Id" = (
                    SELECT "Id" FROM "CrmTags"
                    WHERE lower(btrim("Name")) = lower('Không liên hệ Zalo') AND "IsDeleted" = false
                    ORDER BY "CreatedAt", "Id" LIMIT 1);
                INSERT INTO "CrmTags" ("Id", "Name", "Color", "CreatedAt", "IsDeleted", "SystemKey")
                SELECT gen_random_uuid(), 'Không liên hệ Zalo', '#607D8B', now(), false, 'zalo-no-contact'
                WHERE NOT EXISTS (SELECT 1 FROM "CrmTags" WHERE "SystemKey" = 'zalo-no-contact');

                CREATE TEMP TABLE zalo_no_contact_duplicates AS
                SELECT dup."Id" AS dup_id, keep."Id" AS keep_id
                FROM "CrmTags" dup JOIN "CrmTags" keep ON keep."SystemKey" = 'zalo-no-contact'
                WHERE dup."Id" <> keep."Id" AND dup."IsDeleted" = false AND lower(btrim(dup."Name")) = lower('Không liên hệ Zalo');

                INSERT INTO "CrmCustomerTagLinks" ("Id", "CrmCustomerId", "CrmTagId", "CreatedAt", "IsDeleted")
                SELECT gen_random_uuid(), link."CrmCustomerId", d.keep_id, now(), false
                FROM "CrmCustomerTagLinks" link JOIN zalo_no_contact_duplicates d ON d.dup_id = link."CrmTagId"
                WHERE link."IsDeleted" = false
                GROUP BY link."CrmCustomerId", d.keep_id
                ON CONFLICT DO NOTHING;
                INSERT INTO "CrmTagLinks" ("Id", "CrmTagId", "TargetType", "TargetId", "CreatedAt", "IsDeleted")
                SELECT gen_random_uuid(), d.keep_id, link."TargetType", link."TargetId", now(), false
                FROM "CrmTagLinks" link JOIN zalo_no_contact_duplicates d ON d.dup_id = link."CrmTagId"
                WHERE link."IsDeleted" = false
                GROUP BY d.keep_id, link."TargetType", link."TargetId"
                ON CONFLICT DO NOTHING;

                UPDATE "CrmCustomerTagLinks" SET "IsDeleted" = true, "DeletedAt" = now()
                WHERE "IsDeleted" = false AND "CrmTagId" IN (SELECT dup_id FROM zalo_no_contact_duplicates);
                UPDATE "CrmTagLinks" SET "IsDeleted" = true, "DeletedAt" = now()
                WHERE "IsDeleted" = false AND "CrmTagId" IN (SELECT dup_id FROM zalo_no_contact_duplicates);
                UPDATE "CrmTags" SET "IsDeleted" = true, "DeletedAt" = now()
                WHERE "Id" IN (SELECT dup_id FROM zalo_no_contact_duplicates);
                DROP TABLE zalo_no_contact_duplicates;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FriendInviteBatches");

            migrationBuilder.DropTable(
                name: "FriendInviteItems");

            migrationBuilder.DropTable(
                name: "FriendInviteMarks");

            migrationBuilder.DropIndex(
                name: "IX_CrmTags_SystemKey",
                table: "CrmTags");

            migrationBuilder.DropColumn(
                name: "SystemKey",
                table: "CrmTags");
        }
    }
}
