using System.Text.Json.Nodes;

namespace Flock.Maintenance.Tests;

/// <summary>Upstream change tracking: what a registry answers today, compared with what flock's fixtures recorded.</summary>
public sealed class DriftTests
{
    private static readonly HashSet<string> Maps = ["versions", "time"];

    private static IReadOnlySet<string> Shape(string json) => UpstreamDrift.Shape(JsonNode.Parse(json)!, Maps);

    [Fact]
    public void New_versions_are_not_drift()
    {
        var recorded = Shape("""{"versions":{"1.0.0":{"dist":{"integrity":"x"}}},"time":{"1.0.0":"t"}}""");
        var live = Shape("""{"versions":{"1.0.0":{"dist":{"integrity":"x"}},"2.0.0":{"dist":{"integrity":"y"}}},"time":{"1.0.0":"t","2.0.0":"u"}}""");

        Assert.Equal(recorded, live);
    }

    [Fact]
    public void A_removed_field_is_named_by_its_path()
    {
        var drift = UpstreamDrift.Compare(
            Shape("""{"versions":{"1.0.0":{"dist":{"integrity":"x","shasum":"s"}}}}"""),
            Shape("""{"versions":{"1.0.0":{"dist":{"shasum":"s"}}}}"""));

        Assert.Equal(["versions.*.dist.integrity"], drift.Removed);
        Assert.Empty(drift.Added);
    }

    [Fact]
    public void Arrays_are_compared_by_the_shape_of_their_items()
    {
        var drift = UpstreamDrift.Compare(
            Shape("""{"files":[{"filename":"a","hashes":{"sha256":"x"}}]}"""),
            Shape("""{"files":[{"filename":"a","hashes":{"sha256":"x"},"provenance":null},{"filename":"b","hashes":{"sha256":"y"}}]}"""));

        Assert.Empty(drift.Removed);
        Assert.Equal(["files[].provenance"], drift.Added);
    }

    [Fact]
    public async Task The_recorded_registries_have_no_drift_from_their_own_fixtures()
    {
        var results = await new UpstreamDrift(Recorded.All(), Flock.Tests.Fixtures.RecordedUpstream.Fixture()).RunAsync(CancellationToken.None);

        Assert.NotEmpty(results);
        Assert.All(results, r =>
        {
            Assert.Null(r.Error);
            Assert.Empty(r.Removed);
            Assert.Empty(r.Added);
        });
    }
}
