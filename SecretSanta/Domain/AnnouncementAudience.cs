using SecretSanta.Domain.Data;

namespace SecretSanta.Domain;

public record Recipient(long Id, string? Username, string DisplayName, BotUser? User, RosterLookup? Lookup)
{
    public bool Recovered => User is null;
    public bool Deactivated => User?.Deactivated ?? Lookup!.Deactivated;
    public string? Unavailable => User?.Unavailable ?? Lookup?.Unavailable;
    public DateTime? VerifiedAt => User?.VerifiedAt ?? Lookup?.VerifiedAt;
    public bool Eligible => User?.Eligible ?? (!Deactivated && Unavailable == null);

    public static Recipient[] From(Dashboard dashboard)
    {
        var people = dashboard.Users.ToDictionary(u => u.Id,
            u => new Recipient(u.Id, u.Username, u.DisplayName, u, null));
        foreach (var person in dashboard.History)
        {
            if (person.Lookup is not { } lookup) continue;
            // A tracked chat always wins, including a renamed or opted-out account.
            people.TryAdd(lookup.TelegramId, new(lookup.TelegramId, person.Login, person.Names, null, lookup));
        }
        return people.Values.ToArray();
    }
}

public class AnnouncementAudience
{
    private readonly HashSet<long> excluded = new();
    private readonly HashSet<long> manual = new();

    public bool Selected(Recipient person) => person.Eligible &&
        (person.Recovered ? manual.Contains(person.Id) : !excluded.Contains(person.Id));

    public void Toggle(Recipient person, bool include)
    {
        if (!person.Eligible) return;
        var set = person.Recovered ? manual : excluded;
        if (person.Recovered == include) set.Add(person.Id);
        else set.Remove(person.Id);
    }

    public void SelectSubscribers() => excluded.Clear();

    public void Clear(IEnumerable<Recipient> people)
    {
        manual.Clear();
        excluded.UnionWith(people.Select(p => p.Id));
    }
}
