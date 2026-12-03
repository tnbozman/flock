using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.Postgres.Insights
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "insights");

            migrationBuilder.CreateTable(
                name: "audit_entries",
                schema: "insights",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Source = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Subject = table.Column<string>(type: "character varying(640)", maxLength: 640, nullable: false),
                    Actor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Summary = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    Data = table.Column<string>(type: "text", nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OccurredAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_entries", x => x.EventId);
                });

            migrationBuilder.CreateTable(
                name: "item_facts",
                schema: "insights",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Tier = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Signals = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Direct = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_item_facts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "request_facts",
                schema: "insights",
                columns: table => new
                {
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ecosystem = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Project = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SubmittedAtMs = table.Column<long>(type: "bigint", nullable: false),
                    Tier = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ToReviewCount = table.Column<int>(type: "integer", nullable: false),
                    BlockedCount = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    DecidedAtMs = table.Column<long>(type: "bigint", nullable: true),
                    AutoApproved = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_request_facts", x => x.RequestId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_OccurredAtMs",
                schema: "insights",
                table: "audit_entries",
                column: "OccurredAtMs");

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_Subject",
                schema: "insights",
                table: "audit_entries",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_Type_OccurredAtMs",
                schema: "insights",
                table: "audit_entries",
                columns: new[] { "Type", "OccurredAtMs" });

            migrationBuilder.CreateIndex(
                name: "IX_item_facts_RequestId",
                schema: "insights",
                table: "item_facts",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_request_facts_SubmittedAtMs",
                schema: "insights",
                table: "request_facts",
                column: "SubmittedAtMs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_entries",
                schema: "insights");

            migrationBuilder.DropTable(
                name: "item_facts",
                schema: "insights");

            migrationBuilder.DropTable(
                name: "request_facts",
                schema: "insights");
        }
    }
}
