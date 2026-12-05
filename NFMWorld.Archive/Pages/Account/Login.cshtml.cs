using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorldLibrary.Accounts;

namespace NFMWorld.Archive.Pages.Account;

public sealed class LoginModel(
    ArchiveDbContext db,
    SessionService sessions,
    ArchiveOptions options,
    LoginThrottle throttle,
    RegistrationLimiter limiter,
    HumanVerifier human
)
    : ArchivePageModel(db)
{
    [BindProperty] public string? Username { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? RegisterPassword { get; set; }
    [BindProperty] public string? ReturnUrl { get; set; }

    /// <summary>Hash of the secret a game client waits on; set only for a Discord sign-in started from the game.</summary>
    [BindProperty]
    public string? Device { get; set; }

    [BindProperty(Name = "cf-turnstile-response")]
    public string? TurnstileResponse { get; set; }
    [BindProperty(Name = "altcha")] public string? AltchaResponse { get; set; }

    public string? Error { get; private set; }
    public string Flow { get; private set; } = "signin";

    public IActionResult OnGet(string? returnUrl, string? flow, string? device)
    {
        Flow = flow is "register" or "discord" ? flow : "signin";
        ReturnUrl = returnUrl;

        if (DeviceLogin.IsHash(device))
        {
            Device = device;
            Flow = "discord";
        }

        return Page();
    }

    public async Task<IActionResult> OnPostSignInAsync()
    {
        var normalized = Username is null ? "" : UsernamePolicy.Normalize(Username);
        var ipKey = "ip:" + (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        var nameKey = "name:" + normalized;

        // The same limiter the JSON endpoint uses, so the form cannot bypass it.

        if (throttle.IsBlocked(ipKey, out _) || throttle.IsBlocked(nameKey, out _))
        {
            Error = "Too many attempts. Try again in a few minutes.";

            return Page();
        }

        if (!await VerifyTurnstileAsync("signin"))
            return Page();

        var user = await Db.Users.FirstOrDefaultAsync(u => u.UsernameNormalized == normalized);
        var hash = user?.PasswordHash ?? PasswordHasher.DummyHash;
        var valid = user is not null && PasswordHasher.Verify(Password ?? "", hash);

        if (!valid)
        {
            throttle.RecordFailure(ipKey);
            throttle.RecordFailure(nameKey);
            AuthEndpoints.Audit(Db, user?.Id, "web_login_failed", null, HttpContext);
            await Db.SaveChangesAsync();
            Error = "Wrong username or password.";

            return Page();
        }

        var token = await sessions.CreateAsync(
            user!,
            Request.Headers.UserAgent.ToString(),
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            HttpContext.RequestAborted
        );
        AuthEndpoints.Audit(Db, user!.Id, "web_login", null, HttpContext);
        await Db.SaveChangesAsync();
        AuthEndpoints.SetSessionCookie(HttpContext, token, options);

        return Redirect(SafeReturnUrl(ReturnUrl));
    }

    public async Task<IActionResult> OnPostRegisterAsync()
    {
        Flow = "register";

        if (options.ReadOnly)
        {
            Error = "This archive is not accepting new accounts.";

            return Page();
        }

        if (!await VerifyTurnstileAsync("register"))
            return Page();

        if (!UsernamePolicy.TryValidate(Username, out var nameError))
        {
            Error = nameError;

            return Page();
        }

        if (!PasswordPolicy.TryValidate(RegisterPassword, out var passwordError))
        {
            Error = passwordError;

            return Page();
        }

        var normalized = UsernamePolicy.Normalize(Username!);

        if (await Db.Users.AnyAsync(u => u.UsernameNormalized == normalized))
        {
            Error = "That username is taken.";

            return Page();
        }

        using var creation = await limiter.AcquireAsync(HttpContext);

        if (creation is null)
            return StatusCode(StatusCodes.Status429TooManyRequests);


        var user = new User
        {
            Username = Username!,
            UsernameNormalized = normalized,
            PasswordHash = PasswordHasher.Hash(RegisterPassword!)
        };
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        creation.Commit();

        var token = await sessions.CreateAsync(
            user,
            Request.Headers.UserAgent.ToString(),
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            HttpContext.RequestAborted
        );
        AuthEndpoints.Audit(Db, user.Id, "web_register", null, HttpContext);
        await Db.SaveChangesAsync();
        AuthEndpoints.SetSessionCookie(HttpContext, token, options);

        return Redirect("/");
    }

    private async Task<bool> VerifyTurnstileAsync(string action)
    {
        var challenge = await human.VerifyAsync(
            TurnstileResponse,
            AltchaResponse,
            action,
            HttpContext.RequestAborted,
            HttpContext.Connection.RemoteIpAddress?.ToString()
        );

        if (challenge.Accepted)
            return true;
        Error = challenge.Message;

        return false;
    }

    /// <summary>Only same-site paths: an open redirect here would send a freshly signed-in user anywhere.</summary>
    private string SafeReturnUrl(string? url)
        => !string.IsNullOrEmpty(url) && Url.IsLocalUrl(url) ? url : "/";
}
