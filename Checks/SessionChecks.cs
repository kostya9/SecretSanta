using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecretSanta;
using SecretSanta.Domain;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;

static class SessionChecks
{
    public static async Task Run(string botKey, JsonElement signed, JsonElement invalid)
    {
        var folder = Directory.CreateTempSubdirectory("santa-test-");
        try
        {
            using var host = await Host.CreateDefaultBuilder()
                .ConfigureWebHostDefaults(web => web
                    .UseTestServer()
                    .UseEnvironment("Production")
                    .UseConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
                    {
                        ["DOTNET_SQLITE_DB_PATH"] = folder.FullName,
                        ["DOTNET_BOT_KEY"] = botKey,
                        ["SANTA_ADMIN_USERNAME"] = "test_admin",
                        ["SANTA_ADMIN_UNTIL"] = DateTimeOffset.UtcNow.AddHours(1).ToString("o")
                    }).Build())
                    .UseStartup<Startup>()).StartAsync();
            using var db = host.Services.GetRequiredService<IDbContextFactory<SqliteDbContext>>().CreateDbContext();
            await db.Database.MigrateAsync();
            var directory = host.Services.GetRequiredService<BotDirectory>();
            var auth = new TelegramAuth();
            auth.UpdateLogin(new(123), new("test_admin"), true);
            await directory.Observe(100, "active", "Active", "/start");
            await directory.Observe(101, "paused", "Paused", "/start");
            await directory.Observe(102, "unsubscribed", "Unsubscribed", "/stop");
            await directory.SetDeactivated(auth, 101, true);
            var party = SecretSantaEvent.Create("Past gathering",
                [new("Host", "test_admin"), new("Guest", "previous_guest")], new Metadata(JsonDocument.Parse("{}")));
            await host.Services.GetRequiredService<Persistence>().SaveEvent(party);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO roster_lookups (Username,TelegramId,ChatVisible,CheckedAt) VALUES ('previous_guest', 123456, 1, '2026-12-17 00:00:00')");

            using var client = host.GetTestClient();
            client.BaseAddress = new Uri("https://localhost");
            using var guest = await client.GetAsync("/admin");
            var page = await guest.Content.ReadAsStringAsync();
            Assert(page.Contains("id=\"telegram-login\"") && !page.Contains("Announcement recipients"));
            var csrfCookie = guest.Headers.GetValues("Set-Cookie").Single(s => s.Contains("Antiforgery")).Split(';')[0];
            client.DefaultRequestHeaders.Add("Cookie", csrfCookie);
            Assert((await client.PostAsJsonAsync("/auth/telegram", signed)).StatusCode == HttpStatusCode.Unauthorized);
            client.DefaultRequestHeaders.Add("RequestVerificationToken", Token(page));
            Assert((await client.PostAsJsonAsync("/auth/telegram", invalid)).StatusCode == HttpStatusCode.Unauthorized);
            using var login = await client.PostAsJsonAsync("/auth/telegram", signed);
            Assert(login.StatusCode == HttpStatusCode.NoContent);
            var session = login.Headers.GetValues("Set-Cookie").Single(s => s.StartsWith("__Host-Santa="));
            Assert(new[] { "httponly", "secure", "expires=", "samesite=lax" }
                .All(s => session.Contains(s, StringComparison.OrdinalIgnoreCase)));
            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("Cookie", csrfCookie + "; " + session.Split(';')[0]);
            var adminPage = await client.GetStringAsync("/admin");
            Assert(adminPage.Contains("Announcement recipients") && adminPage.Contains("1 of 2 eligible selected"));
            Assert(adminPage.Contains("1 recovered") && adminPage.Contains("0 manually selected")
                && adminPage.Contains("recipient-state recovered") && adminPage.Contains("Export CSV (4)"));
            Assert(adminPage.Contains("Unverified ID 123456") && adminPage.Contains("Previous participants (2)"));
            Assert((await client.GetStringAsync("/NewEvent")).Contains("Past gathering (2)"));
            var boxes = Regex.Matches(adminPage, "<input type=\"checkbox\"[^>]*>").Select(m => m.Value).ToArray();
            Assert(boxes.Length == 4 && boxes.Count(s => s.Contains("checked") && !s.Contains("disabled")) == 1
                && boxes.Count(s => !s.Contains("checked") && !s.Contains("disabled")) == 1
                && boxes.Count(s => s.Contains("disabled") && !s.Contains("checked")) == 2);
            Assert((await client.GetStringAsync("/")).Contains("test_admin"));
            client.DefaultRequestHeaders.Add("RequestVerificationToken", Token(adminPage));
            using var logout = await client.PostAsync("/auth/logout", null);
            Assert(logout.StatusCode == HttpStatusCode.NoContent &&
                logout.Headers.GetValues("Set-Cookie").Any(s => s.StartsWith("__Host-Santa=;")));
            client.DefaultRequestHeaders.Clear();
            Assert(!(await client.GetStringAsync("/admin")).Contains("Announcement recipients"));
            await host.StopAsync();
            Console.WriteLine("Sign-in, refresh, default recipients, opt-out, deactivation and logout checks passed.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    static void Assert(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Session check failed on line {line}");
    }
}
