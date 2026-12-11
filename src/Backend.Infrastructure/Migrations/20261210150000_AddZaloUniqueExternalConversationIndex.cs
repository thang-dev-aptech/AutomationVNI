using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

public partial class AddZaloUniqueExternalConversationIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.CreateIndex(name: "IX_PageConversations_ZaloUniqueExternalConversation",
            table: "PageConversations", columns: new[] { "SocialChannelId", "ExternalConversationId" },
            unique: true, filter: "\"ExternalConversationId\" LIKE 'zalo-%' AND \"IsDeleted\" = false");

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropIndex(name: "IX_PageConversations_ZaloUniqueExternalConversation", table: "PageConversations");
}
