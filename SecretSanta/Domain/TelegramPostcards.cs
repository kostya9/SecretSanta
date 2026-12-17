using System.Net;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace SecretSanta.Domain;

public record MatchPostcard(string Title, string Body, string Button, string Url)
{
    public const string Image = "img/santa-letter.png";
    public string Caption => $"<b>{WebUtility.HtmlEncode(Title)}</b>\n\n{WebUtility.HtmlEncode(Body)}";
}

public sealed class TelegramPostcards(ITelegramBotClient bot, string webRoot)
{
    private string? fileId;

    public async Task Send(long id, MatchPostcard card)
    {
        // Upload the art once per deployment. Subsequent recipients reuse Telegram's photo.
        var cached = fileId;
        await using var stream = cached == null ? System.IO.File.OpenRead(Path.Combine(webRoot, MatchPostcard.Image)) : null;
        InputFile photo = cached != null ? InputFile.FromFileId(cached) : InputFile.FromStream(stream!, "santa-letter.png");
        var button = InlineKeyboardButton.WithUrl(card.Button, card.Url);
        var result = await bot.SendPhotoAsync(new ChatId(id), photo, caption: card.Caption,
            parseMode: ParseMode.Html, replyMarkup: new InlineKeyboardMarkup(button));
        fileId = result.Photo?.LastOrDefault()?.FileId ?? cached;
    }
}
