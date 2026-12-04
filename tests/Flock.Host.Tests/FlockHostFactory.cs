using Flock.BuildingBlocks.Data;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Providers.Maven;
using Flock.Providers.Npm;
using Flock.Providers.NuGet;
using Flock.Providers.Oci;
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
    private readonly FlockHostFactory? _primary;
    private readonly SqliteConnection _connection;
    private readonly string _database;

    public FlockHostFactory()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _database = "flock_test_" + Guid.NewGuid().ToString("N");
    }

    private FlockHostFactory(FlockHostFactory primary)
    {
        _primary = primary;
        _connection = primary._connection;
        _database = primary._database;
        Settings["Database:MigrateOnStartup"] = "false"; // the first replica (or a release job) migrates
    }

    /// <summary>
    /// Another replica of this flock: its own process (DI container, workers, replica id) on the same
    /// database, as a second pod behind the load balancer would be. Start this host first.
    /// </summary>
    public FlockHostFactory Replica() => new(this);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (_primary is null)
        {
            _connection.Open();
        }

        builder.UseSetting("ConnectionStrings:Flock", Postgres is null ? "unused" : _primary is null ? PostgresDatabase() : ConnectionString(_database));
        foreach (var (key, value) in IdentitySettings.Concat(UpstreamSettings).Concat(Settings))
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
            TestServices?.Invoke(services);
            services.AddSingleton<TimeProvider>(Clock);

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

            // Maven Central, played back from recorded answers.
            services.Configure<HttpClientFactoryOptions>(MavenProvider.HttpClientName, o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Maven));

            // Docker Hub (and its token service), played back from recorded answers.
            services.Configure<HttpClientFactoryOptions>(OciProvider.HttpClientName, o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Oci));

            // Trivy: a report server played back from fixtures/oci, so no test runs the trivy command.
            services.Configure<HttpClientFactoryOptions>("flock-advisories-trivy", o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Trivy));

            // OSV, CISA KEV and FIRST EPSS, played back from fixtures/osv.
            foreach (var feed in new[] { "flock-advisories-osv", "flock-advisories-kev", "flock-advisories-epss" })
            {
                services.Configure<HttpClientFactoryOptions>(feed, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Feeds));
            }
        });
    }

    /// <summary>flock's clock: the real time, moved on by whatever a test adds, so a test can see a day end.</summary>
    public ShiftedClock Clock { get; } = new();

    /// <summary>Extra test services, such as where a webhook's deliveries go.</summary>
    public Action<IServiceCollection>? TestServices { get; set; }

    /// <summary>Extra settings for this host, as an operator would set them.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    /// <summary>What the npm provider sees upstream. Tests can change its routes.</summary>
    public RecordedUpstream Upstream { get; } = RecordedUpstream.Npm();

    /// <summary>What the PyPI provider sees upstream (pypi.org and files.pythonhosted.org). Tests can change its routes.</summary>
    public RecordedUpstream PyPI { get; } = RecordedUpstream.PyPI();

    /// <summary>What the NuGet provider sees upstream (api.nuget.org). Tests can change its routes.</summary>
    public RecordedUpstream NuGet { get; } = RecordedUpstream.NuGet();

    /// <summary>What the Maven provider sees upstream (repo1.maven.org/maven2). Tests can change its routes.</summary>
    public RecordedUpstream Maven { get; } = RecordedUpstream.Maven();

    /// <summary>What the OCI provider sees upstream (Docker Hub and its token service). Tests can change its routes.</summary>
    public RecordedUpstream Oci { get; } = RecordedUpstream.Oci();

    /// <summary>
    /// The Trivy report server images are scanned with (<c>Advisories:Trivy:ReportServer</c>). It reports
    /// nothing for an image unless a test files a report for it.
    /// </summary>
    public RecordedUpstream Trivy { get; } = RecordedUpstream.TrivyReports();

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

    /// <summary>Upstream services configured by address rather than played back through a named client.</summary>
    public static readonly Dictionary<string, string> UpstreamSettings = new()
    {
        ["Advisories:Trivy:ReportServer"] = RecordedUpstream.TrivyServer,
        ["Providers:maven:Upstream"] = "https://repo1.maven.org" + RecordedUpstream.MavenPath,
    };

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
        ["Identity:Providers:github:Kind"] = "Workload",
        ["Identity:Providers:github:Authority"] = TestTokens.GitHubActionsIssuer,
        ["Identity:Providers:github:Audiences:0"] = TestTokens.GitHubActionsAudience,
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
        if (_primary is not null)
        {
            return; // the primary owns the database
        }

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
        return ConnectionString(_database);
    }

    private static string ConnectionString(string database) => new Npgsql.NpgsqlConnectionStringBuilder(Postgres) { Database = database }.ConnectionString;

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

/// <summary>The system clock, moved on by <see cref="Offset"/>. Timers still run in real time.</summary>
public sealed class ShiftedClock : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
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
