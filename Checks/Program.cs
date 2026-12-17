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
for (int n = 2; n <= 30; n++) {
    var members = Enumerable.Range(0,n).Select(i => new SecretSantaMember($"Name{i}", $"User{i}")).ToArray();
    var party = SecretSantaEvent.Create("Test", members, new Metadata(JsonDocument.Parse("{}")));
    Check(party.Opponents.All(p => p.Key != p.Value) && party.Opponents.Values.Distinct().Count() == n);
    if (n == 3) await persistence.SaveEvent(party);
}
Check((await persistence.GetEventsFor("user0")).Length == 1);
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
Check(!await directory.CanAnnounce(auth, 999, manuallyRecovered: true));
await directory.SetDeactivated(auth, recovered.Id, true);
Check(!await directory.CanAnnounce(auth, recovered.Id, manuallyRecovered: true));
await directory.Observe(recovered.Id, "renamed_guest", "Test", "/start");
var merged = Recipient.From(await directory.Read(auth));
Check(merged.Length == 2 && merged.Single(p => p.Id == recovered.Id) is { Recovered: false, Deactivated: true });
await directory.SetDeactivated(auth, recovered.Id, false);
await directory.Observe(recovered.Id, "renamed_guest", "Test", "/stop");
Check(!await directory.CanAnnounce(auth, recovered.Id, manuallyRecovered: true));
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
