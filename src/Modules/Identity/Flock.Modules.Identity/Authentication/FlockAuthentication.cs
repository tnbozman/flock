using System.Security.Claims;
using System.Text.Encodings.Web;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Flock.Modules.Identity.Authentication;

/// <summary>
/// Bearer-token sign-in for every configured provider. A policy scheme peeks at the token's
/// issuer and forwards to that provider's JWT scheme, which validates it in full. A token
/// from anyone else, or no token, is unauthenticated.
/// </summary>
internal static partial class FlockAuthentication
{
    public const string Scheme = "flock";
    public const string Unauthenticated = "flock-none";
    public const string AccessToken = "flock-token";
    public const string Provisioning = "flock-scim";

    public static void AddFlockAuthentication(this IServiceCollection services, IdentityProviderRegistry registry)
    {
        var auth = services.AddAuthentication(Scheme);
        auth.AddPolicyScheme(Scheme, "flock", o => o.ForwardDefaultSelector = context => SelectScheme(context, registry));
        auth.AddScheme<AuthenticationSchemeOptions, UnauthenticatedHandler>(Unauthenticated, null);
        auth.AddScheme<AuthenticationSchemeOptions, AccessTokenHandler>(AccessToken, null);
        auth.AddScheme<AuthenticationSchemeOptions, ProvisioningTokenHandler>(Provisioning, null);

        foreach (var provider in registry.All)
        {
            auth.AddJwtBearer(provider.Scheme, o =>
            {
                o.MetadataAddress = provider.MetadataAddress;
                o.RequireHttpsMetadata = provider.RequireHttpsMetadata;
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuers = provider.ValidIssuers,
                    ValidAudiences = provider.Audiences,
                    NameClaimType = "name",
                    RoleClaimType = FlockClaimTypes.Role,
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
                o.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = context =>
                    {
                        var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FlockAuthentication));
                        var reason = context.Exception.GetType().Name;
                        LogTokenRejected(logger, provider.Name, reason + ": " + context.Exception.Message);
                        return Task.CompletedTask;
                    },
                };
            });
        }

        services.AddTransient<IClaimsTransformation, FlockClaimsTransformation>();
        var authorization = services.AddAuthorizationBuilder();
        foreach (var (policy, roles) in FlockPolicies.Grants)
        {
            authorization.AddPolicy(policy, p => p.RequireAssertion(c => Satisfies(c.User, policy, roles)));
        }

        // No role satisfies it: only the provisioning token handler issues this claim.
        authorization.AddPolicy(FlockPolicies.Provision, p => p.RequireAssertion(c =>
            c.User.HasClaim(claim => claim.Type == FlockClaimTypes.ProvisioningToken) && !IsAgent(c.User)));
    }

    /// <summary>
    /// Whether <paramref name="user"/> satisfies <paramref name="policy"/>. An agent satisfies only the policies in
    /// <see cref="FlockPolicies.AgentScopesFor"/>, and only with the scope listed: never a decision, whatever roles or
    /// claims it carries. Everyone else needs one of <paramref name="roles"/>.
    /// </summary>
    internal static bool Satisfies(ClaimsPrincipal user, string policy, IReadOnlyList<string> roles)
    {
        if (IsAgent(user))
        {
            return FlockPolicies.AgentScopesFor.TryGetValue(policy, out var scope) && user.HasClaim(FlockClaimTypes.Scope, scope);
        }

        // A CI workload identity holds no role; its repository claim stands in. Assurance checks the
        // application lists that repository (or that a team lead leads the owning team).
        if (policy == FlockPolicies.SbomWrite && user.HasClaim(claim => claim.Type == FlockClaimTypes.Repository))
        {
            return true;
        }

        return roles.Any(r => user.HasClaim(FlockClaimTypes.Role, r));
    }

    internal static bool IsAgent(ClaimsPrincipal user) => user.HasClaim(c => c.Type == FlockClaimTypes.Agent);

    internal static string SelectScheme(HttpContext context, IdentityProviderRegistry registry)
    {
        var header = context.Request.Headers.Authorization.ToString();

        // pip, uv and twine send credentials as Basic, with the personal token as the password.
        if (BasicPassword(header) is { } password)
        {
            return password.StartsWith(Services.AccessTokenService.TokenPrefix, StringComparison.Ordinal) ? AccessToken : Unauthenticated;
        }

        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Unauthenticated;
        }

        var token = header["Bearer ".Length..].Trim();
        if (token.StartsWith(Services.AccessTokenService.TokenPrefix, StringComparison.Ordinal))
        {
            return AccessToken;
        }

        // A provisioning token is only ever accepted on the SCIM endpoints; anywhere else it is no one.
        if (token.StartsWith(Services.ProvisioningTokenService.TokenPrefix, StringComparison.Ordinal))
        {
            return context.Request.Path.StartsWithSegments(Services.ProvisioningTokenService.ScimPath, StringComparison.OrdinalIgnoreCase) ? Provisioning : Unauthenticated;
        }

        var handler = new JsonWebTokenHandler();
        if (!handler.CanReadToken(token))
        {
            return Unauthenticated;
        }

        // Only used to route; the provider's scheme validates signature, issuer, audience and lifetime.
        var issuer = handler.ReadJsonWebToken(token).Issuer;
        var provider = registry.FindByIssuer(issuer);
        if (provider is null)
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FlockAuthentication));
            LogUnknownIssuer(logger, issuer);
            return Unauthenticated;
        }

        return provider.Scheme;
    }

    /// <summary>
    /// Paths whose clients take a Basic challenge and nothing else: the OCI Distribution API (<c>/v2/...</c>),
    /// where container clients sign in, and Maven repositories (<c>/maven/...</c>), where mvn's HTTP client
    /// gives up on a challenge that offers Bearer first and never sends the stored password.
    /// </summary>
    internal static bool IsRegistry(PathString path) =>
        path.StartsWithSegments("/v2", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/maven", StringComparison.OrdinalIgnoreCase);

    /// <summary>The MCP server's path. An MCP client is told where flock's protected-resource metadata is (RFC 9728).</summary>
    public const string McpPath = "/mcp";

    /// <summary>Where the protected-resource metadata for the MCP server is published.</summary>
    public const string ResourceMetadataPath = "/.well-known/oauth-protected-resource";

    internal static bool IsMcp(PathString path) => path.StartsWithSegments(McpPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>A Bearer challenge that points an MCP client at the protected-resource metadata, so it can find the sign-in.</summary>
    internal static string McpChallenge(HttpRequest request, string? error = null) =>
        $"Bearer {(error is null ? string.Empty : $"error=\"{error}\", ")}resource_metadata=\"{request.Scheme}://{request.Host}{request.PathBase}{ResourceMetadataPath}{McpPath}\"";

    /// <summary>
    /// The password of a Basic authorization header, or null when the header isn't Basic. Only a
    /// personal access token is ever accepted this way; the user name is ignored.
    /// </summary>
    internal static string? BasicPassword(string header)
    {
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var buffer = new byte[header.Length];
        if (!Convert.TryFromBase64String(header["Basic ".Length..].Trim(), buffer, out var written))
        {
            return string.Empty;
        }

        var credentials = System.Text.Encoding.UTF8.GetString(buffer, 0, written);
        var colon = credentials.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? string.Empty : credentials[(colon + 1)..];
    }

    [LoggerMessage(EventId = 4002, Level = LogLevel.Information, Message = "Rejected a token from identity provider {Provider}: {Reason}")]
    private static partial void LogTokenRejected(ILogger logger, string provider, string reason);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Information, Message = "Rejected a token from issuer {Issuer}, which isn't a configured identity provider")]
    private static partial void LogUnknownIssuer(ILogger logger, string issuer);
}

/// <summary>Answers for requests with no token flock can route: never authenticated, challenged as Bearer.</summary>
internal sealed class UnauthenticatedHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;

        // Package managers (NuGet, pip, mvn, Gradle) only send stored credentials after a Basic challenge. The
        // API never offers Basic: a browser would answer it with its own sign-in prompt. Container clients (the
        // OCI Distribution API under /v2) are offered Basic alone: a Bearer challenge to them means "fetch a
        // token from this realm", which flock doesn't run. mvn is offered Basic alone too (see IsRegistry).
        var api = Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) || Request.Path.StartsWithSegments("/scim", StringComparison.OrdinalIgnoreCase);
        Response.Headers.WWWAuthenticate = FlockAuthentication.IsRegistry(Request.Path)
            ? "Basic realm=\"flock\""
            : FlockAuthentication.IsMcp(Request.Path) ? FlockAuthentication.McpChallenge(Request)
            : api ? "Bearer" : new Microsoft.Extensions.Primitives.StringValues(["Bearer", "Basic realm=\"flock\""]);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Signs in with a personal access token. The token's owner gets <c>flock.reader</c> and nothing
/// else, whatever roles they hold: a token installs packages and reads status, never decides. An agent
/// token gets no role at all, only the <see cref="FlockClaimTypes.Agent"/> claim and its scopes.
/// </summary>
internal sealed class AccessTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    Services.IAccessTokenService tokens) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        var token = FlockAuthentication.BasicPassword(header)
            ?? (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : string.Empty);
        if (await tokens.ValidateAsync(token, Context.RequestAborted) is not { } owner)
        {
            return AuthenticateResult.Fail("The access token is unknown, revoked or expired.");
        }

        var identity = new ClaimsIdentity(Scheme.Name, "name", FlockClaimTypes.Role);
        identity.AddClaim(new Claim(FlockClaimTypes.Provider, owner.Provider));
        identity.AddClaim(new Claim(FlockClaimTypes.Subject, owner.Subject));
        identity.AddClaim(new Claim(FlockClaimTypes.AccessToken, owner.TokenId.ToString()));
        if (owner.Agent is { } agent)
        {
            // An agent acts for its person or team, and says so wherever it shows: it holds no role, only its scopes.
            identity.AddClaim(new Claim("name", $"{owner.Name} (agent: {agent.Name})"));
            identity.AddClaim(new Claim(FlockClaimTypes.Agent, owner.TokenId.ToString()));
            identity.AddClaim(new Claim(FlockClaimTypes.AgentName, agent.Name));
            foreach (var scope in agent.Scopes)
            {
                identity.AddClaim(new Claim(FlockClaimTypes.Scope, scope));
            }
        }
        else
        {
            identity.AddClaim(new Claim("name", owner.Name));
            identity.AddClaim(new Claim(FlockClaimTypes.Role, FlockRoles.Reader));
        }
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = FlockAuthentication.IsRegistry(Request.Path)
            ? "Basic realm=\"flock\""
            : FlockAuthentication.IsMcp(Request.Path) ? FlockAuthentication.McpChallenge(Request, "invalid_token") : "Bearer error=\"invalid_token\"";
        return Task.CompletedTask;
    }
}

/// <summary>
/// Signs in a SCIM client with a provisioning token. The principal holds no flock role at all, only the
/// provisioning claim, so it can provision people and teams and do nothing else.
/// </summary>
internal sealed class ProvisioningTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    Services.IProvisioningTokenService tokens) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : string.Empty;
        if (await tokens.ValidateAsync(token, Context.RequestAborted) is not { } id)
        {
            return AuthenticateResult.Fail("The provisioning token is unknown, revoked or expired.");
        }

        var identity = new ClaimsIdentity(Scheme.Name, "name", FlockClaimTypes.Role);
        identity.AddClaim(new Claim("name", "SCIM provisioning"));
        identity.AddClaim(new Claim(FlockClaimTypes.ProvisioningToken, id.ToString()));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        return Task.CompletedTask;
    }
}

/// <summary>Adds flock's own claims (provider, subject, roles, warnings) to a validated principal.</summary>
internal sealed partial class FlockClaimsTransformation(
    IdentityProviderRegistry registry,
    IEnumerable<IProviderClaimsReader> readers,
    Data.IUserRepository users,
    ILogger<FlockClaimsTransformation> logger) : IClaimsTransformation
{
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(c => c.Type == FlockClaimTypes.Provider))
        {
            return principal;
        }

        var provider = registry.FindByIssuer(principal.FindFirst("iss")?.Value);
        if (provider is null)
        {
            return principal;
        }

        var identity = readers.Single(r => r.Kind == provider.Kind).Read(principal, provider);
        var flock = new ClaimsIdentity("flock", "name", FlockClaimTypes.Role);
        flock.AddClaim(new Claim(FlockClaimTypes.Provider, provider.Name));
        flock.AddClaim(new Claim(FlockClaimTypes.Subject, identity.Subject));

        // Someone provisioning deactivated keeps a valid token until it expires; flock grants them nothing.
        var warnings = identity.Warnings.ToList();
        if (provider.Kind == IdentityProviderKind.Workload)
        {
            // A job, not a person: never a role, only the repository it runs in.
            if (identity.Repository is { } repository)
            {
                flock.AddClaim(new Claim(FlockClaimTypes.Repository, repository));
            }
        }
        else if (await users.IsDeactivatedAsync(provider.Name, identity.Subject, CancellationToken.None))
        {
            warnings.Add(IdentityWarnings.Deprovisioned);
        }
        else
        {
            foreach (var role in RoleMapper.Map(provider, identity.RoleValues))
            {
                flock.AddClaim(new Claim(FlockClaimTypes.Role, role));
            }
        }

        foreach (var warning in warnings)
        {
            flock.AddClaim(new Claim(FlockClaimTypes.Warning, warning));
            LogWarning(logger, provider.Name, identity.Subject, warning);
        }

        var transformed = principal.Clone();
        transformed.AddIdentity(flock);
        return transformed;
    }

    [LoggerMessage(EventId = 4004, Level = LogLevel.Warning, Message = "Sign-in by {Subject} from {Provider} raised {Warning}")]
    private static partial void LogWarning(ILogger logger, string provider, string subject, string warning);
}
