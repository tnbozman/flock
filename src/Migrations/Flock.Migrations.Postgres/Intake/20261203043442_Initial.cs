using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.Postgres.Intake
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "intake");

            migrationBuilder.CreateTable(
                name: "requests",
                schema: "intake",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Ecosystem = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Project = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Justification = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    RequestedById = table.Column<string>(type: "character varying(330)", maxLength: 330, nullable: false),
                    RequestedByName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TotalCount = table.Column<int>(type: "integer", nullable: false),
                    ToReviewCount = table.Column<int>(type: "integer", nullable: false),
                    BlockedCount = table.Column<int>(type: "integer", nullable: false),
                    Skipped = table.Column<string>(type: "text", nullable: false),
                    DecidedById = table.Column<string>(type: "character varying(330)", maxLength: 330, nullable: true),
                    DecidedByName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecisionReason = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "request_items",
                schema: "intake",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Integrity = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Direct = table.Column<bool>(type: "boolean", nullable: false),
                    Development = table.Column<bool>(type: "boolean", nullable: false),
                    Verdict = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Note = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_request_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_request_items_requests_RequestId",
                        column: x => x.RequestId,
                        principalSchema: "intake",
                        principalTable: "requests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_request_items_Name_Version",
                schema: "intake",
                table: "request_items",
                columns: new[] { "Name", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_request_items_RequestId",
                schema: "intake",
                table: "request_items",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_requests_Status",
                schema: "intake",
                table: "requests",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "request_items",
                schema: "intake");

            migrationBuilder.DropTable(
                name: "requests",
                schema: "intake");
        }
    }
}
