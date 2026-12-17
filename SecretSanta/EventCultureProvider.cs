using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using SecretSanta.Domain;
using SecretSanta.Domain.Data;

namespace SecretSanta;

// An invitation can set the page language before sign-in. It never sets a site preference.
public sealed class EventCultureProvider : RequestCultureProvider
{
    public static string? EventKey(string path)
    {
        var parts = path.Trim('/').Split('/');
        if (parts.Length != 2) return null;
        string key;
        if (parts[0].Equals("e", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("s", StringComparison.OrdinalIgnoreCase))
            key = parts[1];
        else if (parts[1].Equals("selected", StringComparison.OrdinalIgnoreCase) ||
                 parts[1].Equals("WhoAmISecretSantaFor", StringComparison.OrdinalIgnoreCase))
            key = parts[0];
        else return null;

        return key.Length is > 0 and <= 64 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? key : null;
    }

    public override async Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method) ||
            EventKey(context.Request.Path.Value ?? "") is not { } key) return null;

        var factory = context.RequestServices.GetRequiredService<IDbContextFactory<SqliteDbContext>>();
        await using var db = await factory.CreateDbContextAsync(context.RequestAborted);
        var uid = key.ToLowerInvariant();
        using var metadata = await db.Events.Where(e => e.ShareSlug == key || e.Uid == uid)
            .Select(e => e.Metadata).FirstOrDefaultAsync(context.RequestAborted);
        return metadata != null && new Metadata(metadata).Language == "uk" ? new ProviderCultureResult("uk") : null;
    }
}
