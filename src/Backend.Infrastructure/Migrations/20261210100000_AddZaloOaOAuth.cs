using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

public partial class AddZaloOaOAuth : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ZaloOaOAuthStates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StateHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                AdminUserId = table.Column<Guid>(type: "uuid", nullable: false),
                BrowserBindingHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                EncryptedCodeVerifier = table.Column<string>(type: "text", nullable: false),
                ExtraJson = table.Column<string>(type: "text", nullable: true),
                ReconnectSocialChannelId = table.Column<Guid>(type: "uuid", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ConsumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<string>(type: "text", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<string>(type: "text", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DeletedBy = table.Column<string>(type: "text", nullable: true)
            }, constraints: table => table.PrimaryKey("PK_ZaloOaOAuthStates", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ZaloOaTokens",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SocialChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                EncryptedAccessToken = table.Column<string>(type: "text", nullable: false),
                EncryptedRefreshToken = table.Column<string>(type: "text", nullable: false),
                AccessTokenExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Version = table.Column<long>(type: "bigint", nullable: false),
                RefreshOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                RefreshLeaseUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                NextRefreshAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ConsecutiveTemporaryFailures = table.Column<int>(type: "integer", nullable: false),
                NeedsReconnect = table.Column<bool>(type: "boolean", nullable: false),
                RefreshOutcomeUnknown = table.Column<bool>(type: "boolean", nullable: false),
                ExtraJson = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<string>(type: "text", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<string>(type: "text", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DeletedBy = table.Column<string>(type: "text", nullable: true)
            }, constraints: table => table.PrimaryKey("PK_ZaloOaTokens", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_ZaloOaOAuthStates_StateHash", table: "ZaloOaOAuthStates", column: "StateHash", unique: true);
        migrationBuilder.CreateIndex(name: "IX_ZaloOaOAuthStates_ExpiresAt", table: "ZaloOaOAuthStates", column: "ExpiresAt");
        migrationBuilder.CreateIndex(name: "IX_ZaloOaTokens_SocialChannelId", table: "ZaloOaTokens", column: "SocialChannelId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_ZaloOaTokens_NeedsReconnect_AccessTokenExpiresAt_NextRefreshAttemptAt",
            table: "ZaloOaTokens", columns: new[] { "NeedsReconnect", "AccessTokenExpiresAt", "NextRefreshAttemptAt" });
        migrationBuilder.CreateIndex(name: "IX_SocialChannels_ActiveZaloOaId", table: "SocialChannels",
            columns: new[] { "Platform", "ExternalPageId" }, unique: true,
            filter: "\"Platform\" = 6 AND \"IsDeleted\" = false");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_SocialChannels_ActiveZaloOaId", table: "SocialChannels");
        migrationBuilder.DropTable(name: "ZaloOaTokens");
        migrationBuilder.DropTable(name: "ZaloOaOAuthStates");
    }
}
