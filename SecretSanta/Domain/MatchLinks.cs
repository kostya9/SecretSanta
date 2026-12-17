using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;

namespace SecretSanta.Domain;

public record MatchContact(string Name, string Login, long? Id, bool Recovered, bool Eligible,
    long? TargetId, DateTime? AttemptedAt, string? Failure, DateTime? ViewedAt)
{
    public bool CanRetry => Eligible && Failure != null && TargetId == Id && Id is > 0;
}

public class MatchLinks(IDbContextFactory<SqliteDbContext> factory, Func<long, string, Task<string?>> deliver)
{
    // The singleton serializes confirmations from separate tabs of the admin session.
    private readonly SemaphoreSlim sending = new(1, 1);

    // Use the canonical domain, never a host header or an organizer-supplied message.
    public static string Message(string uid, bool archived)
    {
        var intro = archived
            ? "This is a past Secret Santa draw. Sign in with Telegram to see who you were buying for."
            : "Your Secret Santa draw is ready! Sign in with Telegram to see who you're buying for.";
        return $"{intro}\n\nhttps://santa.sharovarskyi.com/{Uri.EscapeDataString(uid)}/WhoAmISecretSantaFor";
    }

    public async Task<MatchContact[]> Preview(TelegramAuth auth, string uid, bool archived)
    {
        if (!auth.IsAdmin || auth.Id is null || auth.Login is null) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        // A renamed tracked chat supersedes any older lookup for that ID. Mixed or
        // ambiguous usernames cannot safely identify a participant.
        var rows = await db.Database.SqlQuery<MatchContact>($"""
            SELECT m.name AS Name, m.telegram_login AS Login,
                CASE WHEN u.Id IS NOT NULL AND u.Id <> r.TelegramId THEN NULL
                     ELSE coalesce(u.Id, r.TelegramId) END AS Id,
                (u.Id IS NULL AND r.TelegramId IS NOT NULL) AS Recovered,
                CASE WHEN u.Id IS NOT NULL THEN u.Subscribed AND NOT u.Deactivated
                     WHEN r.TelegramId IS NOT NULL THEN NOT r.Deactivated
                     ELSE 0 END AS Eligible,
                s.TargetId, s.AttemptedAt, s.Failure, s.ViewedAt
            FROM santa_event_membership m
            JOIN santa_event e ON m.event_uid=e.uid
            LEFT JOIN match_link_status s ON s.EventUid=m.event_uid AND s.Login=m.telegram_login
            LEFT JOIN telegram_users u ON u.Username=m.telegram_login COLLATE NOCASE
            LEFT JOIN roster_lookups r ON r.Username=m.telegram_login COLLATE NOCASE
                AND NOT EXISTS (SELECT 1 FROM telegram_users t WHERE t.Id=r.TelegramId)
            WHERE e.uid={uid} AND e.archived={archived} AND e.owner_id={auth.Login.Login} COLLATE NOCASE
                AND EXISTS (SELECT 1 FROM admin_binding WHERE Slot=1 AND TelegramId={auth.Id.Id})
            ORDER BY m.name COLLATE NOCASE
            """).ToArrayAsync();
        var byId = rows.ToLookup(r => r.Id);
        return rows.GroupBy(r => r.Login, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var row = group.First();
            return group.Count() == 1 && row.Id is > 0 && byId[row.Id].Count() == 1
                ? row : row with { Id = null, Eligible = false, Recovered = false };
        }).ToArray();
    }

    public async Task RecordView(TelegramAuth auth, string uid)
    {
        if (!auth.IsLoggedIn || auth.Login is null) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        // Only the signed-in participant's own roster entry can be marked. A direct
        // visit counts too, even when they have never messaged the bot.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO match_link_status (EventUid, Login, ViewedAt)
            SELECT event_uid, telegram_login, {DateTime.UtcNow}
            FROM santa_event_membership
            WHERE event_uid={uid} AND telegram_login={auth.Login.Login} COLLATE NOCASE
            ON CONFLICT(EventUid, Login) DO UPDATE SET ViewedAt=excluded.ViewedAt
            WHERE match_link_status.ViewedAt IS NULL
            """);
    }

    public async Task<int> Send(TelegramAuth auth, string uid, bool archived, MatchContact[] selected)
    {
        if (!auth.IsAdmin) throw new UnauthorizedAccessException();
        await sending.WaitAsync();
        try
        {
            var sent = 0;
            foreach (var person in selected.Where(p => p.Eligible).DistinctBy(p => p.Id))
            {
                if (!auth.IsAdmin) break;
                var current = await Preview(auth, uid, archived);
                // A newer send, view, opt-out or change of account invalidates this preview.
                if (!current.Contains(person) || person.Id is not > 0) continue;
                var failure = await deliver(person.Id.Value, Message(uid, archived));
                await using var db = await factory.CreateDbContextAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO match_link_status (EventUid, Login, TargetId, AttemptedAt, Failure)
                    VALUES ({uid}, {person.Login}, {person.Id.Value}, {DateTime.UtcNow}, {failure})
                    ON CONFLICT(EventUid, Login) DO UPDATE SET
                        TargetId=excluded.TargetId, AttemptedAt=excluded.AttemptedAt, Failure=excluded.Failure
                    """);
                if (failure == null) sent++;
                await Task.Delay(100);
            }
            return sent;
        }
        finally { sending.Release(); }
    }
}
