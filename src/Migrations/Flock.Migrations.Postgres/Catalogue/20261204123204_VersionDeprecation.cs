using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.Postgres.Catalogue
{
    /// <inheritdoc />
    public partial class VersionDeprecation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Deprecated",
                schema: "catalogue",
                table: "package_versions",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Deprecated",
                schema: "catalogue",
                table: "package_versions");
        }
    }
}
