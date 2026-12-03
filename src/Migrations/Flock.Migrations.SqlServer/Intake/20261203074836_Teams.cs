using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.SqlServer.Intake
{
    /// <inheritdoc />
    public partial class Teams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TeamId",
                schema: "intake",
                table: "requests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TeamName",
                schema: "intake",
                table: "requests",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_requests_TeamId",
                schema: "intake",
                table: "requests",
                column: "TeamId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_requests_TeamId",
                schema: "intake",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "TeamId",
                schema: "intake",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "TeamName",
                schema: "intake",
                table: "requests");
        }
    }
}
