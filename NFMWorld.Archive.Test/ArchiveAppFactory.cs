using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Archive.Test;

/// <summary>
/// Boots the real app against a throwaway SQLite file, so migrations, cookies and the
/// endpoint pipeline are exercised as deployed rather than mocked out.
/// </summary>
public class ArchiveAppFactory : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nfmw-archive-test", Guid.NewGuid().ToString("N"));

    public FakeSiteverifyHandler Siteverify { get; } = new();

    /// <summary>
    /// Root the browser build is deployed at. Empty (the default) hides the preview links, so a
    /// test that expects one sets it before the first request.
    /// </summary>
    public string GamePreviewUrl { get; set; } = "";
    public bool IndexStockAssets { get; set; }
    public bool EncryptAssets { get; set; }

    /// <summary>Bake the navigation of uploaded stages in the background. Off, so other tests start no extra processes.</summary>
    public bool BakeNavigation { get; set; }

    /// <summary>Set to make this Archive verify its clients.</summary>
    public IServerAnticheat? Guard { get; set; }
    public TimeProvider? Clock { get; set; }

    /// <summary>When set, uploads announce to this webhook through <see cref="DiscordWebhookHandler"/>.</summary>
    public string DiscordWebhookUrl { get; set; } = "";
    public HttpMessageHandler? DiscordWebhookHandler { get; set; }
    public string DiscordTimeTrialWebhookUrl { get; set; } = "";

    /// <summary>
    /// The real validator executable, so upload tests exercise the process boundary instead of a
    /// mocked success. Located from the environment first, then from the sibling project's output.
    /// </summary>
    public static string? ValidatorPath { get; } = FindValidator();

    private static string Configuration =>
#if DEBUG
        "Debug";
#else
    "Release";
#endif

    private static string? FindValidator()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("NFMW_VALIDATOR_PATH");

        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
            return fromEnvironment;

        var executable = OperatingSystem.IsWindows()
            ? "NFMWorld.Archive.Validator.exe"
            : "NFMWorld.Archive.Validator";

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "NFMWorld.Archive.Validator",
                "bin",
                Configuration,
                "net11.0",
                executable
            );

            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public static string Challenge(string action) => action + ":" + Guid.NewGuid().ToString("N");

    public async Task EnableCommentsAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        await db.Settings.Where(setting => setting.Id == ArchiveSettings.SingletonId)
            .ExecuteUpdateAsync(update => update.SetProperty(setting => setting.CommentsEnabled, true));
    }

    public static Dictionary<string, string> Registration(string username, string password = "password123") => new()
    {
        ["Username"] = username,
        ["Password"] = password,
        ["cf-turnstile-response"] = Challenge("register")
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_root);

        // Without this the host searches upward for a content root and finds the test project,
        // so appsettings.json never loads and every test shares one real archive.db.
        builder.UseContentRoot(AppContext.BaseDirectory);
        builder.UseEnvironment("Production");

        // UseSetting (not just ConfigureAppConfiguration) because the app binds ArchiveOptions at
        // build time, before a later configuration source would be layered on.
        builder.UseSetting("Archive:Database", $"Data Source={Path.Combine(_root, "test.db")}");
        builder.UseSetting("Archive:StorageRoot", Path.Combine(_root, "storage"));
        builder.UseSetting("Archive:GamePreviewUrl", GamePreviewUrl);
        builder.UseSetting("Archive:IndexStockAssets", IndexStockAssets.ToString());
        builder.UseSetting("Archive:EncryptAssets", EncryptAssets.ToString());
        if (!BakeNavigation)
            builder.UseSetting("Archive:NavigationWorkers", "0");
        builder.UseSetting("Archive:DiscordWebhookUrl", DiscordWebhookUrl);
        builder.UseSetting("Archive:DiscordTimeTrialWebhookUrl", DiscordTimeTrialWebhookUrl);
        builder.UseSetting("Archive:PublicSiteUrl", "https://archive.test");

        if (ValidatorPath is { } validator)
        {
            builder.UseSetting("Archive:ValidatorPath", validator);
            builder.UseSetting("Archive:ValidatorWorkingDirectory", Path.GetDirectoryName(validator));
        }

        builder.UseSetting("TURNSTILE_SECRET", "test-secret");
        builder.UseSetting("TURNSTILE_HOSTNAMES", "archive.example");
        builder.ConfigureServices(services =>
            {
                services.AddHttpClient<TurnstileVerifier>().ConfigurePrimaryHttpMessageHandler(() => Siteverify);

                if (Guard is { } guard)
                    services.AddSingleton(guard);
                if (Clock is { } clock)
                    services.AddSingleton(clock);

                if (DiscordWebhookHandler is { } handler)
                {
                    services.AddHttpClient(AssetAnnouncements.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => handler);
                }
            }
        );

        builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Archive:Database"] = $"Data Source={Path.Combine(_root, "test.db")}",
                        ["Archive:StorageRoot"] = Path.Combine(_root, "storage"),
                        ["Archive:ReadOnly"] = "false"
                    }
                );
            }
        );
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
