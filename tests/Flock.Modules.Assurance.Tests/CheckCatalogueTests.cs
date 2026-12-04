using System.Text.Json.Nodes;
using Flock.Modules.Assurance.Services;

namespace Flock.Modules.Assurance.Tests;

/// <summary>
/// Sprint 14: the check catalogue says, for every check flock publishes, what it proves and what it leaves to a
/// person, so a collector for any GRC platform can map it as partial coverage without overclaiming.
/// </summary>
public sealed class CheckCatalogueTests
{
    private static readonly JsonObject Catalogue = CheckCatalogue.Document();

    private static IEnumerable<JsonObject> Checks => Catalogue["checks"]!.AsArray().Select(c => c!.AsObject());

    [Fact]
    public void Every_published_check_is_described_once()
    {
        var ids = Checks.Select(c => c["id"]!.GetValue<string>()).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(CheckIds.All.Concat(AppCheckIds.All).Order(StringComparer.Ordinal), ids.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_check_says_what_it_proves_and_what_it_leaves_out()
    {
        Assert.Equal("flock.evidence.catalogue/v1", Catalogue["schema"]!.GetValue<string>());
        var themes = Catalogue["themes"]!.AsArray().Select(t => t!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (var check in Checks)
        {
            var id = check["id"]!.GetValue<string>();
            Assert.Contains(check["scope"]!.GetValue<string>(), new[] { "platform", "application" });
            Assert.Equal(id.StartsWith("supplychain.app.", StringComparison.Ordinal) ? "application" : "platform", check["scope"]!.GetValue<string>());
            Assert.Contains(check["theme"]!.GetValue<string>(), themes);
            foreach (var field in new[] { "title", "passesWhen", "proves", "leavesOut" })
            {
                Assert.False(string.IsNullOrWhiteSpace(check[field]?.GetValue<string>()), $"{id} has no {field}");
            }

            Assert.Equal("part", check["coverage"]!.GetValue<string>());
        }
    }

    [Fact]
    public void The_egress_check_is_manual_and_says_so()
    {
        var egress = Checks.Single(c => c["id"]!.GetValue<string>() == CheckIds.BypassBlocked);

        Assert.Equal("manual", egress["evaluation"]!.GetValue<string>());
        Assert.All(Checks.Where(c => c != egress), c => Assert.Equal("automatic", c["evaluation"]!.GetValue<string>()));
    }
}
