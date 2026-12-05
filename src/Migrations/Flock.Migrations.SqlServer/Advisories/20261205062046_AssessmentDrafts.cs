using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.SqlServer.Advisories
{
    /// <inheritdoc />
    public partial class AssessmentDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AsDrafted",
                schema: "advisories",
                table: "assessments",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DraftNoteId",
                schema: "advisories",
                table: "assessments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DraftedBy",
                schema: "advisories",
                table: "assessments",
                type: "nvarchar(512)",
                maxLength: 512,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AsDrafted",
                schema: "advisories",
                table: "assessments");

            migrationBuilder.DropColumn(
                name: "DraftNoteId",
                schema: "advisories",
                table: "assessments");

            migrationBuilder.DropColumn(
                name: "DraftedBy",
                schema: "advisories",
                table: "assessments");
        }
    }
}
