using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.Postgres.Assurance
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "assurance");

            migrationBuilder.CreateTable(
                name: "assurance_leases",
                schema: "assurance",
                columns: table => new
                {
                    Job = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Holder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ExpiresAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_assurance_leases", x => x.Job);
                });

            migrationBuilder.CreateTable(
                name: "facts",
                schema: "assurance",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Subject = table.Column<string>(type: "character varying(640)", maxLength: 640, nullable: false),
                    Actor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Projects = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Data = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    OccurredAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_facts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "group_members",
                schema: "assurance",
                columns: table => new
                {
                    GroupKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_group_members", x => new { x.GroupKey, x.Kind, x.Value });
                });

            migrationBuilder.CreateTable(
                name: "groups",
                schema: "assurance",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ParentKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OwnerTeamId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerTeamName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Criticality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    InternetFacing = table.Column<bool>(type: "boolean", nullable: false),
                    Environments = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_groups", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "risk_profiles",
                schema: "assurance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Document = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ApprovedById = table.Column<string>(type: "character varying(330)", maxLength: 330, nullable: false),
                    ApprovedByName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ApprovedAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_risk_profiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "sealed_days",
                schema: "assurance",
                columns: table => new
                {
                    Date = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Statement = table.Column<string>(type: "text", nullable: false),
                    Envelope = table.Column<string>(type: "text", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PreviousSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    KeyId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Passed = table.Column<int>(type: "integer", nullable: false),
                    Failed = table.Column<int>(type: "integer", nullable: false),
                    Changed = table.Column<bool>(type: "boolean", nullable: false),
                    SealedAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sealed_days", x => x.Date);
                });

            migrationBuilder.CreateIndex(
                name: "IX_facts_Kind_OccurredAtMs",
                schema: "assurance",
                table: "facts",
                columns: new[] { "Kind", "OccurredAtMs" });

            migrationBuilder.CreateIndex(
                name: "IX_facts_Kind_Subject",
                schema: "assurance",
                table: "facts",
                columns: new[] { "Kind", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_facts_OccurredAtMs",
                schema: "assurance",
                table: "facts",
                column: "OccurredAtMs");

            migrationBuilder.CreateIndex(
                name: "IX_group_members_Kind_Value",
                schema: "assurance",
                table: "group_members",
                columns: new[] { "Kind", "Value" });

            migrationBuilder.CreateIndex(
                name: "IX_groups_ParentKey",
                schema: "assurance",
                table: "groups",
                column: "ParentKey");

            migrationBuilder.CreateIndex(
                name: "IX_risk_profiles_ApprovedAtMs",
                schema: "assurance",
                table: "risk_profiles",
                column: "ApprovedAtMs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assurance_leases",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "facts",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "group_members",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "groups",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "risk_profiles",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "sealed_days",
                schema: "assurance");
        }
    }
}
