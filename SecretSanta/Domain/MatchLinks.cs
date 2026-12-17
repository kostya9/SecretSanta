using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;

namespace SecretSanta.Domain;

public record MatchContact(string Name, string Login, long? Id, bool Recovered, bool Eligible);

public class MatchLinks(IDbContextFactory<SqliteDbContext> factory, Func<long, string, Task<bool>> deliver)
{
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
                     ELSE 0 END AS Eligible
            FROM santa_event_membership m
            JOIN santa_event e ON m.event_uid=e.uid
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

    public async Task<int> Send(TelegramAuth auth, string uid, bool archived, MatchContact[] selected)
    {
        var sent = 0;
        foreach (var person in selected.Where(p => p.Eligible).DistinctBy(p => p.Id))
        {
            // Recheck the binding, event, membership, username, ID and opt-outs immediately before delivery.
            if (!auth.IsAdmin) break;
            var current = await Preview(auth, uid, archived);
            if (!current.Contains(person) || person.Id is not > 0) continue;
            if (await deliver(person.Id.Value, Message(uid, archived))) sent++;
            await Task.Delay(100);
        }
        return sent;
    }
}
