using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain.State;

namespace SecretSanta.Domain.Data;

public record BotUser(long Id, string? Username, string DisplayName, DateTime FirstSeen,
    DateTime LastSeen, DateTime? FailedAt, string? Failure, bool Subscribed, bool Deactivated,
    string? Unavailable, DateTime? VerifiedAt, DateTime? WriteAccessGrantedAt = null)
{
    public bool Eligible => Subscribed && !Deactivated && Unavailable == null;
}
public record Roster(string EventId, string EventName, string OwnerLogin, bool Archived, string Login, string Name);
public record RosterLookup(string Username, long TelegramId, bool ChatVisible, DateTime CheckedAt,
    bool Deactivated, DateTime? FailedAt, string? Failure, string? Unavailable, DateTime? VerifiedAt);
public record PastParticipant(string Login, string Names, int EventCount, RosterLookup? Lookup);
public record Dashboard(BotUser[] Users, Roster[] Members, PastParticipant[] History);
public record GuestSuggestion(string Name, string Login, string PreviousNames, bool Registered, bool Recovered)
{
    public bool Matches(string search)
    {
        var term = search.Trim().TrimStart('@');
        return Login.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || PreviousNames.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}

public class BotDirectory(IDbContextFactory<SqliteDbContext> factory, IConfiguration config, LiveUpdates? live = null)
{
    public async Task Observe(long id, string? username, string name, string? command,
        DateTime? writeAccessGrantedAt = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;
        var enabled = command != "/stop";
        var change = command is "/start" or "/stop";
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO telegram_users (Id,Username,DisplayName,FirstSeen,LastSeen,Subscribed,Deactivated,WriteAccessGrantedAt)
            VALUES ({id},{username},{name},{now},{now},{enabled},
                EXISTS(SELECT 1 FROM roster_lookups WHERE TelegramId={id} AND Deactivated=1),{writeAccessGrantedAt})
            ON CONFLICT(Id) DO UPDATE SET Username=excluded.Username, DisplayName=excluded.DisplayName,
            WriteAccessGrantedAt=coalesce(excluded.WriteAccessGrantedAt, WriteAccessGrantedAt),
            LastSeen=excluded.LastSeen, Subscribed=CASE WHEN {change} THEN excluded.Subscribed ELSE Subscribed END
            WHERE excluded.WriteAccessGrantedAt IS NULL OR WriteAccessGrantedAt IS NULL
                OR excluded.WriteAccessGrantedAt > WriteAccessGrantedAt
            """);
        if (changed == 0) return;
        await SetAvailability(db, id, null, writeAccessGrantedAt ?? now);
        await transaction.CommitAsync();
        live?.DirectoryChanged();
    }

    public async Task SetAvailability(long id, string? unavailable, DateTime checkedAt)
    {
        if (id <= 0) return;
        await using var db = await factory.CreateDbContextAsync();
        if (await SetAvailability(db, id, unavailable, checkedAt) > 0) live?.DirectoryChanged();
    }

    private static Task<int> SetAvailability(SqliteDbContext db, long id, string? unavailable, DateTime checkedAt)
    {
        // Ignore unknown accounts. A delayed lookup must not overwrite a newer block.
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO chat_availability (ChatId, Unavailable, VerifiedAt)
            SELECT {id}, {unavailable}, {checkedAt}
            WHERE EXISTS(SELECT 1 FROM telegram_users WHERE Id={id})
               OR EXISTS(SELECT 1 FROM roster_lookups WHERE TelegramId={id})
            ON CONFLICT(ChatId) DO UPDATE SET Unavailable=excluded.Unavailable, VerifiedAt=excluded.VerifiedAt
            WHERE excluded.VerifiedAt >= chat_availability.VerifiedAt
            """);
    }

    public async Task<long[]> DueForCheck(DateTime before, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        return await db.Database.SqlQuery<long>($"""
            SELECT c.Id AS Value FROM (
                SELECT Id FROM telegram_users WHERE Subscribed AND NOT Deactivated
                UNION
                SELECT r.TelegramId FROM roster_lookups r WHERE NOT r.Deactivated
                    AND NOT EXISTS(SELECT 1 FROM telegram_users u WHERE u.Id=r.TelegramId)
            ) c LEFT JOIN chat_availability a ON a.ChatId=c.Id
            WHERE c.Id>0 AND (a.VerifiedAt IS NULL OR a.VerifiedAt < {before})
            ORDER BY a.VerifiedAt, c.Id
            """).ToArrayAsync(token);
    }

    public async Task Delivery(long id, string? error)
    {
        await using var db = await factory.CreateDbContextAsync();
        DateTime? failed = error == null ? null : DateTime.UtcNow;
        if (await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE telegram_users SET FailedAt={failed}, Failure={error} WHERE Id={id}") == 0)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE roster_lookups SET FailedAt={failed}, Failure={error} WHERE TelegramId={id}");
        live?.DirectoryChanged();
    }

    public async Task<bool> AuthorizeVerifiedLogin(long id, string username)
    {
        if (id <= 0) return false;
        await using var db = await factory.CreateDbContextAsync();
        if (DateTimeOffset.TryParse(config["SANTA_ADMIN_UNTIL"], out var until)
            && DateTimeOffset.UtcNow < until
            && !string.IsNullOrWhiteSpace(username)
            && username.Equals(config["SANTA_ADMIN_USERNAME"], StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT OR IGNORE INTO admin_binding (Slot,TelegramId) VALUES (1,{id})");
        }
        return await IsAdmin(id);
    }

    public async Task<bool> IsAdmin(long id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Database.SqlQuery<long>(
            $"SELECT TelegramId AS Value FROM admin_binding WHERE Slot=1 AND TelegramId={id}").AnyAsync();
    }

    public async Task SetDeactivated(TelegramAuth auth, long id, bool deactivated)
    {
        if (!auth.IsAdmin) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE roster_lookups SET Deactivated={deactivated} WHERE TelegramId={id}");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE telegram_users SET Deactivated={deactivated} WHERE Id={id}");
        await transaction.CommitAsync();
        live?.DirectoryChanged();
    }

    public async Task<bool> CanAnnounce(TelegramAuth auth, long id, bool manuallyRecovered = false)
    {
        if (!auth.IsAdmin) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        return await db.Database.SqlQuery<long>($"""
            SELECT {id} AS Value WHERE NOT EXISTS(
                SELECT 1 FROM chat_availability WHERE ChatId={id} AND Unavailable IS NOT NULL)
            AND (EXISTS(SELECT 1 FROM telegram_users WHERE Id={id} AND Subscribed=1 AND Deactivated=0)
            OR EXISTS(SELECT 1 FROM roster_lookups r
            WHERE {manuallyRecovered} AND TelegramId={id} AND Deactivated=0
              AND NOT EXISTS (SELECT 1 FROM telegram_users WHERE Id={id})
              AND EXISTS (SELECT 1 FROM santa_event_membership m
                          WHERE r.Username = ltrim(trim(m.telegram_login), '@') COLLATE NOCASE)))
            """).AnyAsync();
    }

    public async Task<GuestSuggestion[]> GuestSuggestions(TelegramAuth auth)
    {
        if (!auth.IsAdmin || auth.Id is null || auth.Login is null || !await IsAdmin(auth.Id.Id))
            throw new UnauthorizedAccessException();

        var dashboard = await Read(auth);
        var history = dashboard.History.ToDictionary(p => p.Login, StringComparer.OrdinalIgnoreCase);
        var guests = new Dictionary<string, GuestSuggestion>(StringComparer.OrdinalIgnoreCase);
        var knownIds = dashboard.Users.Select(u => u.Id).ToHashSet();
        foreach (var person in dashboard.Users)
        {
            if (person.Id == auth.Id.Id || string.IsNullOrWhiteSpace(person.Username)) continue;
            var previousNames = history.GetValueOrDefault(person.Username)?.Names ?? "";
            guests.TryAdd(person.Username, new(person.DisplayName, person.Username, previousNames, true, false));
        }
        foreach (var past in dashboard.History)
        {
            if (past.Lookup is { } lookup && (lookup.TelegramId == auth.Id.Id || knownIds.Contains(lookup.TelegramId))) continue;
            guests.TryAdd(past.Login, new(past.Names.Split(" / ")[0], past.Login, past.Names, false, past.Lookup != null));
        }
        guests.Remove(auth.Login.Login);
        return guests.Values.Where(p => SecretSantaMember.ValidLogin(p.Login))
            .OrderByDescending(p => p.Registered).ThenByDescending(p => p.Recovered)
            .ThenBy(p => p.Name).ToArray();
    }

    public async Task<Dashboard> Read(TelegramAuth auth)
    {
        if (!auth.IsAdmin) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        var users = await db.Database.SqlQueryRaw<BotUser>(
            "SELECT u.*,a.Unavailable,a.VerifiedAt FROM telegram_users u LEFT JOIN chat_availability a ON a.ChatId=u.Id ORDER BY LastSeen DESC").ToArrayAsync();
        var members = await db.Memberships.Select(m => new Roster(m.EventUid, m.Event.Name, m.Event.OwnerId,
            m.Event.Archived, m.TelegramLogin, m.Name)).ToArrayAsync();
        // A username can change hands. Never create a subscriber or grant access from a lookup.
        var lookups = await db.Database.SqlQueryRaw<RosterLookup>(
            "SELECT r.*,a.Unavailable,a.VerifiedAt FROM roster_lookups r LEFT JOIN chat_availability a ON a.ChatId=r.TelegramId")
            .ToDictionaryAsync(x => x.Username, StringComparer.OrdinalIgnoreCase);
        var history = members.GroupBy(m => m.Login.Trim().TrimStart('@'), StringComparer.OrdinalIgnoreCase)
            .Select(g => new PastParticipant(g.Key, string.Join(" / ", g.Select(m => m.Name).Distinct().Order()),
                g.Select(m => m.EventId).Distinct().Count(), lookups.GetValueOrDefault(g.Key)))
            .OrderByDescending(p => p.EventCount).ThenBy(p => p.Login).ToArray();
        return new(users, members, history);
    }
}
