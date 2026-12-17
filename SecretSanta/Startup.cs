using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using SecretSanta.Domain;
using SecretSanta.Domain.Data;
using SecretSanta.Domain.State;

namespace SecretSanta;

public class Startup
{
    private readonly IHostEnvironment _hostEnvironment;

    public Startup(IConfiguration configuration, IHostEnvironment hostEnvironment)
    {
        _hostEnvironment = hostEnvironment;
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    // For more information on how to configure your application, visit https://go.microsoft.com/fwlink/?LinkID=398940
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRazorPages();
        services.AddServerSideBlazor();
        services.AddTelegramSession();
        services.AddScoped<UserState>();
        services.AddScoped(provider => provider.GetRequiredService<UserState>().Auth);
        services.AddScoped(provider => provider.GetRequiredService<UserState>().SantaEvents);
        services.AddSingleton<Persistence>();
        services.AddSingleton<LiveUpdates>();
        services.AddSingleton<BotDirectory>();
        services.AddSingleton(p => new MatchLinks(p.GetRequiredService<IDbContextFactory<SqliteDbContext>>(),
            p.GetRequiredService<BotWrapper>().SendLink, p.GetRequiredService<LiveUpdates>()));
        services.AddLocalization(opt =>
        {
            opt.ResourcesPath = "Resources";
        });
        services.AddSingleton<IStringLocalizer>(opt =>
            opt.GetRequiredService<IStringLocalizerFactory>().Create("SecretSanta", "SecretSanta"));
        var botKey = Configuration.GetValue<string>("DOTNET_BOT_KEY") ??
                     throw new Exception("Expected bot key to be present");
        services.AddSingleton(p => new BotWrapper(botKey, p.GetRequiredService<BotDirectory>(),
            p.GetRequiredService<Persistence>(), p.GetRequiredService<ILogger<BotWrapper>>(),
            p.GetRequiredService<IWebHostEnvironment>().WebRootPath ?? "wwwroot"));

        services.AddHttpsRedirection(opt => { opt.RedirectStatusCode = 301; });

        var rootFolder =
            _hostEnvironment.IsDevelopment()
                ? Path.GetTempPath()
                : Configuration.GetValue<string>("DOTNET_SQLITE_DB_PATH");
        var subDirectory = "SecretSanta";
        var fileName = "secretSanta.db";
        var fullPath = Path.Combine(rootFolder, subDirectory, fileName);
        Directory.CreateDirectory(Path.Combine(rootFolder, subDirectory));
        if (!_hostEnvironment.IsDevelopment())
        {
            services.AddDataProtection().SetApplicationName("SecretSanta")
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(rootFolder, subDirectory, "keys")));
        }
        services.AddDbContextFactory<SqliteDbContext>(opt => opt.UseSqlite($"Data Source={fullPath};"));
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }
        else
        {
            app.UseExceptionHandler("/Error");
            // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
            app.UseHsts();
        }
        
        var localizeOptions = new RequestLocalizationOptions()
            .SetDefaultCulture("en")
            .AddSupportedCultures("en", "uk")
            .AddSupportedUICultures("en", "uk");
        // Explicit URL and account choices take priority over the invitation and browser.
        localizeOptions.RequestCultureProviders =
        [
            new QueryStringRequestCultureProvider(),
            new CookieRequestCultureProvider(),
            new EventCultureProvider(),
            new AcceptLanguageHeaderRequestCultureProvider()
        ];

        app.UseRequestLocalization(localizeOptions);

        app.UseHttpsRedirection();
        app.UseStaticFiles();

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet("localization", (string culture, string redirectUri, HttpContext httpContext) =>
            {
                httpContext.Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(
                        new RequestCulture(culture, culture)));
                
                return Results.LocalRedirect(redirectUri);
            });
            
            endpoints.MapTelegramSession();
            endpoints.MapBlazorHub(options => options.CloseOnAuthenticationExpiration = true);
            endpoints.MapFallbackToPage("/_Host");
        });
    }
}
