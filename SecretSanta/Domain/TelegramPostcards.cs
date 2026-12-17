using System.Net;
using System.Text;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace SecretSanta.Domain;

public record MatchPostcard(string Title, string Body, string Button, string Url,
    string? Organizer = null, string? BudgetLabel = null, string? Budget = null, string? Closing = null)
{
    public const string Image = "img/santa-letter.png";
    public string Caption
    {
        get
        {
            var text = new StringBuilder($"<b>{WebUtility.HtmlEncode(Title)}</b>\n\n{WebUtility.HtmlEncode(Body)}");
            if (Organizer != null) text.Append("\n\n").Append(WebUtility.HtmlEncode(Organizer));
            if (Budget != null)
                text.Append(Organizer == null ? "\n\n" : "\n").Append(WebUtility.HtmlEncode(BudgetLabel))
                    .Append(" · <b>").Append(WebUtility.HtmlEncode(Budget)).Append("</b>");
            if (Closing != null) text.Append("\n\n").Append(WebUtility.HtmlEncode(Closing));
            return text.ToString();
        }
    }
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
