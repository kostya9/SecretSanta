using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SecretSanta.Domain;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;
using System.Text.Json;

static void Check(bool result) {
    if (!result) throw new Exception("Check failed");
}
var services = new ServiceCollection();
using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
connection.Open();
services.AddDbContextFactory<SqliteDbContext>(o => o.UseSqlite(connection));
using var provider = services.BuildServiceProvider();
var factory = provider.GetRequiredService<IDbContextFactory<SqliteDbContext>>();
using var db = factory.CreateDbContext();
db.Database.Migrate();
var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
config["SANTA_ADMIN_USERNAME"] = "test_admin";
var directory = new BotDirectory(factory, config);
var auth = new TelegramAuth();
try { await directory.Read(auth); throw new Exception("Anonymous directory access"); }
catch (UnauthorizedAccessException) {}
Check(!await directory.AuthorizeVerifiedLogin(1, "test_admin"));
config["SANTA_ADMIN_UNTIL"] = DateTimeOffset.UtcNow.AddHours(1).ToString("o");
Check(!await directory.AuthorizeVerifiedLogin(2, "other"));
Check(await directory.AuthorizeVerifiedLogin(1, "Test_Admin"));
Check(!await directory.AuthorizeVerifiedLogin(2, "test_admin"));
config["SANTA_ADMIN_UNTIL"] = "";
Check(await directory.AuthorizeVerifiedLogin(1, "renamed"));
auth.UpdateLogin(new(1), new("renamed"), true);
await directory.Observe(1, "old", "Name", "/start");
await directory.Observe(1, "renamed", "Name", "/stop");
await directory.Observe(1, "renamed", "Name", "hello");
await directory.Delivery(1, "Telegram 403");
var user = (await directory.Read(auth)).Users.Single();
Check(!user.Subscribed && user.FailedAt != null && user.Username == "renamed");
await directory.Observe(1, null, "Name", "/start");
await directory.Delivery(1, null);
Check((await directory.Read(auth)).Users.Single() is { Subscribed: true, FailedAt: null, Username: null });
Check(await directory.CanAnnounce(auth, 1));
await directory.SetDeactivated(auth, 1, true);
await directory.Observe(1, "renamed", "Name", "/start");
Check(!await directory.CanAnnounce(auth, 1));
Check((await directory.Read(auth)).Users.Single() is { Subscribed: true, Eligible: false, Deactivated: true });
await directory.Observe(1, "renamed", "Name", "/stop");
await directory.SetDeactivated(auth, 1, false);
Check(!await directory.CanAnnounce(auth, 1));
await directory.Observe(1, "renamed", "Name", "/start");
Check(await directory.CanAnnounce(auth, 1));
Check(!await directory.CanAnnounce(auth, 999));
try { await directory.SetDeactivated(new TelegramAuth(), 1, true); throw new Exception("Unauthorized deactivation"); }
catch (UnauthorizedAccessException) {}
var persistence = new Persistence(factory);
var languageSettings = new Metadata(JsonDocument.Parse("""{"maxPrice":{"Value":250,"Currency":"UAH"},"other":42}""")).WithLanguage("uk");
Check(languageSettings.Language == "uk" && languageSettings.TryGetPrice(out var keptPrice)
    && keptPrice.Value == 250 && languageSettings.Content.RootElement.GetProperty("other").GetInt32() == 42);
for (int n = 2; n <= 30; n++) {
    var members = Enumerable.Range(0,n).Select(i => new SecretSantaMember($"Name{i}", $"User{i}")).ToArray();
    var party = SecretSantaEvent.Create("Test", members, new Metadata(JsonDocument.Parse("{}")));
    Check(party.Opponents.All(p => p.Key != p.Value) && party.Opponents.Values.Distinct().Count() == n);
    if (n == 3) await persistence.SaveEvent(party);
}
Check((await persistence.GetEventsFor("user0")).Length == 1);
Check(EventLinks.Capacity == 16_777_216);
for (var i = 0; i < 1000; i++)
    Check(System.Text.RegularExpressions.Regex.IsMatch(EventLinks.Generate(), "^[a-z]+-[a-z]+-at-[a-z]+-[a-z]+$"));
var existing = (await persistence.GetEventsFor("user0")).Single();
Check(existing.ShareSlug.Length > 0 && existing.MatchesKey(existing.Uid));
await db.Database.ExecuteSqlRawAsync("UPDATE santa_event SET share_slug=NULL");
await persistence.EnsureEventLinks();
var linked = (await persistence.GetEventsFor("user0")).Single();
await persistence.EnsureEventLinks();
Check(linked.ShareSlug.Length > 0 && linked.Uid == existing.Uid
    && (await persistence.GetEventsFor("user0")).Single().ShareSlug == linked.ShareSlug);
var second = SecretSantaEvent.Create("Another", [new("P","p"), new("Q","q")], new Metadata(JsonDocument.Parse("{}")));
await persistence.SaveEvent(second);
Check(second.ShareSlug != linked.ShareSlug);
try
{
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE santa_event SET share_slug={linked.ShareSlug.ToUpperInvariant()} WHERE uid={second.Uid}");
    throw new Exception("Duplicate event link was accepted");
}
catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067) { }
await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM santa_event WHERE uid={second.Uid}");
Console.WriteLine("Event link capacity, uniqueness, format, backfill and persistence checks passed.");
Check((await directory.Read(auth)).Members.Length == 3);
await db.Database.ExecuteSqlRawAsync(
    "INSERT INTO roster_lookups (Username,TelegramId,ChatVisible,CheckedAt) VALUES ('user0', 123456, 1, '2026-12-17 00:00:00')");
var history = await directory.Read(auth);
Check(history.History.Length == 3 && history.History.Single(p => p.Login == "User0").Lookup
    is { TelegramId: 123456, ChatVisible: true });
Check(history.Users.Length == 1 && !await directory.CanAnnounce(auth, 123456));
var people = Recipient.From(history);
var recovered = people.Single(p => p.Recovered);
var audience = new AnnouncementAudience();
Check(people.Count(audience.Selected) == 1 && !audience.Selected(recovered));
audience.Clear(people);
Check(!people.Any(audience.Selected));
audience.SelectSubscribers();
Check(!audience.Selected(recovered));
audience.Toggle(recovered, true);
var preview = people.Where(audience.Selected).ToArray();
Check(preview.Length == 2 && preview.Single(p => p.Recovered).Id == 123456);
Check(await directory.CanAnnounce(auth, recovered.Id, manuallyRecovered: true));
var checkedAt = DateTime.UtcNow;
Check((await directory.DueForCheck(checkedAt.AddDays(-1), default)).SequenceEqual([recovered.Id]));
await directory.SetAvailability(recovered.Id, "Bot blocked", checkedAt);
await directory.SetAvailability(recovered.Id, null, checkedAt.AddSeconds(-1));
await directory.SetAvailability(999, null, checkedAt);
Check(!await directory.CanAnnounce(auth, recovered.Id, true));
Check(!audience.Selected(Recipient.From(await directory.Read(auth)).Single(p => p.Recovered)));
Check(!await db.Database.SqlQueryRaw<long>("SELECT ChatId AS Value FROM chat_availability WHERE ChatId=999").AnyAsync());
Check((await directory.DueForCheck(checkedAt.AddDays(-1), default)).Length == 0);
await directory.SetAvailability(recovered.Id, null, DateTime.UtcNow);
Check(await directory.CanAnnounce(auth, recovered.Id, true));
Check(!await directory.CanAnnounce(auth, 999, manuallyRecovered: true));
await directory.SetDeactivated(auth, recovered.Id, true);
Check(!(await directory.DueForCheck(DateTime.UtcNow.AddDays(2), default)).Contains(recovered.Id));
Check(!await directory.CanAnnounce(auth, recovered.Id, manuallyRecovered: true));
await directory.Observe(recovered.Id, "renamed_guest", "Test", "/start");
var merged = Recipient.From(await directory.Read(auth));
Check(merged.Length == 2 && merged.Single(p => p.Id == recovered.Id) is { Recovered: false, Deactivated: true });
await directory.SetDeactivated(auth, recovered.Id, false);
await directory.Observe(recovered.Id, "renamed_guest", "Test", "/stop");
await directory.SetAvailability(recovered.Id, null, DateTime.UtcNow);
Check(!(await directory.DueForCheck(DateTime.UtcNow.AddDays(2), default)).Contains(recovered.Id));
Check(!await directory.CanAnnounce(auth, recovered.Id, manuallyRecovered: true));
Console.WriteLine("Silent chat checks, block status, stale results and opt-out protection passed.");
Console.WriteLine("Recovered selection, preview, deduplication and opt-out checks passed.");
auth.Logout();
Check(!auth.IsAdmin);
Console.WriteLine("Directory, authorization, migration and draw checks passed.");
const string testToken = "123456789:ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghi";
using var bot = new BotWrapper(testToken, directory, persistence,
    Microsoft.Extensions.Logging.Abstractions.NullLogger<BotWrapper>.Instance);
JsonElement Signed(long date, bool tamper = false, int id = 123, string username = "test_admin")
{
    var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(testToken));
    var bytes = System.Text.Encoding.UTF8.GetBytes($"auth_date={date}\nid={id}\nusername={username}");
    var hash = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(key, bytes));
    return JsonSerializer.SerializeToElement(new { id = tamper ? id + 1 : id, username, auth_date = date, hash });
}
long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
Check(bot.IsValidPayload(Signed(now)));
Check(!bot.IsValidPayload(Signed(now, true)));
Check(!bot.IsValidPayload(Signed(now - 600)));
Console.WriteLine("Telegram signature and expiry checks passed.");
await SessionChecks.Run(testToken, Signed(now), Signed(now, true), Signed(now, id: 321, username: "ordinary_owner"));
