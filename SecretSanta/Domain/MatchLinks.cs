using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;

namespace SecretSanta.Domain;

public record MatchContact(string Name, string Login, long? Id, bool Recovered, bool Eligible,
    long? TargetId, DateTime? AttemptedAt, string? Failure, DateTime? ViewedAt, string? Unavailable, string Slug,
    string Language, string EventName, string Organizer, int? MaxPrice, string? Currency, DateTime? WriteAccessGrantedAt)
{
    public bool CanRetry => Eligible && Failure != null && TargetId == Id && Id is > 0;
}

public class MatchLinks(IDbContextFactory<SqliteDbContext> factory, Func<long, MatchPostcard, Task<string?>> deliver,
    LiveUpdates? live = null)
{
    // The singleton serializes confirmations from separate tabs of the admin session.
    private readonly SemaphoreSlim sending = new(1, 1);

    // Only the URL identifies the draw. Never put an assignment in Telegram.
    public static MatchPostcard Message(MatchContact person, bool archived)
    {
        var url = $"https://santa.sharovarskyi.com{EventLinks.MatchPath(person.Slug)}";
        var uk = person.Language == "uk";
        if (archived)
            return uk
                ? new("🎄 Дивись, що знайшлося в санях!",
                    "Твій давній різдвяний лист. Пам’ятаєш, кому тоді дістався твій подарунок?",
                    "💌 Відкрити лист знову", url)
                : new("🎄 Look what I found in the sleigh!",
                    "It’s your letter from a Christmas past. Remember who you picked a present for?",
                    "💌 Reopen my letter", url);

        var title = uk ? "🎅 Таємний Санта" : "🎅 Secret Santa";
        var name = SingleLine(person.EventName, 180);
        if (name.Length > 0) title += $" · {name}";
        var organizer = person.Organizer.Trim().TrimStart('@');
        string? host = SecretSantaMember.ValidLogin(organizer)
            ? $"{(uk ? "Організатор" : "Organizer")} · @{organizer}" : null;
        string? budget = null;
        if (person.MaxPrice is > 0 && !string.IsNullOrWhiteSpace(person.Currency))
        {
            var amount = person.MaxPrice.Value.ToString("N0", CultureInfo.GetCultureInfo(uk ? "uk-UA" : "en-US"));
            var currency = SingleLine(person.Currency, 24);
            if (uk && currency.Equals("UAH", StringComparison.OrdinalIgnoreCase)) currency = "грн";
            budget = uk ? $"до {amount} {currency}" : $"up to {amount} {currency}";
        }

        return uk
            ? new(title, "Привіт! Ти береш участь у цьогорічному обміні подарунками 🎄\n\n" +
                "Жеребкування вже відбулося, і тепер ти можеш дізнатися, для кого готуватимеш подарунок.",
                "🎁 Дізнатися, кому я дарую", url, host, "Бюджет подарунка", budget, "Тільки нікому не розповідай 🤫")
            : new(title, "Hi! You’re in this year’s gift exchange 🎄\n\n" +
                "The names have been drawn. Open your letter to see who you’re getting a gift for.",
                "🎁 Who am I buying for?", url, host, "Gift budget", budget, "Keep it between us 🤫");
    }

    // Keep organizer-entered fields within the photo caption limit and on a single line.
    private static string SingleLine(string value, int maxLength)
    {
        var line = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= maxLength) return line;
        var end = char.IsHighSurrogate(line[maxLength - 1]) ? maxLength - 1 : maxLength;
        return line[..end] + "…";
    }

    public async Task<MatchContact[]> Preview(TelegramAuth auth, string uid, bool archived)
    {
        if (!auth.IsAdmin || auth.Id is null || auth.Login is null) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        // A renamed tracked chat supersedes any older lookup for that ID. Mixed or
        // ambiguous usernames cannot safely identify a participant.
        var rows = await db.Database.SqlQuery<MatchContact>($"""
            SELECT m.name AS Name, m.telegram_login AS Login, e.share_slug AS Slug,
                CASE WHEN json_extract(nullif(e.metadata,''), '$.language')='uk' THEN 'uk' ELSE 'en' END AS Language,
                e.name AS EventName, e.owner_id AS Organizer,
                json_extract(nullif(e.metadata,''), '$.maxPrice.Value') AS MaxPrice,
                json_extract(nullif(e.metadata,''), '$.maxPrice.Currency') AS Currency,
                CASE WHEN u.Id IS NOT NULL AND u.Id <> r.TelegramId THEN NULL
                     ELSE coalesce(u.Id, r.TelegramId) END AS Id,
                (u.Id IS NULL AND r.TelegramId IS NOT NULL) AS Recovered,
                CASE WHEN a.Unavailable IS NOT NULL THEN 0
                     WHEN u.Id IS NOT NULL THEN u.Subscribed AND NOT u.Deactivated
                     WHEN r.TelegramId IS NOT NULL THEN NOT r.Deactivated
                     ELSE 0 END AS Eligible,
                s.TargetId, s.AttemptedAt, s.Failure, s.ViewedAt, a.Unavailable, u.WriteAccessGrantedAt
            FROM santa_event_membership m
            JOIN santa_event e ON m.event_uid=e.uid
            LEFT JOIN match_link_status s ON s.EventUid=m.event_uid AND s.Login=m.telegram_login
            LEFT JOIN telegram_users u ON u.Username=m.telegram_login COLLATE NOCASE
            LEFT JOIN roster_lookups r ON r.Username=m.telegram_login COLLATE NOCASE
                AND NOT EXISTS (SELECT 1 FROM telegram_users t WHERE t.Id=r.TelegramId)
            LEFT JOIN chat_availability a ON a.ChatId=coalesce(u.Id,r.TelegramId)
            WHERE e.uid={uid} AND e.archived={archived} AND e.owner_id={auth.Login.Login} COLLATE NOCASE
                AND EXISTS (SELECT 1 FROM admin_binding WHERE Slot=1 AND TelegramId={auth.Id.Id})
            ORDER BY m.name COLLATE NOCASE
            """).ToArrayAsync();
        var byId = rows.ToLookup(r => r.Id);
        return rows.GroupBy(r => r.Login, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var row = group.First();
            return group.Count() == 1 && row.Id is > 0 && byId[row.Id].Count() == 1
                ? row : row with { Id = null, Eligible = false, Recovered = false, WriteAccessGrantedAt = null };
        }).ToArray();
    }

    public async Task RecordView(TelegramAuth auth, string uid)
    {
        if (!auth.IsLoggedIn || auth.Login is null) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync();
        // Only the signed-in participant's own roster entry can be marked. A direct
        // visit counts too, even when they have never messaged the bot.
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO match_link_status (EventUid, Login, ViewedAt)
            SELECT event_uid, telegram_login, {DateTime.UtcNow}
            FROM santa_event_membership
            WHERE event_uid={uid} AND telegram_login={auth.Login.Login} COLLATE NOCASE
            ON CONFLICT(EventUid, Login) DO UPDATE SET ViewedAt=excluded.ViewedAt
            WHERE match_link_status.ViewedAt IS NULL
            """);
        if (changed > 0) live?.MatchChanged(uid);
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
                var failure = await deliver(person.Id.Value, Message(person, archived));
                await using var db = await factory.CreateDbContextAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO match_link_status (EventUid, Login, TargetId, AttemptedAt, Failure)
                    VALUES ({uid}, {person.Login}, {person.Id.Value}, {DateTime.UtcNow}, {failure})
                    ON CONFLICT(EventUid, Login) DO UPDATE SET
                        TargetId=excluded.TargetId, AttemptedAt=excluded.AttemptedAt, Failure=excluded.Failure
                    """);
                live?.MatchChanged(uid);
                if (failure == null) sent++;
                await Task.Delay(100);
            }
            return sent;
        }
        finally { sending.Release(); }
    }
}
