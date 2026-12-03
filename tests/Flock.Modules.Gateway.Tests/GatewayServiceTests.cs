using Flock.Modules.Gateway.Services;

namespace Flock.Modules.Gateway.Tests;

public sealed class GatewayServiceTests
{
    [Theory]
    [InlineData("npm", "left-pad", "1.3.0", "pkg:npm/left-pad@1.3.0")]
    [InlineData("npm", "@types/node", "22.0.0", "pkg:npm/%40types/node@22.0.0")]
    public void Package_urls_follow_the_purl_spec(string ecosystem, string name, string version, string purl)
    {
        Assert.Equal(purl, GatewayService.Purl(ecosystem, name, version));
    }
}
