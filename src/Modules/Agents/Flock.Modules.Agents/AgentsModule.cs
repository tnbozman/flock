using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Controllers;
using Flock.Modules.Agents.Integration;
using Flock.Modules.Agents.Data;
using Flock.Modules.Agents.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Flock.Modules.Agents;

/// <summary>
/// Opens flock to agents without putting AI inside it: notes on requests and versions, and an MCP server whose tools
/// read, ask for packages and add notes. Agents advise; a person always decides.
/// </summary>
public sealed class AgentsModule : IModule
{
    public string Name => AgentsDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<AgentsDbContext>(AgentsDbContext.Schema);
        services.AddScoped<INoteRepository, NoteRepository>();
        services.AddScoped<INoteService, NoteService>();
        services.AddRequestHandler<GetAssessmentDraft, DraftView?, GetAssessmentDraftHandler>();

        services.AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "flock", Version = typeof(AgentsModule).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" };
                o.ServerInstructions = "flock governs which open-source packages an organisation may install. Use these tools to check packages, "
                    + "explain why something is blocked and how to fix it, ask for packages, and leave notes for the people who decide. "
                    + "You cannot approve, reject or assess anything: a person in flock always decides.";
            })
            .WithHttpTransport(o => o.Stateless = true)
            .AddAuthorizationFilters()
            .WithTools<FlockTools>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMcp(AgentsEndpoints.McpPath).RequireAuthorization(FlockPolicies.ReadFlock);
        endpoints.MapGet(ProtectedResource.Path, (HttpContext context, ISender sender) => ProtectedResource.AnswerAsync(context, sender)).AllowAnonymous();
        endpoints.MapGet(ProtectedResource.Path + AgentsEndpoints.McpPath, (HttpContext context, ISender sender) => ProtectedResource.AnswerAsync(context, sender)).AllowAnonymous();
    }
}

/// <summary>Where the Agents module answers outside its controllers.</summary>
public static class AgentsEndpoints
{
    /// <summary>The MCP server (Streamable HTTP, stateless).</summary>
    public const string McpPath = "/mcp";
}
