using Flock.Providers.Sdk;

namespace Flock.Providers.Npm.Tests;

public sealed class NpmRequestParserTests
{
    [Theory]
    [InlineData("left-pad", "left-pad", null)]
    [InlineData("@types%2fnode", "@types/node", null)]
    [InlineData("@types%2Fnode", "@types/node", null)]
    [InlineData("@types/node", "@types/node", null)]
    [InlineData("left-pad/1.3.0", "left-pad", "1.3.0")]
    [InlineData("JSONStream", "JSONStream", null)]
    public void Metadata_paths(string path, string name, string? version)
    {
        Assert.Equal(new MetadataRequest(name, version), NpmRequestParser.Parse(path));
    }

    [Theory]
    [InlineData("left-pad/-/left-pad-1.3.0.tgz", "left-pad", "1.3.0")]
    [InlineData("@types/node/-/node-22.0.0.tgz", "@types/node", "22.0.0")]
    [InlineData("@types%2fnode/-/node-22.0.0-beta.1.tgz", "@types/node", "22.0.0-beta.1")]
    public void Tarball_paths(string path, string name, string version)
    {
        var request = Assert.IsType<ArtifactRequest>(NpmRequestParser.Parse(path));

        Assert.Equal(name, request.Name);
        Assert.Equal(version, request.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-/v1/search")]
    [InlineData("-/npm/v1/security/advisories/bulk")]
    [InlineData("@types")]
    [InlineData("left-pad/-/right-pad-1.0.0.tgz")]
    [InlineData("left-pad/-/left-pad-1.3.0.zip")]
    [InlineData("../etc/passwd")]
    [InlineData("left-pad/1.3.0/extra")]
    public void Everything_else_is_unsupported(string path)
    {
        Assert.IsType<UnsupportedRequest>(NpmRequestParser.Parse(path));
    }
}
