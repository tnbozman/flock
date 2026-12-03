using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;

namespace Flock.Providers.Oci.Tests;

/// <summary>Reading pull requests and image lists: names always carry their registry, versions are always digests.</summary>
public sealed class OciRequestAndImageListTests
{
    private static readonly IReadOnlyDictionary<string, OciRegistry> Registries = new OciProviderOptions().Registries;
    private const string Digest = RecordedUpstream.HelloWorldIndex;

    [Theory]
    [InlineData("docker.io/library/alpine/manifests/3.20", "docker.io/library/alpine", "3.20", ContentKind.Manifest)]
    [InlineData("docker.io/alpine/manifests/latest", "docker.io/library/alpine", "latest", ContentKind.Manifest)]
    [InlineData("ghcr.io/acme/api/manifests/" + Digest, "ghcr.io/acme/api", Digest, ContentKind.Manifest)]
    [InlineData("docker.io/library/alpine/blobs/" + Digest, "docker.io/library/alpine", Digest, ContentKind.Blob)]
    [InlineData("docker.io/acme/manifests-tool/manifests/1.0", "docker.io/acme/manifests-tool", "1.0", ContentKind.Manifest)]
    public void Pulls_are_content_requests(string path, string name, string reference, ContentKind kind)
    {
        var request = Assert.IsType<ContentRequest>(OciRequestParser.Parse(path, Registries));

        Assert.Equal(new ContentRequest(name, reference, kind), request);
    }

    [Theory]
    [InlineData("docker.io/library/alpine/tags/list")]
    [InlineData("_catalog")]
    [InlineData("docker.io/library/alpine/blobs/uploads/")]
    [InlineData("docker.io/library/alpine/blobs/latest")]
    [InlineData("library/alpine/manifests/latest")]
    [InlineData("evil.example.com/app/manifests/latest")]
    [InlineData("docker.io/Library/Alpine/manifests/latest")]
    [InlineData("docker.io/library/alpine/manifests/sha256:short")]
    public void Anything_else_is_not_served(string path)
    {
        Assert.IsType<UnsupportedRequest>(OciRequestParser.Parse(path, Registries));
    }

    [Fact]
    public void An_image_list_pins_digests_from_dockerfiles_compose_files_and_manifests()
    {
        var content = $"""
            FROM golang:1.25@{Digest} AS build
            FROM build AS test
            FROM gcr.io/distroless/static@{Digest}
            ---
            services:
              db:
                image: "postgres:17@{Digest}"
              cache:
                image: redis:7
            spec:
              containers:
                - image: ghcr.io/acme/api@{Digest}
                - image: myregistry.example.com/team/app@{Digest}
            """;

        var lockfile = ImageListReader.Read(content, Registries);

        Assert.Equal(
            ["docker.io/library/golang", "docker.io/library/postgres", "gcr.io/distroless/static", "ghcr.io/acme/api"],
            lockfile.Packages.Select(p => p.Name));
        Assert.All(lockfile.Packages, p =>
        {
            Assert.Equal(Digest, p.Version);
            Assert.Equal(OciNames.Integrity(Digest), p.Integrity);
            Assert.True(p.Direct);
        });
        Assert.Contains(lockfile.Skipped, s => s.StartsWith("redis:7 is named by tag", StringComparison.Ordinal));
        Assert.Contains(lockfile.Skipped, s => s.StartsWith("myregistry.example.com/team/app@", StringComparison.Ordinal));
        Assert.DoesNotContain(lockfile.Skipped, s => s.StartsWith("build", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_with_no_images_is_not_an_image_list()
    {
        var ex = Assert.Throws<InvalidLockfileException>(() => ImageListReader.Read("{\"lockfileVersion\": 3}", Registries));

        Assert.Contains("name@sha256:", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_digest_is_its_own_hash()
    {
        var integrity = OciNames.Integrity(Digest);

        Assert.Equal("sha256", integrity.Algorithm);
        Assert.Equal(Digest, OciNames.Digest(integrity));
    }
}
