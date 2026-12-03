using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>The files flock writes to the read-only allowlist mirror.</summary>
public sealed class AllowlistWriterTests
{
    private static readonly Guid Request = Guid.Parse("7d0c1d2e-0000-4000-8000-000000000001");

    private static PackageVersionRecord Version(string version, PackageState state, string? alternative = null) => new()
    {
        Ecosystem = "npm",
        Name = "left-pad",
        Version = version,
        State = state,
        Integrity = "sha512-XI5M==",
        Reason = "Tiny \"and\" stable",
        Alternative = alternative,
        DecidedById = "keycloak:shepherd",
        DecidedByName = "Shepherd",
        RequestId = Request,
        UpdatedAt = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void A_package_is_one_yaml_file_with_every_version_newest_first()
    {
        var file = AllowlistWriter.Render("npm", "left-pad", [Version("1.2.0", PackageState.Approved), Version("1.10.0", PackageState.Rejected, "pkg:npm/left-pad@1.2.0")]);

        Assert.Equal("npm/left-pad.yaml", file.Path);
        Assert.Equal(
            """
            # Written by flock. A read-only mirror for audit: decisions are made in flock, not here.
            name: "left-pad"
            versions:
              - version: "1.10.0"
                state: rejected
                hash: "sha512-XI5M=="
                decided_by: "Shepherd"
                decided_by_id: "keycloak:shepherd"
                decided_at: "2026-12-03T09:00:00Z"
                request: "7d0c1d2e-0000-4000-8000-000000000001"
                reason: "Tiny \"and\" stable"
                alternative: "pkg:npm/left-pad@1.2.0"
              - version: "1.2.0"
                state: approved
                hash: "sha512-XI5M=="
                decided_by: "Shepherd"
                decided_by_id: "keycloak:shepherd"
                decided_at: "2026-12-03T09:00:00Z"
                request: "7d0c1d2e-0000-4000-8000-000000000001"
                reason: "Tiny \"and\" stable"

            """.ReplaceLineEndings("\n"),
            file.Content);
    }

    [Fact]
    public void Scoped_packages_live_in_a_folder_per_scope()
    {
        Assert.Equal("npm/@types/node.yaml", AllowlistWriter.Render("npm", "@types/node", [Version("22.2.0", PackageState.Approved)]).Path);
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("a/../../b")]
    [InlineData("")]
    public void Names_that_could_escape_the_ecosystem_folder_are_refused(string name)
    {
        Assert.Throws<ArgumentException>(() => AllowlistWriter.Render("npm", name, [Version("1.0.0", PackageState.Approved)]));
    }

    [Fact]
    public void States_use_the_allowlist_schema_names()
    {
        var file = AllowlistWriter.Render("npm", "left-pad", [Version("1.0.0", PackageState.MissingUpstream), Version("1.1.0", PackageState.Quarantined)]);

        Assert.Contains("state: missing_upstream", file.Content, StringComparison.Ordinal);
        Assert.Contains("state: quarantined", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Control_characters_in_free_text_cannot_break_the_yaml()
    {
        var record = Version("1.0.0", PackageState.Rejected);
        record.Reason = "line one\nversions:\n  - injected";

        var file = AllowlistWriter.Render("npm", "left-pad", [record]);

        Assert.Contains("reason: \"line one\\nversions:\\n  - injected\"", file.Content, StringComparison.Ordinal);
    }
}
