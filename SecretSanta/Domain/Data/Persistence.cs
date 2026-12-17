using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain.State;

namespace SecretSanta.Domain.Data;

public class Persistence
{
    private readonly IDbContextFactory<SqliteDbContext> _dbContextFactory;

    public Persistence(IDbContextFactory<SqliteDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task EnsureEventLinks()
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync();
        var missing = await db.Events.Where(e => e.ShareSlug == null).Select(e => e.Uid).ToArrayAsync();
        foreach (var uid in missing)
            await AssignSlug(db, uid);
    }

    private static async Task<string> AssignSlug(SqliteDbContext db, string uid)
    {
        // The unique index arbitrates collisions, including simultaneous event creation.
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var slug = EventLinks.Generate();
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE OR IGNORE santa_event SET share_slug={slug}
                WHERE uid={uid} AND share_slug IS NULL
                """) == 1) return slug;

            var existing = await db.Events.Where(e => e.Uid == uid).Select(e => e.ShareSlug).SingleAsync();
            if (existing != null) return existing;
        }
        throw new InvalidOperationException("Could not reserve a unique event link.");
    }

    public async Task<SecretSantaEvent[]> GetEventsFor(string? telegramLogin)
    {
        if (string.IsNullOrWhiteSpace(telegramLogin))
            return Array.Empty<SecretSantaEvent>();

        await using var dbContext = await _dbContextFactory.CreateDbContextAsync();

        var userMembership = await dbContext.Memberships.AsNoTracking().Where(m => EF.Functions.Collate(m.TelegramLogin, "NOCASE") == telegramLogin)
            .ToArrayAsync();

        var eventUids = userMembership.Select(m => m.EventUid).ToArray();
        var allEvents = await dbContext.Events.AsNoTracking().Where(e => eventUids.Contains(e.Uid)).ToArrayAsync();

        var allEventMemberships = await dbContext.Memberships.AsNoTracking().Where(m => eventUids.Contains(m.EventUid))
            .ToArrayAsync();
        var membershipLookup = allEventMemberships.ToLookup(a => a.EventUid);

        List<SecretSantaEvent> events = new();
        foreach (var persistedSantaEvent in allEvents)
        {
            var members = membershipLookup[persistedSantaEvent.Uid].ToArray();
            var mappedMembers = members.Select(m => new SecretSantaMember(m.Name, m.TelegramLogin)).ToArray();
            var loginMapping =
                mappedMembers.ToDictionary(m => m.TelegramLogin, m => m, StringComparer.OrdinalIgnoreCase);
            var opponentMapping = members.ToDictionary(m => loginMapping[m.TelegramLogin],
                m => loginMapping[m.OpponentTelegramLogin]);
            var metadata = persistedSantaEvent.Metadata;

            var owner = mappedMembers.First(m => m.TelegramLogin == persistedSantaEvent.OwnerId);

            var santaEvent = new SecretSantaEvent(persistedSantaEvent.Uid,
                persistedSantaEvent.Name,
                mappedMembers,
                opponentMapping,
                owner,
                persistedSantaEvent.Archived,
                new(metadata)) { ShareSlug = persistedSantaEvent.ShareSlug
                    ?? throw new InvalidOperationException("Missing event link.") };
            events.Add(santaEvent);
        }

        return events.ToArray();
    }

    public async Task SaveLanguage(TelegramAuth auth, SecretSantaEvent santaEvent, string language)
    {
        if (!auth.IsLoggedIn || auth.Login is not { } login || !santaEvent.IsOwner(login.Login))
            throw new UnauthorizedAccessException();

        await using var db = await _dbContextFactory.CreateDbContextAsync();
        var stored = await db.Events.SingleAsync(e => e.Uid == santaEvent.Uid);
        if (!stored.OwnerId.Equals(login.Login, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
        var updated = new Metadata(stored.Metadata).WithLanguage(language);
        stored.Metadata = updated.Content;
        await db.SaveChangesAsync();
        santaEvent.Metadata = updated;
    }

    public async Task SaveArchived(SecretSantaEvent santaEvent)
    {
        await using var dbContext = await _dbContextFactory.CreateDbContextAsync();

        var persisted = await dbContext.Events.FindAsync(santaEvent.Uid)
            ?? throw new InvalidOperationException("The event no longer exists.");

        persisted.Archived = santaEvent.Archived;

        await dbContext.SaveChangesAsync();
    }

    public async Task SaveEvent(SecretSantaEvent santaEvent)
    {
        await using var dbContext = await _dbContextFactory.CreateDbContextAsync();
        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        await dbContext.Events.AddAsync(new SqliteDbContext.PersistedSantaEvent() {
            Name = santaEvent.Name,
            Uid = santaEvent.Uid,
            Metadata = santaEvent.Metadata.Content,
            OwnerId = santaEvent.Owner.TelegramLogin,
            Archived = false
        });

        var opponents = santaEvent.Opponents;
        foreach (var member in santaEvent.TelegramUsers)
        {
            await dbContext.Memberships.AddAsync(new SqliteDbContext.PersistedSantaEventMembership() {
                Name = member.Name,
                EventUid = santaEvent.Uid,
                TelegramLogin = member.TelegramLogin,
                OpponentTelegramLogin = opponents[member.TelegramLogin]
            });
        }

        await dbContext.SaveChangesAsync();
        var slug = await AssignSlug(dbContext, santaEvent.Uid);
        await transaction.CommitAsync();
        santaEvent.ShareSlug = slug;
    }
}
