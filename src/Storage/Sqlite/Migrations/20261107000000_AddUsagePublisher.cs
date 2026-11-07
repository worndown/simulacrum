using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulacrum.AI.Storage.Sqlite.Migrations;

/// <summary>Adds model publisher attribution without guessing developers for historical usage.</summary>
public partial class AddUsagePublisher : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Publisher",
            table: "UsageRecords",
            type: "TEXT",
            nullable: false,
            defaultValue: "unknown");

        migrationBuilder.CreateIndex(
            name: "IX_UsageRecords_Publisher",
            table: "UsageRecords",
            column: "Publisher");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_UsageRecords_Publisher", table: "UsageRecords");
        migrationBuilder.DropColumn(name: "Publisher", table: "UsageRecords");
    }
}
