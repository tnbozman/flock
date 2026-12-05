using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.Postgres.Agents
{
    /// <inheritdoc />
    public partial class Drafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DraftAdvisoryIds",
                schema: "agents",
                table: "notes",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DraftDays",
                schema: "agents",
                table: "notes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DraftRationale",
                schema: "agents",
                table: "notes",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DraftAdvisoryIds",
                schema: "agents",
                table: "notes");

            migrationBuilder.DropColumn(
                name: "DraftDays",
                schema: "agents",
                table: "notes");

            migrationBuilder.DropColumn(
                name: "DraftRationale",
                schema: "agents",
                table: "notes");
        }
    }
}
