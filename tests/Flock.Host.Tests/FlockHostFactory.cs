using Flock.BuildingBlocks.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Flock.Host.Tests;

/// <summary>Runs the real host against an in-memory SQLite database.</summary>
public sealed class FlockHostFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseSetting("ConnectionStrings:Flock", "unused");
        foreach (var (key, value) in IdentitySettings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            // Trust the test key instead of fetching each provider's published keys.
            services.PostConfigureAll<JwtBearerOptions>(o =>
            {
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration());
                o.TokenValidationParameters.IssuerSigningKey = TestTokens.Key;
            });
            services.AddSingleton<IDatabaseConfigurator>(new SqliteConfigurator(_connection));
            services.AddControllers().AddApplicationPart(typeof(ThrowingController).Assembly);
        });
    }

    /// <summary>A Keycloak realm and an Entra ID tenant, configured the way an operator would.</summary>
    public static readonly Dictionary<string, string> IdentitySettings = new()
    {
        ["Identity:Providers:keycloak:Kind"] = "Keycloak",
        ["Identity:Providers:keycloak:Authority"] = TestTokens.KeycloakIssuer,
        ["Identity:Providers:keycloak:ClientId"] = "flock-web",
        ["Identity:Providers:keycloak:Audiences:0"] = "flock-api",
        ["Identity:Providers:entra:Kind"] = "Entra",
        ["Identity:Providers:entra:TenantId"] = TestTokens.EntraTenant,
        ["Identity:Providers:entra:ClientId"] = TestTokens.EntraClient,
        ["Identity:Providers:entra:RoleMap:Flock.Reviewer"] = "flock.reviewer",
        ["Identity:Providers:entra:RoleMap:" + TestTokens.EntraReviewersGroup] = "flock.reviewer",
    };

    /// <summary>A client that sends <paramref name="token"/> as a bearer token.</summary>
    public HttpClient CreateClient(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _connection.Dispose();
    }

    private sealed class SqliteConfigurator(SqliteConnection connection) : IDatabaseConfigurator
    {
        public void Configure(DbContextOptionsBuilder options, string schema) => options.UseSqlite(connection);
    }
}

/// <summary>Test-only endpoint that fails, to exercise global exception handling.</summary>
[ApiController]
[AllowAnonymous]
[Route("__test/throw")]
public sealed class ThrowingController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => throw new InvalidOperationException("boom: secret internals");
}
