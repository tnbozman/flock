using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Agents.Data;

/// <summary>Data access for notes. Services use this, never the DbContext directly.</summary>
public interface INoteRepository
{
    /// <summary>
    /// Adds the note, unless its author already wrote one with the same idempotency key: then that one is returned,
    /// and <c>Created</c> is false. Safe when two replicas get the same note at once.
    /// </summary>
    Task<(NoteRecord Note, bool Created)> AddOnceAsync(NoteRecord note, CancellationToken cancellationToken);

    /// <summary>The notes on a request, oldest first.</summary>
    Task<IReadOnlyList<NoteRecord>> ForRequestAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>The notes on a package version, oldest first.</summary>
    Task<IReadOnlyList<NoteRecord>> ForPurlAsync(string purl, CancellationToken cancellationToken);

    /// <summary>One note, or null.</summary>
    Task<NoteRecord?> GetAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed class NoteRepository(AgentsDbContext db) : INoteRepository
{
    public async Task<(NoteRecord Note, bool Created)> AddOnceAsync(NoteRecord note, CancellationToken cancellationToken)
    {
        if (await FindAsync(note.AuthorId, note.IdempotencyKey, cancellationToken) is { } existing)
        {
            return (existing, false);
        }

        db.Notes.Add(note);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return (note, true);
        }
        catch (DbUpdateException)
        {
            // Another replica stored the same note first; the unique index kept it to one.
            db.Entry(note).State = EntityState.Detached;
            return await FindAsync(note.AuthorId, note.IdempotencyKey, cancellationToken) is { } stored ? (stored, false) : throw new InvalidOperationException("The note couldn't be stored.");
        }
    }

    public async Task<IReadOnlyList<NoteRecord>> ForRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        Oldest(await db.Notes.AsNoTracking().Where(n => n.RequestId == requestId).ToListAsync(cancellationToken));

    public async Task<IReadOnlyList<NoteRecord>> ForPurlAsync(string purl, CancellationToken cancellationToken) =>
        Oldest(await db.Notes.AsNoTracking().Where(n => n.Purl == purl).ToListAsync(cancellationToken));

    public Task<NoteRecord?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Notes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, cancellationToken);

    private Task<NoteRecord?> FindAsync(string authorId, string key, CancellationToken cancellationToken) =>
        db.Notes.AsNoTracking().SingleOrDefaultAsync(n => n.AuthorId == authorId && n.IdempotencyKey == key, cancellationToken);

    // Ordered in memory: SQLite can't order by a DateTimeOffset.
    private static List<NoteRecord> Oldest(List<NoteRecord> notes) => [.. notes.OrderBy(n => n.CreatedAt).ThenBy(n => n.Id)];
}
