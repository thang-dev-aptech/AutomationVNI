using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

public partial class AddZaloOaQuotedMessage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "QuotedExternalMessageId", table: "PageMessages", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>(name: "QuotedExternalMessageId", table: "ZaloOaOutboundAttempts", type: "character varying(500)", maxLength: 500, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "QuotedExternalMessageId", table: "PageMessages");
        migrationBuilder.DropColumn(name: "QuotedExternalMessageId", table: "ZaloOaOutboundAttempts");
    }
}
