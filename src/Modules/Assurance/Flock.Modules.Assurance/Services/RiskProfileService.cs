using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Integration;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>A policy document and its SHA-256 (lower-case hex) over its canonical JSON.</summary>
public sealed record PolicyDocument(string Sha256, JsonElement Document);

/// <summary>Who approved a risk profile, and when.</summary>
public sealed record ApprovedProfile(string Sha256, string ApprovedBy, DateTimeOffset ApprovedAt, JsonElement Document);

/// <summary>The policy in force, the risk profile approved, and whether they match.</summary>
public sealed record RiskProfileView(PolicyDocument Live, ApprovedProfile? Approved, bool Matches);

/// <summary>
/// The risk profile: the review policy, and the windows evidence is held to, declared as a document and
/// hashed. A cyber lead approves the policy in force as the profile; every sealed day checks the policy
/// against it, so a change nobody approved shows as drift.
/// </summary>
public interface IRiskProfileService
{
    Task<PolicyDocument> LivePolicyAsync(CancellationToken cancellationToken);

    Task<RiskProfileView> GetAsync(CancellationToken cancellationToken);

    /// <summary>Approves the policy in force now as the risk profile.</summary>
    Task<RiskProfileView> ApproveAsync(PersonRef cyberLead, CancellationToken cancellationToken);

    /// <summary>Notes the policy in force when it differs from the last one noted, so changes made in configuration count too.</summary>
    Task<bool> ObserveAsync(CancellationToken cancellationToken);
}

internal sealed partial class RiskProfileService(
    IEvidenceRepository repository,
    ISender sender,
    IEventPublisher events,
    IOptions<AssuranceOptions> options,
    TimeProvider clock,
    ILogger<RiskProfileService> logger) : IRiskProfileService
{
    private static readonly string[] PolicyKinds = [FactKinds.PolicyChanged, FactKinds.PolicyObserved];

    public async Task<PolicyDocument> LivePolicyAsync(CancellationToken cancellationToken)
    {
        var review = await sender.SendAsync(new GetReviewPolicy(), cancellationToken);
        var settings = options.Value;
        var document = new JsonObject
        {
            ["profile"] = "flock.risk-profile/v1",
            ["review"] = new JsonObject
            {
                ["autoApproveGreen"] = review.AutoApproveGreen,
                ["allowSelfApproval"] = review.AllowSelfApproval,
                ["slaMedianHours"] = settings.ReviewSla.MedianHours,
                ["slaP95Hours"] = settings.ReviewSla.P95Hours,
            },
            ["risk"] = new JsonObject
            {
                ["maxAcceptanceDays"] = settings.MaxAcceptanceDays,
            },
            ["drift"] = new JsonObject
            {
                ["graceHours"] = settings.DriftGraceHours,
            },
            ["patching"] = new JsonObject
            {
                ["criticalHours"] = settings.Patching.CriticalHours,
                ["internetFacingDays"] = settings.Patching.InternetFacingDays,
                ["otherDays"] = settings.Patching.OtherDays,
            },
        };
        var canonical = Canonical.Json(document);
        return new PolicyDocument(Canonical.Sha256(canonical), JsonElement.Parse(canonical));
    }

    public async Task<RiskProfileView> GetAsync(CancellationToken cancellationToken)
    {
        var live = await LivePolicyAsync(cancellationToken);
        var profiles = await repository.ProfilesBeforeAsync(long.MaxValue, cancellationToken);
        var approved = profiles.Count > 0 ? profiles[^1] : null;
        var view = approved is null
            ? null
            : new ApprovedProfile(approved.Sha256, approved.ApprovedByName, DateTimeOffset.FromUnixTimeMilliseconds(approved.ApprovedAtMs), JsonElement.Parse(approved.Document));
        return new RiskProfileView(live, view, view?.Sha256 == live.Sha256);
    }

    public async Task<RiskProfileView> ApproveAsync(PersonRef cyberLead, CancellationToken cancellationToken)
    {
        await ObserveAsync(cancellationToken);
        var live = await LivePolicyAsync(cancellationToken);
        await repository.AddProfileAsync(new RiskProfileRecord
        {
            Id = Guid.NewGuid(),
            Sha256 = live.Sha256,
            Document = live.Document.GetRawText(),
            ApprovedById = cyberLead.Id,
            ApprovedByName = cyberLead.Name,
            ApprovedAtMs = clock.GetUtcNow().ToUnixTimeMilliseconds(),
        }, cancellationToken);
        LogApproved(logger, live.Sha256, cyberLead.Id);
        await events.PublishAsync(GroupService.EventSource, new RiskProfileApproved(live.Sha256, cyberLead.Name), cancellationToken);
        return await GetAsync(cancellationToken);
    }

    public async Task<bool> ObserveAsync(CancellationToken cancellationToken)
    {
        var live = await LivePolicyAsync(cancellationToken);
        var last = await repository.LatestOfKindsAsync(PolicyKinds, cancellationToken);
        if (last is not null && Sha(last) == live.Sha256)
        {
            return false;
        }

        return await repository.AddFactAsync(new EvidenceFactRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = FactKinds.PolicyObserved,
            Subject = "review-policy",
            Actor = "flock",
            Projects = string.Empty,
            Data = new JsonObject { ["sha256"] = live.Sha256 }.ToJsonString(),
            OccurredAtMs = clock.GetUtcNow().ToUnixTimeMilliseconds(),
        }, cancellationToken);
    }

    internal static string? Sha(EvidenceFactRecord fact) =>
        JsonNode.Parse(fact.Data)?["sha256"]?.GetValue<string>();

    [LoggerMessage(EventId = 12010, Level = LogLevel.Warning, Message = "Risk profile {Sha256} approved by {PersonId}")]
    private static partial void LogApproved(ILogger logger, string sha256, string personId);
}

/// <summary>
/// Canonical JSON for hashing and signing: object keys sorted by code point, no whitespace, numbers and
/// strings as System.Text.Json writes them. Stable for the documents flock writes (no floats).
/// </summary>
public static class Canonical
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Json(JsonNode? node) => Sorted(node)?.ToJsonString(Options) ?? "null";

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };
}
