using Flock.BuildingBlocks.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>Runs the real host against an in-memory SQLite database.</summary>
public sealed class FlockHostFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseSetting("ConnectionStrings:Flock", "unused");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IDatabaseConfigurator>(new SqliteConfigurator(_connection));
            services.AddControllers().AddApplicationPart(typeof(ThrowingController).Assembly);
        });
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
[Route("__test/throw")]
public sealed class ThrowingController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => throw new InvalidOperationException("boom: secret internals");
}
