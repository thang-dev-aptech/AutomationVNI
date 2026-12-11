using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

public partial class AddCrmPhoneDeletedByStaff : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "DeletedByStaff", table: "CrmCustomerPhoneSuggestions", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.Sql("UPDATE \"CrmCustomerPhoneSuggestions\" SET \"DeletedByStaff\" = true WHERE \"IsDeleted\" = true AND \"IsDismissed\" = true AND \"DeletedBy\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "DeletedByStaff", table: "CrmCustomerPhoneSuggestions");
}
