using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI.Tests;

public sealed class PyPIRequestParserTests
{
    [Theory]
    [InlineData("simple/six/", "six")]
    [InlineData("simple/six", "six")]
    [InlineData("simple/Python_Dateutil/", "python-dateutil")]
    [InlineData("simple/zope.interface/", "zope-interface")]
    public void A_project_page_is_metadata_for_the_normalised_name(string path, string name)
    {
        Assert.Equal(new MetadataRequest(name), PyPIRequestParser.Parse(path));
    }

    [Fact]
    public void A_file_path_is_an_artifact_of_one_release()
    {
        Assert.Equal(
            new ArtifactRequest("six", "1.17.0", "six-1.17.0-py2.py3-none-any.whl"),
            PyPIRequestParser.Parse("files/six/1.17.0/six-1.17.0-py2.py3-none-any.whl"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("simple/")]
    [InlineData("pypi/six/json")]
    [InlineData("simple/-bad-/")]
    [InlineData("files/six/1.17.0/setup.py")]
    [InlineData("files/six/1.17.0/..%2F..%2Fetc%2Fpasswd")]
    [InlineData("legacy/")]
    public void Anything_else_is_not_served(string path)
    {
        Assert.IsType<UnsupportedRequest>(PyPIRequestParser.Parse(path));
    }

    [Theory]
    [InlineData("six-1.17.0-py2.py3-none-any.whl", "1.17.0")]
    [InlineData("six-1.17.0.tar.gz", "1.17.0")]
    [InlineData("python-dateutil-2.9.0.post0.tar.gz", "2.9.0.post0")]
    [InlineData("python_dateutil-2.9.0.post0-py2.py3-none-any.whl", "2.9.0.post0")]
    [InlineData("zope.interface-7.2-cp313-cp313-manylinux_2_17_x86_64.whl", "7.2")]
    public void A_files_version_is_read_from_its_name(string file, string version)
    {
        Assert.Equal(version, PyPIProject.VersionOf(file, ["1.17.0", "2.9.0.post0", "7.2", "2.9.0"]));
    }
}
