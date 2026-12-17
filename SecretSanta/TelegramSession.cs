using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SecretSanta.Domain;
using SecretSanta.Domain.Data;

namespace SecretSanta;

public static class TelegramSession
{
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    public static void AddTelegramSession(this IServiceCollection services)
    {
        services.AddAntiforgery();
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "__Host-Santa";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromDays(30);
            options.SlidingExpiration = false;
        });
    }

    public static void MapTelegramSession(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/auth/telegram", async (HttpContext context, IAntiforgery csrf,
            BotWrapper bot, BotDirectory directory, JsonElement payload) =>
        {
            if (!await csrf.IsRequestValidAsync(context) || !bot.IsValidPayload(payload))
                return Results.Unauthorized();
            if (!payload.TryGetProperty("username", out var name) || name.ValueKind != JsonValueKind.String
                || name.GetString() is not { Length: > 0 } username)
                return Results.BadRequest();

            var id = payload.GetProperty("id").GetInt64();
            await directory.AuthorizeVerifiedLogin(id, username);
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, id.ToString()),
                new Claim(ClaimTypes.Name, username)
            }, Scheme);
            await context.SignInAsync(Scheme, new ClaimsPrincipal(identity),
                new AuthenticationProperties { IsPersistent = true });
            return Results.NoContent();
        });

        endpoints.MapPost("/auth/logout", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await csrf.IsRequestValidAsync(context)) return Results.Unauthorized();
            await context.SignOutAsync(Scheme);
            return Results.NoContent();
        });
    }
}
