using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.SqlServer.Intake
{
    /// <inheritdoc />
    public partial class Evidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "NeedsAssessmentCount",
                schema: "intake",
                table: "requests",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Tier",
                schema: "intake",
                table: "requests",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Evidence",
                schema: "intake",
                table: "request_items",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lane",
                schema: "intake",
                table: "request_items",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tier",
                schema: "intake",
                table: "request_items",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NeedsAssessmentCount",
                schema: "intake",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "Tier",
                schema: "intake",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "Evidence",
                schema: "intake",
                table: "request_items");

            migrationBuilder.DropColumn(
                name: "Lane",
                schema: "intake",
                table: "request_items");

            migrationBuilder.DropColumn(
                name: "Tier",
                schema: "intake",
                table: "request_items");
        }
    }
}
