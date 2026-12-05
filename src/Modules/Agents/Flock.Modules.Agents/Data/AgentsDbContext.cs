using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Agents.Data;

/// <summary>
/// A note on a request or a package version: plain text that advises the people who decide. Written by an agent
/// (through an agent token) or a person. Notes are only ever added.
/// </summary>
public sealed class NoteRecord
{
    public Guid Id { get; set; }

    /// <summary>The request it's about, or null.</summary>
    public Guid? RequestId { get; set; }

    /// <summary>The package version it's about, as a package URL, or null.</summary>
    public string? Purl { get; set; }

    /// <summary>The note, as plain text (never HTML).</summary>
    public required string Text { get; set; }

    /// <summary>The evidence ids it cites, separated by spaces.</summary>
    public required string Evidence { get; set; }

    /// <summary>Whom it was written as: <c>provider:subject</c> of a person, or <c>flock-team:id</c> of a team.</summary>
    public required string AuthorId { get; set; }

    public required string AuthorName { get; set; }

    /// <summary>The agent token that wrote it, or null for a person's note.</summary>
    public Guid? AgentTokenId { get; set; }

    /// <summary>The agent token's name, or null for a person's note.</summary>
    public string? AgentName { get; set; }

    /// <summary>
    /// The writer's idempotency key (an agent passes the id of the event it acts on), unique per author, so a note
    /// sent twice is stored once. A note sent without one gets its own id.
    /// </summary>
    public required string IdempotencyKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>For a note carrying a draft risk assessment: the advisories it proposes to accept, separated by spaces.</summary>
    public string? DraftAdvisoryIds { get; set; }

    /// <summary>The draft's rationale, plain text.</summary>
    public string? DraftRationale { get; set; }

    /// <summary>How many days the draft proposes.</summary>
    public int? DraftDays { get; set; }
}

/// <summary>The Agents data layer. Owns the <c>agents</c> schema and nothing else.</summary>
public sealed class AgentsDbContext(DbContextOptions<AgentsDbContext> options) : DbContext(options)
{
    public const string Schema = "agents";

    public DbSet<NoteRecord> Notes => Set<NoteRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<NoteRecord>(e =>
        {
            e.ToTable("notes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Purl).HasMaxLength(512);
            e.Property(x => x.Text).HasMaxLength(4000);
            e.Property(x => x.Evidence).HasMaxLength(2048);
            e.Property(x => x.AuthorId).HasMaxLength(330);
            e.Property(x => x.AuthorName).HasMaxLength(400);
            e.Property(x => x.AgentName).HasMaxLength(100);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.DraftAdvisoryIds).HasMaxLength(2048);
            e.Property(x => x.DraftRationale).HasMaxLength(4000);
            e.HasIndex(x => x.RequestId);
            e.HasIndex(x => x.Purl);
            e.HasIndex(x => new { x.AuthorId, x.IdempotencyKey }).IsUnique();
        });
    }
}
