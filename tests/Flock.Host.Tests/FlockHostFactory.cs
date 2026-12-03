using Flock.BuildingBlocks.Data;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Providers.Npm;
using Flock.Providers.NuGet;
using Flock.Providers.PyPI;
using Flock.Tests.Fixtures;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Flock.Host.Tests;

/// <summary>
/// Runs the real host against an in-memory SQLite database, or, when <c>FLOCK_TEST_POSTGRES</c>
/// holds a connection string, against a fresh Postgres database with the real migrations.
/// </summary>
public sealed class FlockHostFactory : WebApplicationFactory<Program>
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FLOCK_TEST_POSTGRES");
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly string _database = "flock_test_" + Guid.NewGuid().ToString("N");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseSetting("ConnectionStrings:Flock", Postgres is null ? "unused" : PostgresDatabase());
        foreach (var (key, value) in IdentitySettings.Concat(Settings))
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
            if (Postgres is null)
            {
                services.AddSingleton<IDatabaseConfigurator>(new SqliteConfigurator(_connection));
            }
            services.AddControllers().AddApplicationPart(typeof(ThrowingController).Assembly);

            // The npm registry, played back from recorded answers.
            services.Configure<HttpClientFactoryOptions>(NpmProvider.HttpClientName, o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Upstream));

            // The Python Package Index and its file host, played back from recorded answers.
            foreach (var client in new[] { PyPIProvider.HttpClientName, PyPIProvider.FilesHttpClientName })
            {
                services.Configure<HttpClientFactoryOptions>(client, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = PyPI));
            }

            // nuget.org's v3 API, played back from recorded answers.
            services.Configure<HttpClientFactoryOptions>(NuGetProvider.HttpClientName, o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = NuGet));

            // OSV, CISA KEV and FIRST EPSS, played back from fixtures/osv.
            foreach (var feed in new[] { "flock-advisories-osv", "flock-advisories-kev", "flock-advisories-epss" })
            {
                services.Configure<HttpClientFactoryOptions>(feed, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Feeds));
            }
        });
    }

    /// <summary>Extra settings for this host, as an operator would set them.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    /// <summary>What the npm provider sees upstream. Tests can change its routes.</summary>
    public RecordedUpstream Upstream { get; } = RecordedUpstream.Npm();

    /// <summary>What the PyPI provider sees upstream (pypi.org and files.pythonhosted.org). Tests can change its routes.</summary>
    public RecordedUpstream PyPI { get; } = RecordedUpstream.PyPI();

    /// <summary>What the NuGet provider sees upstream (api.nuget.org). Tests can change its routes.</summary>
    public RecordedUpstream NuGet { get; } = RecordedUpstream.NuGet();

    /// <summary>What the Advisories module sees: OSV, KEV and EPSS. Tests can make them fail.</summary>
    public RecordedUpstream Feeds { get; } = RecordedUpstream.Advisories();

    /// <summary>Records a package version in the Catalogue, as an approval in flock would.</summary>
    public async Task RecordAsync(string ecosystem, string name, string version, PackageState state, string? integrity = null, string? reason = null, DateTimeOffset? riskAcceptedUntil = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
        db.PackageVersions.Add(new PackageVersionRecord
        {
            Id = Guid.NewGuid(),
            Ecosystem = ecosystem,
            Name = name,
            Version = version,
            State = state,
            Integrity = integrity,
            Reason = reason,
            RiskAcceptedUntil = riskAcceptedUntil,
            UpdatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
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
        ["Identity:Providers:entra:RoleMap:Flock.Reviewer"] = "flock.team-lead",
        ["Identity:Providers:entra:RoleMap:" + TestTokens.EntraReviewersGroup] = "flock.team-lead",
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
        if (Postgres is not null && disposing)
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            Admin($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
        }
    }

    private string PostgresDatabase()
    {
        Admin($"CREATE DATABASE \"{_database}\"");
        return new Npgsql.NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ConnectionString;
    }

    private static void Admin(string sql)
    {
        using var connection = new Npgsql.NpgsqlConnection(Postgres);
        connection.Open();
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The database name is a generated guid, not input.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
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
