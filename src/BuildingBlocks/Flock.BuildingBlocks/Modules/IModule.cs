using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.BuildingBlocks.Modules;

/// <summary>
/// The only way a module is wired into Flock.Host. The host calls <see cref="Register"/>
/// for every module it hosts. Nothing else registers a module's services.
/// </summary>
public interface IModule
{
    /// <summary>Short lower-case name, also the module's database schema.</summary>
    string Name { get; }

    /// <summary>Registers the module's controllers, services, data layer and handlers.</summary>
    void Register(IServiceCollection services, IConfiguration configuration);

    /// <summary>Maps any endpoints that aren't controllers. Most modules need none.</summary>
    void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }
}
