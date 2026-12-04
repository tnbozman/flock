using System.Reflection;
using System.Security.Claims;
using Flock.Host;
using Flock.Modules.Identity;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.ArchitectureTests;

/// <summary>
/// Agents advise; a person decides. These rules hold for every policy and every MCP tool, so a new endpoint or tool
/// can't quietly let an agent approve, reject, assess or run flock.
/// </summary>
public sealed class AgentPolicyTests
{
    /// <summary>The only policies an agent may ever satisfy: read the flock, ask for packages, add notes.</summary>
    private static readonly string[] Advisory = [FlockPolicies.ReadFlock, FlockPolicies.Request, FlockPolicies.Note];

    private static readonly string[] Everything = [.. FlockPolicies.Grants.Keys, FlockPolicies.Provision];

    private static IAuthorizationService Authorization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new IdentityModule().Register(services, new ConfigurationBuilder().Build());
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    /// <summary>An agent principal that carries every scope and, as if something leaked, every role and claim too.</summary>
    private static ClaimsPrincipal AgentWithEverything()
    {
        var identity = new ClaimsIdentity("test", "name", FlockClaimTypes.Role);
        identity.AddClaim(new Claim(FlockClaimTypes.Agent, Guid.NewGuid().ToString()));
        identity.AddClaims(AgentScopes.All.Select(s => new Claim(FlockClaimTypes.Scope, s)));
        identity.AddClaims(FlockRoles.All.Select(r => new Claim(FlockClaimTypes.Role, r)));
        identity.AddClaim(new Claim(FlockClaimTypes.Repository, "github.com/acme/app"));
        identity.AddClaim(new Claim(FlockClaimTypes.ProvisioningToken, Guid.NewGuid().ToString()));
        return new ClaimsPrincipal(identity);
    }

    [Fact]
    public void Only_advisory_policies_name_an_agent_scope()
    {
        Assert.Equal(Advisory.Order(StringComparer.Ordinal), FlockPolicies.AgentScopesFor.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task No_decision_policy_accepts_an_agent_whatever_it_carries()
    {
        var authorization = Authorization();
        var agent = AgentWithEverything();

        var accepted = new List<string>();
        foreach (var policy in Everything)
        {
            if ((await authorization.AuthorizeAsync(agent, null, policy)).Succeeded)
            {
                accepted.Add(policy);
            }
        }

        Assert.Equal(Advisory.Order(StringComparer.Ordinal), accepted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_agent_needs_the_scope_for_each_advisory_policy()
    {
        var authorization = Authorization();
        foreach (var (policy, scope) in FlockPolicies.AgentScopesFor)
        {
            var identity = new ClaimsIdentity("test", "name", FlockClaimTypes.Role);
            identity.AddClaim(new Claim(FlockClaimTypes.Agent, Guid.NewGuid().ToString()));
            identity.AddClaims(AgentScopes.All.Where(s => s != scope).Select(s => new Claim(FlockClaimTypes.Scope, s)));

            Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(identity), null, policy)).Succeeded, $"{policy} accepted an agent without the {scope} scope");
        }
    }

    [Fact]
    public void Every_MCP_tool_names_an_advisory_policy()
    {
        var tools = ModuleCatalog.All.SelectMany(m => m.GetType().Assembly.GetTypes())
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes().Any(a => a.GetType().FullName == "ModelContextProtocol.Server.McpServerToolAttribute"))
            .ToList();

        Assert.NotEmpty(tools);
        Assert.All(tools, tool =>
        {
            var policies = tool.GetCustomAttributes<AuthorizeAttribute>().Concat(tool.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>()).Select(a => a.Policy).ToList();
            Assert.True(policies.Count > 0 && policies.All(p => p is not null && Advisory.Contains(p)), $"{tool.DeclaringType!.Name}.{tool.Name} must name {string.Join(", ", Advisory)} and nothing else");
        });
    }
}
