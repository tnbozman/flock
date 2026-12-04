using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flock.Migrations.SqlServer.Assurance
{
    /// <inheritdoc />
    public partial class ReleasesAndExposure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "exposures",
                schema: "assurance",
                columns: table => new
                {
                    GroupKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Digest = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChangedAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_exposures", x => x.GroupKey);
                });

            migrationBuilder.CreateTable(
                name: "fix_clocks",
                schema: "assurance",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(640)", maxLength: 640, nullable: false),
                    SinceMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fix_clocks", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "release_components",
                schema: "assurance",
                columns: table => new
                {
                    ReleaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Purl = table.Column<string>(type: "nvarchar(640)", maxLength: 640, nullable: false),
                    Type = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_release_components", x => new { x.ReleaseId, x.Purl });
                });

            migrationBuilder.CreateTable(
                name: "releases",
                schema: "assurance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Environment = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Components = table.Column<int>(type: "int", nullable: false),
                    Unidentified = table.Column<int>(type: "int", nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RecordedAtMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_releases", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_releases_GroupKey_Environment_RecordedAtMs",
                schema: "assurance",
                table: "releases",
                columns: new[] { "GroupKey", "Environment", "RecordedAtMs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "exposures",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "fix_clocks",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "release_components",
                schema: "assurance");

            migrationBuilder.DropTable(
                name: "releases",
                schema: "assurance");
        }
    }
}
