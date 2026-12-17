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
    public static async Task Run(string botKey, JsonElement signed, JsonElement invalid, JsonElement ordinary)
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
            var anonymousMatch = await client.GetStringAsync(party.MatchPath);
            Assert(anonymousMatch.Contains("id=\"telegram-login\"") && !anonymousMatch.Contains("previous_guest"));
            Assert(anonymousMatch.Contains("Telegram account on the guest list") && anonymousMatch.Contains("/whoamisantafor"));
            Assert(!page.Contains("account on the guest list"));
            client.DefaultRequestHeaders.Add("Accept-Language", "uk-UA");
            Assert(WebUtility.HtmlDecode(await client.GetStringAsync(party.EventPath)).Contains("зі списку гостей"));
            Assert(!WebUtility.HtmlDecode(await client.GetStringAsync("/NewEvent")).Contains("зі списку гостей"));
            client.DefaultRequestHeaders.Remove("Accept-Language");
            Assert(anonymousMatch.Contains("class=\"locale\"") && !anonymousMatch.Contains("account-toggle")
                && !anonymousMatch.Contains("#account"));
            Assert(page.Contains("id=\"telegram-login\"") && !page.Contains("Announcement recipients") && !page.Contains("botinvite/"));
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
            Assert(adminPage.Contains("Chat details") && !adminPage.Contains("Search keeps your selections.")
                && !adminPage.Contains("Grouped by event username.") && !adminPage.Contains("currently logged in as"));
            Assert(adminPage.Contains("account-toggle") && adminPage.Contains("class=\"admin-link"));
            Assert(adminPage.Contains(BotWrapper.InviteUrl) && adminPage.Contains("Invite in Telegram"));
            Assert(adminPage.Contains("Announcement recipients") && WebUtility.HtmlDecode(adminPage).Contains("Selected · 1"));
            Assert(adminPage.Contains("recipient-state recovered") && adminPage.Contains("Unverified ID 123456")
                && adminPage.Contains("Sort and export") && adminPage.Contains("admin-dock"));
            Assert(!adminPage.Contains("Previous participants") && !adminPage.Contains("Events and participants")
                && !adminPage.Contains("Past gathering") && !adminPage.Contains("Registrations by month")
                && !adminPage.Contains("<textarea") && !adminPage.Contains("Confirm and send"));
            Assert((await client.GetStringAsync("/admin?view=events")).Contains("No events by other organizers yet."));
            var stats = await client.GetStringAsync("/admin?view=stats");
            Assert(stats.Contains("Registrations by month") && stats.Contains("Tracked chats")
                && !stats.Contains("previous_guest") && !stats.Contains("Announcement recipients"));
            await directory.SetAvailability(123456, "Bot blocked", DateTime.UtcNow);
            var blocked = await client.GetStringAsync("/admin");
            Assert(blocked.Contains("Bot blocked") && Regex.Matches(blocked, "<input type=\"checkbox\"[^>]*disabled").Count == 3);
            await directory.SetAvailability(123456, null, DateTime.UtcNow);
            var newEvent = await client.GetStringAsync("/NewEvent");
            client.DefaultRequestHeaders.Add("Accept-Language", "uk-UA");
            var ukEvent = await client.GetStringAsync("/NewEvent");
            var ukLetter = WebUtility.HtmlDecode(await client.GetStringAsync(party.MatchPath));
            var ukHost = WebUtility.HtmlDecode(await client.GetStringAsync(party.EventPath));
            var ukAdmin = WebUtility.HtmlDecode(await client.GetStringAsync("/admin"));
            client.DefaultRequestHeaders.Remove("Accept-Language");
            Assert(ukAdmin.Contains("Одержувачі оголошення") && ukAdmin.Contains("Деталі чату")
                && ukAdmin.Contains("Інші події") && ukAdmin.Contains("Написати") && !ukAdmin.Contains("Попередні учасники"));
            Assert(!newEvent.Contains("seal each letter") && !newEvent.Contains("Sets the postcard text"));
            Assert(WebUtility.HtmlDecode(ukEvent).Contains("Мова події та повідомлень"));
            Assert(ukHost.Contains("Що означають статуси?"));
            foreach (var ukPage in new[] { ukLetter, ukHost })
            {
                Assert(ukPage.Contains("Відкрити лист") && !ukPage.Contains("Приватність") && !ukPage.Contains("час першого відкриття"));
                Assert(!ukPage.Contains("Час першого перегляду зберігається") && !ukPage.Contains("Поруч нікого немає"));
            }
            Assert(Regex.IsMatch(ukEvent, "<option[^>]*value=\"uk\"[^>]*selected"));
            Assert(newEvent.Contains("id=\"event-language\"") && newEvent.Contains("Past gathering (2)") && newEvent.Contains("guest-search")
                && newEvent.Contains("previous_guest") && newEvent.Contains("@active") && !newEvent.Contains("123456"));
            var reused = await client.GetStringAsync($"/NewEvent?from={party.Uid}");
            Assert(reused.Contains("Added 1.") && reused.Contains("Remove Guest"));
            var eventPage = await client.GetStringAsync($"/{party.Uid}/selected");
            var shortPage = await client.GetStringAsync(party.EventPath);
            Assert(shortPage.Contains("Open my letter") && !shortPage.Contains("Privacy") && !shortPage.Contains("the time you first open"));
            Assert(shortPage.Contains("<details class=\"status-help\">") && !shortPage.Contains("Earlier activity"));
            Assert(shortPage.Contains("id=\"event-language\""));
            Assert(eventPage.Contains(party.MatchPath) && shortPage.Contains(party.MatchPath)
                && shortPage.Contains("Send match links via Telegram") && !shortPage.Contains("WhoAmISecretSantaFor"));
            Assert((await client.GetStringAsync($"/NewEvent?from={party.ShareSlug}")).Contains("Remove Guest"));
            Assert(eventPage.Contains("Send match links via Telegram") && !eventPage.Contains("/NewEvent?from=")
                && Regex.Matches(eventPage, "class=\"roster\"").Count == 1 && eventPage.Contains("match-status-list")
                && Regex.Matches(eventPage, "href=\"https://t.me/previous_guest\"").Count == 1
                && !eventPage.Contains("Confirm and send") && !adminPage.Contains("Send match links via Telegram"));
            await CheckInvitationLanguage(host, client, auth, party);
            await CheckMatchStatus(host.Services, client, auth, directory, party);
            await CheckMatchLinks(host.Services, auth, directory, party);
            await CheckWriteAccess(host.Services, client, auth, directory);
            party.SetArchived(true);
            await host.Services.GetRequiredService<Persistence>().SaveArchived(party);
            foreach (var route in new[] { party.EventPath, party.MatchPath })
            {
                var archived = await client.GetStringAsync(route);
                Assert(Regex.Matches(archived, "class=\"archive-flag\"").Count == 1
                    && !archived.Contains("past draw") && !archived.Contains("history only"));
            }
            Console.WriteLine("English and Ukrainian sign-in, letter screens, status hints and archive copy passed.");
            var boxes = Regex.Matches(adminPage, "<input type=\"checkbox\"[^>]*>").Select(m => m.Value).ToArray();
            Assert(boxes.Length == 4 && boxes.Count(s => s.Contains("checked") && !s.Contains("disabled")) == 1
                && boxes.Count(s => !s.Contains("checked") && !s.Contains("disabled")) == 1
                && boxes.Count(s => s.Contains("disabled") && !s.Contains("checked")) == 2);
            Assert((await client.GetStringAsync("/")).Contains("test_admin"));
            var other = SecretSantaEvent.Create("Ordinary event",
                [new("Owner", "ordinary_owner"), new("Guest", "manual_guest")], new Metadata(JsonDocument.Parse("{}")));
            await host.Services.GetRequiredService<Persistence>().SaveEvent(other);
            var joined = SecretSantaEvent.Create("Joined as a guest",
                [new("Host", "another_host"), new("Guest", "test_admin")], new Metadata(JsonDocument.Parse("{}")));
            await host.Services.GetRequiredService<Persistence>().SaveEvent(joined);
            joined.SetArchived(true);
            await host.Services.GetRequiredService<Persistence>().SaveArchived(joined);
            var mine = SecretSantaEvent.Create("Also my event",
                [new("Host", "TEST_ADMIN"), new("Guest", "manual_guest")], new Metadata(JsonDocument.Parse("{}")));
            await host.Services.GetRequiredService<Persistence>().SaveEvent(mine);
            var others = WebUtility.HtmlDecode(await client.GetStringAsync("/admin?view=events"));
            Assert(others.Contains(other.Name) && others.Contains("@ordinary_owner") && others.Contains(joined.Name)
                && others.Contains("@another_host") && others.Contains("Archived") && !others.Contains(mine.Name)
                && !others.Contains(party.Name) && !others.Contains("manual_guest") && !others.Contains(other.MatchPath)
                && !others.Contains("Announcement recipients") && !others.Contains("Send match links"));
            client.DefaultRequestHeaders.Add("RequestVerificationToken", Token(adminPage));
            using var logout = await client.PostAsync("/auth/logout", null);
            Assert(logout.StatusCode == HttpStatusCode.NoContent &&
                logout.Headers.GetValues("Set-Cookie").Any(s => s.StartsWith("__Host-Santa=;")));
            client.DefaultRequestHeaders.Clear();
            Assert(!(await client.GetStringAsync("/admin")).Contains("Announcement recipients"));

            Assert(!(await client.GetStringAsync("/admin?view=events")).Contains(other.Name));
            client.DefaultRequestHeaders.Add("Cookie", csrfCookie);
            client.DefaultRequestHeaders.Add("RequestVerificationToken", Token(page));
            using var secondLogin = await client.PostAsJsonAsync("/auth/telegram", ordinary);
            Assert(secondLogin.StatusCode == HttpStatusCode.NoContent);
            var otherSession = secondLogin.Headers.GetValues("Set-Cookie").Single(s => s.StartsWith("__Host-Santa="));
            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("Cookie", csrfCookie + "; " + otherSession.Split(';')[0]);
            var restricted = await client.GetStringAsync("/admin?view=events");
            Assert(restricted.Contains("Restricted page") && !restricted.Contains(joined.Name) && !restricted.Contains("@another_host"));
            Console.WriteLine("Admin views, other organizers, case-insensitive ownership and roster privacy checks passed.");
            foreach (var uid in new[] { other.Uid, party.Uid })
            {
                var manual = await client.GetStringAsync($"/NewEvent?from={uid}");
                Assert(manual.Contains("Add Participant") && !manual.Contains("guest-search") && !manual.Contains("past-event")
                    && !manual.Contains("previous_guest") && !manual.Contains("manual_guest") && !manual.Contains("@active"));
            }
            var inaccessible = await client.GetStringAsync($"/{party.Uid}/WhoAmISecretSantaFor");
            Assert(!Regex.IsMatch(inaccessible, "<button[^>]* data-open") && !inaccessible.Contains("Past gathering") && !inaccessible.Contains("previous_guest"));
            var owned = await client.GetStringAsync($"/{other.Uid}/selected");
            Assert(owned.Contains("account-toggle") && !owned.Contains("admin-link") && !owned.Contains("#account"));
            Assert(Regex.IsMatch(owned, @"<details class=""account"".*?class=""languages"".*?class=""logout"".*?</details>",
                RegexOptions.Singleline));
            var outsider = await client.GetStringAsync(party.MatchPath);
            Assert(!Regex.IsMatch(outsider, "<button[^>]* data-open") && !outsider.Contains("previous_guest") && !outsider.Contains(party.Name));
            var sealedPage = await client.GetStringAsync(other.MatchPath);
            Assert(sealedPage.Contains("img/sealed.svg") && !sealedPage.Contains("manual_guest"));
            Assert(owned.Contains("Ordinary event") && !owned.Contains("botinvite/") && !owned.Contains("Send match links") && !owned.Contains("Reuse this guest list")
                && !owned.Contains("Match status") && !owned.Contains("match-status-list"));
            Console.WriteLine("Admin-only guest search, event-only controls and private roster reuse checks passed.");
            await host.StopAsync();
            Console.WriteLine("Sign-in, refresh, default recipients, opt-out, deactivation and logout checks passed.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private static async Task CheckInvitationLanguage(IHost host, HttpClient signedIn, TelegramAuth owner, SecretSantaEvent party)
    {
        var persistence = host.Services.GetRequiredService<Persistence>();
        await persistence.SaveLanguage(owner, party, "uk");
        using var visitor = host.GetTestClient();
        visitor.BaseAddress = new Uri("https://localhost");
        visitor.DefaultRequestHeaders.Add("Accept-Language", "en-US");
        foreach (var path in new[] { party.MatchPath, party.EventPath.ToUpperInvariant() + "/?from=tg",
            $"/{party.Uid}/WhoAmISecretSantaFor", $"/{party.Uid.ToUpperInvariant()}/selected" })
        {
            using var response = await visitor.GetAsync(path);
            var login = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert(login.Contains("<html lang=\"uk\">") && login.Contains("зі списку гостей")
                && !login.Contains(party.Name) && !login.Contains("previous_guest"));
            Assert(!response.Headers.GetValues("Set-Cookie").Any(c => c.Contains(".AspNetCore.Culture")));
            var member = WebUtility.HtmlDecode(await signedIn.GetStringAsync(path));
            Assert(member.Contains("<html lang=\"uk\">") && member.Contains("Відкрити лист") && !member.Contains("data-open-letter=\"\""));
        }
        foreach (var path in new[] { "/", "/admin", "/s/unknown-event", "/NewEvent?from=" + party.ShareSlug,
            party.EventPath + "?culture=en" })
            Assert((await visitor.GetStringAsync(path)).Contains("<html lang=\"en\">"));

        using var language = await visitor.GetAsync("/localization?culture=en&redirectUri=/");
        var preference = language.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(".AspNetCore.Culture=")).Split(';')[0];
        visitor.DefaultRequestHeaders.Add("Cookie", preference);
        Assert((await visitor.GetStringAsync(party.MatchPath)).Contains("Telegram account on the guest list"));
        using var explicitEnglish = new HttpRequestMessage(HttpMethod.Get, party.EventPath);
        explicitEnglish.Headers.Add("Cookie", signedIn.DefaultRequestHeaders.GetValues("Cookie").Single() + "; " + preference);
        using var english = await signedIn.SendAsync(explicitEnglish);
        Assert((await english.Content.ReadAsStringAsync()).Contains("Open my letter"));
        await persistence.SaveLanguage(owner, party, "en");
        Assert((await signedIn.GetStringAsync(party.MatchPath)).Contains("Open my letter"));
        Console.WriteLine("Ukrainian invitations, legacy routes, preference priority and language isolation passed.");
    }

    private static async Task CheckWriteAccess(IServiceProvider services, HttpClient client, TelegramAuth admin,
        BotDirectory directory)
    {
        var bot = services.GetRequiredService<BotWrapper>();
        var links = services.GetRequiredService<MatchLinks>();
        var party = SecretSantaEvent.Create("Invite test",
            [new("Host", "test_admin"), new("Guest", "invited_guest")], new Metadata(JsonDocument.Parse("{}")));
        await services.GetRequiredService<Persistence>().SaveEvent(party);
        var before = await client.GetStringAsync(party.EventPath);
        Assert(before.Contains("https://t.me/botinvite/secret_santa_presents_bot") && !before.Contains("Messaging access granted"));

        // Exercise the installed Telegram.Bot JSON types, including the newer inviter field.
        const string grant = """
            {"update_id":91,"message":{"message_id":25,"date":1780000000,
             "chat":{"type":"private","id":7123456789,"username":"Invited_Guest","first_name":"Guest"},
             "write_access_allowed":{"inviter":{"id":123,"first_name":"Owner","username":"test_admin","is_bot":false}}}}
            """;
        Task Receive(string json) => bot.HandleUpdate(Newtonsoft.Json.JsonConvert.DeserializeObject<Telegram.Bot.Types.Update>(json)!);
        await Receive(grant.Replace("private", "group"));
        Assert((await directory.Read(admin)).Users.All(u => u.Id != 7123456789));
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var live = services.GetRequiredService<LiveUpdates>();
        var refreshed = new TaskCompletionSource<Dashboard>(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = new TaskCompletionSource<MatchContact[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int directoryRefreshes = 0, unrelatedRefreshes = 0;
        var directoryWatch = live.Watch(null, async () =>
        {
            Interlocked.Increment(ref directoryRefreshes);
            refreshed.TrySetResult(await directory.Read(admin));
        }, lifetime.Token);
        var otherWatch = live.Watch("other-event", () =>
        {
            Interlocked.Increment(ref unrelatedRefreshes);
            return Task.CompletedTask;
        }, lifetime.Token);
        var partyWatch = live.Watch(party.Uid, async () =>
        {
            var rows = await links.Preview(admin, party.Uid, false);
            posted.TrySetResult(rows);
            if (rows.Any(c => c.ViewedAt != null)) viewed.TrySetResult();
        }, lifetime.Token);
        await Receive(grant);
        await Receive(grant);
        var granted = DateTimeOffset.FromUnixTimeSeconds(1780000000).UtcDateTime;
        var users = (await refreshed.Task.WaitAsync(lifetime.Token)).Users;
        var user = users.Single(u => u.Id == 7123456789);
        Assert(user.WriteAccessGrantedAt == granted && user.Eligible && user.Username == "Invited_Guest"
            && users.All(u => u.Id != 123) && user.FailedAt == null);
        var contact = (await posted.Task.WaitAsync(lifetime.Token)).Single(c => c.Login == "invited_guest");
        Assert(contact.Id == user.Id && contact.Eligible && !contact.Recovered && contact.WriteAccessGrantedAt == granted
            && contact.AttemptedAt == null && contact.ViewedAt == null);
        Assert((await client.GetStringAsync(party.EventPath)).Contains("Messaging access granted"));
        Assert((await client.GetStringAsync("/admin")).Contains("Messaging access granted"));
        await links.RecordView(admin, party.Uid);
        await viewed.Task.WaitAsync(lifetime.Token);
        lifetime.Cancel();
        await Task.WhenAll(directoryWatch, otherWatch, partyWatch);
        Assert(directoryRefreshes == 1 && unrelatedRefreshes == 1);
        Console.WriteLine("Live directory grants, event updates, burst handling and scoped first views passed.");
        await Receive("""
            {"update_id":92,"message":{"message_id":26,"date":1780000001,
             "from":{"id":123,"first_name":"Owner","username":"test_admin","is_bot":false},
             "chat":{"type":"private","id":7123456790,"first_name":"Another guest"},
             "write_access_allowed":{"inviter":{"id":123,"first_name":"Owner","username":"test_admin","is_bot":false}}}}
            """);
        var after = (await directory.Read(admin)).Users;
        Assert(after.Single(u => u.Id == 7123456790).Username == null && after.All(u => u.Id != 123));
        Assert((await links.Preview(admin, party.Uid, false)).Single(c => c.Login == "test_admin").Id == null);
        await directory.SetAvailability(user.Id, "Bot blocked", DateTime.UtcNow);
        await Receive(grant);
        Assert(!await directory.CanAnnounce(admin, user.Id));
        await directory.Observe(user.Id, user.Username, user.DisplayName, "/stop");
        await Receive(grant.Replace("1780000000", "1780000001"));
        Assert(!await directory.CanAnnounce(admin, user.Id));
        await directory.Observe(user.Id, user.Username, user.DisplayName, "/start");
        await directory.SetDeactivated(admin, user.Id, true);
        await Receive(grant.Replace("1780000000", "1780000002"));
        Assert(!(await links.Preview(admin, party.Uid, false)).Single(c => c.Id == user.Id).Eligible);
        Console.WriteLine("Telegram owner invite JSON, chat identity, grant visibility, replay and opt-out checks passed.");
    }

    private static void CheckSealedLetter(string page)
    {
        var dialog = Regex.Match(page, @"<dialog class=""private-letter""[^>]*>(.*?)</dialog>", RegexOptions.Singleline);
        Assert(dialog.Success && !Regex.IsMatch(dialog.Value, @"<dialog[^>]*\sopen\b"));
        Assert(dialog.Value.Contains("letter-pending") && !dialog.Value.Contains("data-open-letter")
            && !dialog.Value.Contains("letter-recipient") && !dialog.Value.Contains("https://t.me/")
            && !dialog.Value.Contains("previous_guest") && !dialog.Value.Contains(">Guest<"));
    }

    private static async Task CheckMatchStatus(IServiceProvider services, HttpClient client, TelegramAuth admin,
        BotDirectory directory, SecretSantaEvent party)
    {
        var factory = services.GetRequiredService<IDbContextFactory<SqliteDbContext>>();
        var attempts = new List<long>();
        var links = new MatchLinks(factory, (id, _) =>
        {
            attempts.Add(id);
            return Task.FromResult<string?>(attempts.Count == 1 ? "Test failure (403)" : null);
        });
        var guest = new TelegramAuth();
        try { await links.RecordView(guest, party.Uid); throw new Exception("Recorded anonymous view"); }
        catch (UnauthorizedAccessException) { }
        guest.UpdateLogin(new(987), new("outsider"));
        await links.RecordView(guest, party.Uid);
        var html = await client.GetStringAsync($"/{party.Uid}/WhoAmISecretSantaFor");
        var pretty = await client.GetStringAsync(party.MatchPath.ToUpperInvariant());
        foreach (var letter in new[] { html, pretty })
        {
            Assert(!letter.Contains("Privacy") && !letter.Contains("the time you first open"));
            Assert(!letter.Contains("Got a moment to yourself"));
            Assert(letter.Contains("img/sealed.svg") && Regex.IsMatch(letter, "<button[^>]* data-open") && !letter.Contains("match-status-list"));
            Assert(!letter.Contains("previous_guest"));
            CheckSealedLetter(letter);
        }
        var initial = await links.Preview(admin, party.Uid, false);
        Assert(initial.All(p => p.ViewedAt == null && p.AttemptedAt == null));
        var unpriced = MatchLinks.Message(initial.First(), false);
        Assert(unpriced.Budget == null && !unpriced.Caption.Contains("Gift budget"));
        Assert(await links.Send(admin, party.Uid, false, initial) == 0);
        var failed = (await links.Preview(admin, party.Uid, false)).Single(p => p.CanRetry);
        Assert(failed.Id == 123456 && failed.AttemptedAt != null && failed.Failure == "Test failure (403)");
        var eventUrl = $"/{party.Uid}/selected";
        var page = await client.GetStringAsync(eventUrl);
        CheckSealedLetter(page);
        Assert(page.Contains("Test failure (403)") && page.Contains("Retry for Guest") && page.Contains("Not sent"));
        await directory.SetDeactivated(admin, 123456, true);
        Assert(!(await client.GetStringAsync(eventUrl)).Contains("Retry for Guest"));
        Assert(await links.Send(admin, party.Uid, false, [failed]) == 0 && attempts.Count == 1);
        await directory.SetDeactivated(admin, 123456, false);
        guest.UpdateLogin(new(123456), new("PREVIOUS_GUEST"));
        await links.RecordView(guest, party.Uid);
        var viewed = (await links.Preview(admin, party.Uid, false)).Single(p => p.CanRetry);
        Assert(viewed.ViewedAt != null && viewed.Failure == failed.Failure);
        Assert(await links.Send(admin, party.Uid, false, [failed]) == 0 && attempts.Count == 1);
        var retries = await Task.WhenAll(links.Send(admin, party.Uid, false, [viewed]),
            links.Send(admin, party.Uid, false, [viewed]));
        Assert(retries.Sum() == 1 && attempts.SequenceEqual([123456L, 123456L]));
        await links.RecordView(guest, party.Uid);
        var saved = await services.GetRequiredService<MatchLinks>().Preview(admin, party.Uid, false);
        var retried = saved.Single(p => p.Id == 123456);
        Assert(retried.ViewedAt == viewed.ViewedAt && retried.AttemptedAt != null && retried.Failure == null
            && !retried.CanRetry && saved.Single(p => p.Login == "test_admin").ViewedAt == null);
        var refreshed = await client.GetStringAsync(eventUrl);
        Assert(refreshed.Contains("Match viewed") && refreshed.Contains(">Sent</span>") && !refreshed.Contains("Retry for Guest")
            && !refreshed.Contains("Test failure") && !refreshed.Contains("123456"));
        await links.RecordView(admin, party.Uid);
        Assert((await links.Preview(admin, party.Uid, false)).All(p => p.ViewedAt != null));
        Console.WriteLine("Persistent results, first views, stale selections, isolated retries and prerender checks passed.");
    }

    private static async Task CheckMatchLinks(IServiceProvider services, TelegramAuth admin,
        BotDirectory directory, SecretSantaEvent previous)
    {
        var messages = new List<(long Id, MatchPostcard Card)>();
        var links = new MatchLinks(services.GetRequiredService<IDbContextFactory<SqliteDbContext>>(),
            (id, text) => { messages.Add((id, text)); return Task.FromResult<string?>(null); });
        var ordinary = new TelegramAuth();
        ordinary.UpdateLogin(new(321), new("ordinary_owner"));
        try { await directory.GuestSuggestions(ordinary); throw new Exception("Guest directory disclosed"); }
        catch (UnauthorizedAccessException) { }
        try { await links.Preview(ordinary, previous.Uid, false); throw new Exception("Recipients disclosed"); }
        catch (UnauthorizedAccessException) { }
        var guests = await directory.GuestSuggestions(admin);
        Assert(guests.Single(p => p.Matches("@PREVIOUS_guest")).Recovered
            && guests.Single(p => p.Matches("Guest")).Name == "Guest" && guests.All(p => p.Login != "test_admin"));
        var persistence = services.GetRequiredService<Persistence>();
        var party = SecretSantaEvent.Create("Private draw",
            [new("Host", "test_admin"), new("Alice", "ACTIVE"), new("Paused", "paused"),
             new("Opted out", "unsubscribed"), new("Guest", "previous_guest"), new("Unknown", "missing")],
            new Metadata(JsonDocument.Parse("""{"maxPrice":{"Value":1000,"Currency":"UAH"}}""")));
        await persistence.SaveEvent(party);
        var contacts = await links.Preview(admin, party.Uid, false);
        Assert(contacts.Length == 6 && contacts.Count(p => p.Eligible) == 2 && messages.Count == 0);
        Assert(contacts.All(p => p.ViewedAt == null && p.AttemptedAt == null));
        var subscriber = contacts.Single(p => p.Eligible && !p.Recovered);
        var recovered = contacts.Single(p => p.Eligible && p.Recovered);
        var english = MatchLinks.Message(subscriber, false);
        Assert(subscriber.Language == "en" && english.Title.Contains("Secret Santa · Private draw")
            && english.Body.Contains("names have been drawn") && english.Organizer == "Organizer · @test_admin"
            && english.Budget == "up to 1,000 UAH" && english.Caption.Contains("Gift budget · <b>up to 1,000 UAH</b>")
            && english.Button.Contains("Who am I buying for?") && english.Closing!.Contains("between us"));
        Assert(await links.Send(admin, party.Uid, false, [subscriber with { MaxPrice = 200 }]) == 0 && messages.Count == 0);
        try { await persistence.SaveLanguage(ordinary, party, "uk"); throw new Exception("Non-owner saved language"); }
        catch (UnauthorizedAccessException) { }
        try { await persistence.SaveLanguage(admin, party, "other"); throw new Exception("Unsupported language"); }
        catch (ArgumentOutOfRangeException) { }
        await persistence.SaveLanguage(admin, party, "uk");
        Assert((await persistence.GetEventsFor("active")).Single(e => e.Uid == party.Uid).Metadata.Language == "uk");
        Assert(await links.Send(admin, party.Uid, false, [subscriber]) == 0 && messages.Count == 0);
        var ukrainian = (await links.Preview(admin, party.Uid, false)).Single(p => p.Id == 100);
        Assert(ukrainian.Language == "uk");
        var card = MatchLinks.Message(ukrainian, false);
        Assert(card.Title.Contains("Таємний Санта · Private draw") && card.Body.Contains("Жеребкування")
            && card.Button.Contains("Дізнатися, кому я дарую") && card.Organizer == "Організатор · @test_admin"
            && card.Budget?.Replace('\u00a0', ' ').Replace('\u202f', ' ') == "до 1 000 грн"
            && card.Caption.Contains("Бюджет подарунка") && card.Caption.Contains("Тільки нікому не розповідай"));
        var special = MatchLinks.Message(ukrainian with { EventName = "A <i> &\nB", MaxPrice = null }, false);
        Assert(special.Caption.Contains("A &lt;i&gt; &amp; B") && !special.Caption.Contains("Бюджет"));
        var oldCard = MatchLinks.Message(ukrainian, true);
        Assert(oldCard.Title.Contains("санях") && oldCard.Button.Contains("знову") && oldCard.Url == card.Url);
        Assert(await links.Send(admin, party.Uid, false, [ukrainian]) == 1 && messages.Single().Card == card);
        messages.Clear();
        await persistence.SaveLanguage(admin, party, "en");
        contacts = await links.Preview(admin, party.Uid, false);
        subscriber = contacts.Single(p => p.Eligible && !p.Recovered);
        Console.WriteLine("Per-event Ukrainian and English previews, delivery, permissions and stale language checks passed.");
        Assert(subscriber.Id == 100 && recovered.Id == 123456 && contacts.Count(p => p.Id is null) == 2);
        await directory.SetAvailability(100, "Bot blocked", DateTime.UtcNow);
        Assert((await links.Preview(admin, party.Uid, false)).Single(p => p.Id == 100)
            is { Unavailable: "Bot blocked", Eligible: false });
        Assert(await links.Send(admin, party.Uid, false, [subscriber]) == 0 && messages.Count == 0);
        await directory.SetAvailability(100, null, DateTime.UtcNow);
        Assert(await links.Send(admin, previous.Uid, false, [subscriber]) == 0);
        Assert(await links.Send(admin, party.Uid, false, [subscriber, subscriber]) == 1);
        var msg = messages.Single();
        Assert(msg.Id == 100 && msg.Card.Url == $"https://santa.sharovarskyi.com{party.MatchPath}"
            && msg.Card.Button.Contains("Who am I buying for?") && !msg.Card.Caption.Contains("https://")
            && party.TelegramUsers.All(p => !msg.Card.Caption.Contains(p.Name, StringComparison.OrdinalIgnoreCase)));
        await directory.Observe(100, "active", "Active", "/stop");
        Assert(await links.Send(admin, party.Uid, false, contacts) == 1 && messages.Last().Id == recovered.Id);
        await directory.SetDeactivated(admin, recovered.Id!.Value, true);
        Assert(await links.Send(admin, party.Uid, false, contacts) == 0);
        await directory.Observe(100, "active", "Active", "/start");
        await directory.Observe(201, "ACTIVE", "Conflicting", "/start");
        Assert(await links.Send(admin, party.Uid, false, contacts) == 0);
        await directory.Observe(201, "different", "Changed", "/start");
        await directory.Observe(202, "previous_guest", "New account", "/start");
        Assert((await links.Preview(admin, party.Uid, false)).Single(p => p.Login == "previous_guest").Id is null);
        await directory.Observe(202, "different_again", "Changed", "/start");
        await directory.Observe(recovered.Id.Value, "changed", "Changed", "/start");
        Assert((await links.Preview(admin, party.Uid, false)).Single(p => p.Login == "previous_guest").Id is null);
        party.SetArchived(true);
        await persistence.SaveArchived(party);
        Assert(await links.Send(admin, party.Uid, false, contacts) == 0 && messages.Count == 2);
        var archived = await links.Preview(admin, party.Uid, true);
        Assert(await links.Send(admin, party.Uid, true, archived) == 1 && messages.Last().Card.Body.Contains("Christmas past"));
        Console.WriteLine("Event recipients, simulated delivery, opt-outs, renames, conflicts and archive checks passed.");
    }

    static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    static void Assert(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Session check failed on line {line}");
    }
}
