using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

public partial class WidenUserManagementAuditNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(name: "ActorName", table: "UserManagementAudits", type: "character varying(320)", maxLength: 320, nullable: true, oldClrType: typeof(string), oldType: "character varying(200)", oldMaxLength: 200, oldNullable: true);
        migrationBuilder.AlterColumn<string>(name: "TargetName", table: "UserManagementAudits", type: "character varying(320)", maxLength: 320, nullable: false, oldClrType: typeof(string), oldType: "character varying(200)", oldMaxLength: 200);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(name: "ActorName", table: "UserManagementAudits", type: "character varying(200)", maxLength: 200, nullable: true, oldClrType: typeof(string), oldType: "character varying(320)", oldMaxLength: 320, oldNullable: true);
        migrationBuilder.AlterColumn<string>(name: "TargetName", table: "UserManagementAudits", type: "character varying(200)", maxLength: 200, nullable: false, oldClrType: typeof(string), oldType: "character varying(320)", oldMaxLength: 320);
    }
}
