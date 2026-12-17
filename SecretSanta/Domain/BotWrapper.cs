using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace SecretSanta.Domain;

public class BotWrapper : IDisposable
{
    public const string InviteUrl = "https://t.me/botinvite/secret_santa_presents_bot";

    private TelegramBotClient _bot;
    private readonly CancellationTokenSource _stopCts;
    private readonly string _botKey;
    private readonly BotDirectory _directory;
    private readonly Persistence _persistence;
    private readonly ILogger<BotWrapper> _log;
    private readonly TelegramPostcards _postcards;

    public BotWrapper(string botKey, BotDirectory directory, Persistence persistence, ILogger<BotWrapper> log,
        string webRoot = "wwwroot")
    {
        _directory = directory;
        _botKey = botKey;
        _persistence = persistence;
        _log = log;
        _bot = new TelegramBotClient(botKey);
        _postcards = new TelegramPostcards(_bot, webRoot);
        _stopCts = new CancellationTokenSource();
    }

    public void StartReceivingMessages()
    {
        var updateReceiver = new QueuedUpdateReceiver(_bot, new ReceiverOptions
        {
            AllowedUpdates = new[] { UpdateType.Message, UpdateType.MyChatMember }
        });

        Task.Run(async () =>
        {
            await foreach (var message in updateReceiver.WithCancellation(_stopCts.Token))
            {
                try { await HandleUpdate(message); }
                catch (Exception ex) { _log.LogError("Bot update failed: {Type}", ex.GetType().Name); }
            }
        }, _stopCts.Token);
        _ = CheckChats(_stopCts.Token);
    }

    private async Task CheckChats(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    var ids = await _directory.DueForCheck(DateTime.UtcNow.AddDays(-1), token);
                    var botId = _bot.BotId ?? (await _bot.GetMeAsync(token)).Id;
                    foreach (var id in ids)
                    {
                        await Task.Delay(350, token);
                        var started = DateTime.UtcNow;
                        try
                        {
                            // Ask only about the bot's membership. Never send a test message.
                            var member = await _bot.GetChatMemberAsync(id, botId, token);
                            await RecordMembership(id, member.Status, started);
                        }
                        catch (ApiRequestException ex) when (UnavailableReason(ex) != null)
                        {
                            await _directory.SetAvailability(id, UnavailableReason(ex), started);
                        }
                        catch (ApiRequestException ex) when (ex.ErrorCode == 400)
                        {
                            _log.LogWarning("Telegram returned an inconclusive chat check (400)");
                        }
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Rate limits or outages leave previous states intact. Retry on the next tick.
                    _log.LogWarning("Telegram chat checks paused until next run ({Type})", ex.GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private Task RecordMembership(long id, ChatMemberStatus status, DateTime checkedAt) => status switch
    {
        ChatMemberStatus.Kicked => _directory.SetAvailability(id, "Bot blocked", checkedAt),
        ChatMemberStatus.Left => _directory.SetAvailability(id, "Chat unavailable", checkedAt),
        ChatMemberStatus.Member => _directory.SetAvailability(id, null, checkedAt),
        _ => Task.CompletedTask
    };

    private static string? UnavailableReason(ApiRequestException ex)
    {
        if (ex.ErrorCode is not (400 or 403)) return null;
        if (ex.Message.Contains("deactivated", StringComparison.OrdinalIgnoreCase)) return "Account deactivated";
        if (ex.Message.Contains("blocked by", StringComparison.OrdinalIgnoreCase)) return "Bot blocked";
        return ex.ErrorCode == 403 || ex.Message.Contains("chat not found", StringComparison.OrdinalIgnoreCase)
            ? "Chat unavailable" : null;
    }

    public async Task HandleUpdate(Update update)
    {
        if (update.MyChatMember is { Chat.Type: ChatType.Private } change)
        {
            await RecordMembership(change.Chat.Id, change.NewChatMember.Status, DateTime.UtcNow);
            return;
        }
        var message = update.Message;

        if (message?.Chat is not { Type: ChatType.Private, Id: > 0 } chat) return;
        if (message.WriteAccessAllowed != null)
        {
            // Telegram puts the owner in write_access_allowed.inviter. Only the
            // private chat identifies the account the bot can now message.
            var peer = message.From is { IsBot: false } from && from.Id == chat.Id ? from : null;
            await _directory.Observe(chat.Id, chat.Username ?? peer?.Username,
                chat.FirstName ?? peer?.FirstName ?? "Telegram user", null, message.Date);
            return;
        }
        if (message.From is not { IsBot: false } sender || sender.Id != chat.Id) return;
        var command = message.Text?.Split(' ')[0];
        await _directory.Observe(sender.Id, sender.Username, sender.FirstName, command);
        if (command is "/start" or "/stop")
        {
            await Send(sender.Id, command == "/stop" ? "Announcements disabled. Use /start to resume."
                : "Use /whoamisantafor to reveal your match. Use /stop to disable announcements.");
        }

        if (command == "/whoamisantafor")
        {
            var events = await _persistence.GetEventsFor(sender.Username);

            var sb = new StringBuilder();

            foreach (var santaEvent in events.Where(e => !e.Archived))
            {
                var opponent = santaEvent.GetOpponentFor(message.From.Username);

                if (opponent is null)
                {
                    _log.LogWarning("opponent is null for @{update}", update);
                    return;
                }

                sb.AppendLine(santaEvent.Metadata.Language == "uk"
                    ? $"🎁 «{santaEvent.Name}» — твій подарунок отримає {opponent.Name} (@{opponent.TelegramLogin})."
                    : $"🎁 For event '{santaEvent.Name}', buy a present for {opponent.Name} (@{opponent.TelegramLogin})!");
            }

            var archived = events.Where(e => e.Archived).ToArray();
            if (archived.Length > 0)
            {
                sb.AppendLine();
                foreach (var archivedEvent in archived)
                {
                    var opponent = archivedEvent.GetOpponentFor(message.From.Username);

                    if (opponent is null)
                    {
                        _log.LogWarning("opponent is null for @{update}", update);
                        return;
                    }

                    sb.AppendLine(archivedEvent.Metadata.Language == "uk"
                        ? $"📜 Архів · «{archivedEvent.Name}» — твій подарунок був для {opponent.Name} (@{opponent.TelegramLogin})."
                        : $"📜 Archived · For event '{archivedEvent.Name}', you bought a present for {opponent.Name} (@{opponent.TelegramLogin})!");
                }
            }

            if (events.Length == 0)
            {
                sb.AppendLine("Sorry, I do not know any events for you.");
            }

            await Send(sender.Id, sb.ToString());
        }
    }

    internal Task<string?> SendLink(long id, MatchPostcard card) =>
        TrySend(id, () => _postcards.Send(id, card));

    private Task<string?> Send(long id, string text) =>
        TrySend(id, () => _bot.SendTextMessageAsync(new ChatId(id), text));

    private async Task<string?> TrySend(long id, Func<Task> send)
    {
        var started = DateTime.UtcNow;
        string? error = null;
        try { await send(); }
        catch (IOException) { error = "Couldn’t load the postcard image."; }
        catch (ApiRequestException ex)
        {
            if (UnavailableReason(ex) is { } reason)
                await _directory.SetAvailability(id, reason, started);
            // Store only a safe explanation. Raw exceptions may contain the request URL.
            error = ex.ErrorCode switch
            {
                400 => "Telegram rejected the request or couldn’t find the chat (400).",
                403 => "The bot can’t message this account (403).",
                429 => "Telegram rate limit reached. Try again later (429).",
                _ => $"Telegram error {ex.ErrorCode}."
            };
        }
        catch (Exception) { error = "No confirmation from Telegram. A retry could send a duplicate."; }
        await _directory.Delivery(id, error);
        return error;
    }

    public async Task<int> Announce(TelegramAuth auth, Recipient[] preview, string text)
    {
        if (!auth.IsAdmin) throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 3500) throw new ArgumentException(nameof(text));
        int sent = 0;
        foreach (var recipient in preview.DistinctBy(p => p.Id))
        {
            if (!auth.IsAdmin) break;
            // Someone may have opted out or been deactivated since the preview.
            if (!await _directory.CanAnnounce(auth, recipient.Id, recipient.Recovered)) continue;
            if (await Send(recipient.Id, text) is null) sent++;
            await Task.Delay(100);
        }
        return sent;
    }

    public bool IsValidPayload(JsonElement receivedTelegramInfo)
    {
        if (receivedTelegramInfo.ValueKind != JsonValueKind.Object ||
            !receivedTelegramInfo.TryGetProperty("hash", out var hash) || hash.ValueKind != JsonValueKind.String ||
            !receivedTelegramInfo.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt64(out var userId) || userId <= 0) return false;
        List<string> fields = new();

        foreach (var prop in receivedTelegramInfo.EnumerateObject())
        {
            if (prop.Name != "hash")
            {
                fields.Add($"{prop.Name}={prop.Value}");
            }
        }

        if (!receivedTelegramInfo.TryGetProperty("auth_date", out var timestamp) || timestamp.ValueKind != JsonValueKind.Number
            || !timestamp.TryGetInt64(out var issued)
            || issued < DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300
            || issued > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30) return false;
        fields.Sort(StringComparer.Ordinal);

        var hashedKey = SHA256.HashData(Encoding.UTF8.GetBytes(_botKey));
        using var hashAlgorithm = new HMACSHA256(hashedKey);

        var joinedData = string.Join("\n", fields);
        var dataBytes = Encoding.UTF8.GetBytes(joinedData);
        var hashedFields = hashAlgorithm.ComputeHash(dataBytes);
        var hexData = BitConverter.ToString(hashedFields).Replace("-", string.Empty).ToLower();

        var receivedHash = hash.GetString();

        return receivedHash != null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(receivedHash), Encoding.UTF8.GetBytes(hexData));
    }

    public void Dispose()
    {
        if (!_stopCts.IsCancellationRequested)
        {
            _stopCts.Cancel();
        }
    }
}
