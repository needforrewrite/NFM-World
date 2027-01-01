using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Archive.Endpoints;

/// <summary>
/// Discord OAuth2 with PKCE.
///
/// The account is keyed on Discord's immutable user id, never on the email claim: Discord lets a
/// user change their email, and an email can be reassigned by whoever controls the address. The
/// <c>state</c> parameter is single-use and stored hashed, so a leaked database cannot be used to
/// complete someone's pending login.
/// </summary>
public static class DiscordEndpoints
{
    private const string AuthorizeUrl = "https://discord.com/oauth2/authorize";
    private const string TokenUrl = "https://discord.com/api/oauth2/token";
    private const string UserUrl = "https://discord.com/api/users/@me";

    private sealed record DiscordTokenResponse(
        [property: System.Text.Json.Serialization.JsonPropertyName("access_token")]
        string? AccessToken,
        [property: System.Text.Json.Serialization.JsonPropertyName("token_type")]
        string? TokenType
    );

    private sealed record DiscordUser(string? Id, string? Username);

    public static void MapDiscordEndpoints(this WebApplication app)
    {
        app.MapGet(
            "/auth/discord/client-id",
            (ArchiveOptions options) => string.IsNullOrEmpty(options.DiscordClientId)
                ? Results.NotFound()
                : Results.Ok(new { clientId = options.DiscordClientId })
        ).RequireCors(CorsPolicies.CrossOrigin);
        app.MapGet("/auth/discord/start", () => Results.Redirect("/account/login?flow=discord"));
        app.MapPost(
            "/auth/discord/start",
            async (
                ArchiveOptions options, ArchiveDbContext db, HumanVerifier human, LoginThrottle throttle,
                Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, HttpContext http, CancellationToken ct
            ) =>
            {
                if (string.IsNullOrEmpty(options.DiscordClientId) || string.IsNullOrEmpty(options.DiscordRedirectUri))
                    return Results.NotFound();

                try
                {
                    await antiforgery.ValidateRequestAsync(http);
                }
                catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException)
                {
                    return Results.BadRequest();
                }

                var ipKey = "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown");

                if (throttle.IsBlocked(ipKey, out _))
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                var form = await http.Request.ReadFormAsync(ct);
                var device = form["device"].ToString();

                if (device.Length > 0 && !DeviceLogin.IsHash(device))
                    return Results.BadRequest(new { error = "Invalid game sign-in request." });

                var verification = await human.VerifyAsync(
                    form["cf-turnstile-response"],
                    form["altcha"],
                    "discord",
                    ct,
                    http.Connection.RemoteIpAddress?.ToString()
                );

                if (!verification.Accepted)
                    return Results.BadRequest(new { error = verification.Message });
                throttle.RecordFailure(ipKey);

                // The prefix excludes pending flows created before challenge enforcement.
                var state = "turnstile." + Tokens.Create();
                var verifier = Tokens.Create();
                var challenge = Tokens.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));

                db.OauthPending.Add(
                    new OauthPending
                    {
                        StateHash = Tokens.Hash(state),
                        CodeVerifier = verifier,
                        DeviceHash = device.Length > 0 ? device : null,
                        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10)
                    }
                );
                await db.SaveChangesAsync(ct);

                // Bind the state to this browser. Without it anyone could start a login as
                // themselves and send the callback URL to a victim, silently signing them into the
                // attacker's account (login CSRF).
                http.Response.Cookies.Append(
                    "nfmw_oauth_state",
                    state,
                    new CookieOptions
                    {
                        HttpOnly = true,
                        Secure = http.Request.IsHttps,
                        SameSite = SameSiteMode.Lax,
                        Expires = DateTimeOffset.UtcNow.AddMinutes(10)
                    }
                );

                var url = $"{AuthorizeUrl}?client_id={Uri.EscapeDataString(options.DiscordClientId)}"
                          + $"&redirect_uri={Uri.EscapeDataString(options.DiscordRedirectUri)}"
                          + "&response_type=code&scope=identify"
                          + $"&state={Uri.EscapeDataString(state)}"
                          + $"&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";

                return Results.Redirect(url);
            }
        );

        // Link flow: same PKCE machinery, but the state marks an attach-to-this-session intent
        // and the caller must already be signed in.
        app.MapPost(
            "/auth/discord/link/start",
            async (
                ArchiveOptions options, ArchiveDbContext db,
                Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, HttpContext http, CancellationToken ct
            ) =>
            {
                if (string.IsNullOrEmpty(options.DiscordClientId) || string.IsNullOrEmpty(options.DiscordRedirectUri))
                    return Results.NotFound();

                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                try
                {
                    await antiforgery.ValidateRequestAsync(http);
                }
                catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException)
                {
                    return Results.BadRequest();
                }

                var state = "link." + Tokens.Create();
                var verifier = Tokens.Create();
                var challenge = Tokens.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));

                db.OauthPending.Add(
                    new OauthPending
                    {
                        StateHash = Tokens.Hash(state),
                        CodeVerifier = verifier,
                        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10)
                    }
                );
                await db.SaveChangesAsync(ct);

                http.Response.Cookies.Append(
                    "nfmw_oauth_state",
                    state,
                    new CookieOptions
                    {
                        HttpOnly = true,
                        Secure = http.Request.IsHttps,
                        SameSite = SameSiteMode.Lax,
                        Expires = DateTimeOffset.UtcNow.AddMinutes(10)
                    }
                );

                var url = $"{AuthorizeUrl}?client_id={Uri.EscapeDataString(options.DiscordClientId)}"
                          + $"&redirect_uri={Uri.EscapeDataString(options.DiscordRedirectUri)}"
                          + "&response_type=code&scope=identify"
                          + $"&state={Uri.EscapeDataString(state)}"
                          + $"&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";

                return Results.Redirect(url);
            }
        );

        app.MapGet(
            "/auth/discord/callback",
            async (
                string? code, string? state, ArchiveOptions options, ArchiveDbContext db,
                SessionService sessions, IHttpClientFactory clients, RegistrationLimiter limiter, HttpContext http, CancellationToken ct
            ) =>
            {
                var isLink = state.StartsWith("link.", StringComparison.Ordinal);

                if (string.IsNullOrEmpty(code)
                    || string.IsNullOrEmpty(state)
                    || (!state.StartsWith("turnstile.", StringComparison.Ordinal) && !isLink))
                    return Results.BadRequest(new { error = "Missing code or state." });

                // The state must be the one this browser started with, not merely a live one: a
                // state handed to a victim would otherwise sign them into the attacker's account.

                if (http.Request.Cookies["nfmw_oauth_state"] is not { Length: > 0 } browserState
                    || !CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.UTF8.GetBytes(browserState),
                        System.Text.Encoding.UTF8.GetBytes(state)
                    ))
                    return Results.BadRequest(new { error = "This login attempt was started in a different browser." });

                http.Response.Cookies.Delete("nfmw_oauth_state");

                var stateHash = Tokens.Hash(state);
                var pending = await db.OauthPending.FirstOrDefaultAsync(p => p.StateHash == stateHash, ct);

                if (pending is null)
                    return Results.BadRequest(new { error = "Unknown or already-used login attempt." });

                // Consume it whether or not the exchange succeeds: a state is valid for exactly one attempt.
                db.OauthPending.Remove(pending);
                await db.SaveChangesAsync(ct);

                if (pending.ExpiresAt <= DateTimeOffset.UtcNow)
                    return Results.BadRequest(new { error = "Login attempt expired." });

                var client = clients.CreateClient("discord");
                using var tokenResponse = await client.PostAsync(
                    TokenUrl,
                    new FormUrlEncodedContent(
                        new Dictionary<string, string>
                        {
                            ["client_id"] = options.DiscordClientId,
                            ["client_secret"] = options.DiscordClientSecret,
                            ["grant_type"] = "authorization_code",
                            ["code"] = code,
                            ["redirect_uri"] = options.DiscordRedirectUri,
                            ["code_verifier"] = pending.CodeVerifier
                        }
                    ),
                    ct
                );

                if (!tokenResponse.IsSuccessStatusCode)
                    return Results.BadRequest(new { error = "Discord rejected the authorization code." });

                var token = await tokenResponse.Content.ReadFromJsonAsync<DiscordTokenResponse>(ct);

                if (string.IsNullOrEmpty(token?.AccessToken))
                    return Results.BadRequest(new { error = "Discord returned no access token." });

                using var userRequest = new HttpRequestMessage(HttpMethod.Get, UserUrl);
                userRequest.Headers.Authorization = new("Bearer", token.AccessToken);
                using var userResponse = await client.SendAsync(userRequest, ct);

                if (!userResponse.IsSuccessStatusCode)
                    return Results.BadRequest(new { error = "Could not read the Discord profile." });

                var discordUser = await userResponse.Content.ReadFromJsonAsync<DiscordUser>(ct);

                if (string.IsNullOrEmpty(discordUser?.Id))
                    return Results.BadRequest(new { error = "Discord returned no user id." });

                if (isLink)
                {
                    // Attach to the signed-in session, never a sign-in. The caller must still be
                    // signed in: the state cookie proves this browser started the flow, not that
                    // the account is the same one that is signed in now.
                    var linkUser = await http.GetUserAsync(db, ct);

                    if (linkUser is null)
                        return Results.BadRequest(new { error = "Sign in before linking Discord." });

                    var existing = await db.ExternalLogins
                        .AnyAsync(l => l.Provider == "discord" && l.ProviderUserId == discordUser.Id, ct);

                    if (existing)
                        return Results.BadRequest(new { error = "That Discord account is already linked." });

                    db.ExternalLogins.Add(
                        new ExternalLogin
                        {
                            UserId = linkUser.Id,
                            Provider = "discord",
                            ProviderUserId = discordUser.Id
                        }
                    );
                    await db.SaveChangesAsync(ct);
                    AuthEndpoints.Audit(db, linkUser.Id, "link_discord", null, http);

                    return Results.Redirect("/account/security");
                }

                var login = await db.ExternalLogins
                    .Include(l => l.User)
                    .FirstOrDefaultAsync(l => l.Provider == "discord" && l.ProviderUserId == discordUser.Id, ct);

                User user;

                if (login is not null)
                {
                    user = login.User;
                }
                else
                {
                    if (options.ReadOnly)
                        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                    var baseName = SanitizeUsername(discordUser.Username) ?? $"discord{discordUser.Id}";
                    user = new User
                    {
                        Username = baseName,
                        UsernameNormalized = UsernamePolicy.Normalize(baseName)
                    };

                    // Discord names collide freely, so append a suffix until the folded name is free.
                    var suffix = 0;
                    while (await db.Users.AnyAsync(u => u.UsernameNormalized == user.UsernameNormalized, ct))
                        user.UsernameNormalized = UsernamePolicy.Normalize($"{baseName}#{++suffix}");

                    using var creation = await limiter.AcquireAsync(http);

                    if (creation is null)
                        return Results.StatusCode(StatusCodes.Status429TooManyRequests);

                    db.Users.Add(user);
                    await db.SaveChangesAsync(ct);
                    creation.Commit();
                    db.ExternalLogins.Add(
                        new ExternalLogin
                        {
                            UserId = user.Id,
                            Provider = "discord",
                            ProviderUserId = discordUser.Id
                        }
                    );
                    await db.SaveChangesAsync(ct);
                    AuthEndpoints.Audit(db, user.Id, "register_discord", null, http);
                }

                if (pending.DeviceHash is { } deviceHash)
                {
                    // The game that started this is polling for it; the browser is not signed in.
                    var now = DateTimeOffset.UtcNow;
                    // SQLite cannot compare DateTimeOffset in SQL; the table only holds in-flight sign-ins.
                    var spent = (await db.DeviceLoginGrants.AsNoTracking().ToListAsync(ct))
                        .Where(g => g.ExpiresAt <= now || g.DeviceHash == deviceHash)
                        .Select(g => g.Id)
                        .ToList();
                    await db.DeviceLoginGrants.Where(g => spent.Contains(g.Id)).ExecuteDeleteAsync(ct);
                    db.DeviceLoginGrants.Add(
                        new DeviceLoginGrant
                        {
                            DeviceHash = deviceHash,
                            UserId = user.Id,
                            ExpiresAt = now.AddMinutes(5)
                        }
                    );
                    AuthEndpoints.Audit(db, user.Id, "discord_device_approved", null, http);
                    await db.SaveChangesAsync(ct);

                    return Results.Redirect("/account/device-complete");
                }

                var sessionToken = await sessions.CreateAsync(user, null, http.Connection.RemoteIpAddress?.ToString(), ct);

                // Handing the token back through a redirect URL would put it in browser history and
                // referrer headers, so it is set as an HttpOnly cookie instead.
                http.Response.Cookies.Append(
                    "nfmw_session",
                    sessionToken,
                    new CookieOptions
                    {
                        HttpOnly = true,
                        Secure = http.Request.IsHttps,
                        SameSite = SameSiteMode.Lax,
                        Expires = DateTimeOffset.UtcNow + options.SessionLifetime
                    }
                );

                return Results.Redirect("/");
            }
        );

        // Redeemed by the game with the secret behind the hash it put in the URL. The session is
        // issued here, so it only ever travels in this response.
        app.MapPost(
            "/auth/discord/device/poll",
            async (
                DeviceLoginRequest request, ArchiveDbContext db, ArchiveOptions options,
                SessionService sessions, HwidService hwids, HttpContext http, CancellationToken ct
            ) =>
            {
                if (request?.Secret is not { Length: > 0 and <= 128 } secret)
                    return Results.BadRequest(new { error = "Missing secret." });

                var hash = DeviceLogin.Hash(secret);
                var grant = await db.DeviceLoginGrants.FirstOrDefaultAsync(g => g.DeviceHash == hash, ct);

                // Unknown, expired and not-yet-approved all look alike: the secret is the only thing the caller holds.
                if (grant is null)
                    return Results.Accepted();

                // Only the request that removes the row may redeem it.
                if (await db.DeviceLoginGrants.Where(g => g.Id == grant.Id).ExecuteDeleteAsync(ct) == 0
                    || grant.ExpiresAt <= DateTimeOffset.UtcNow)
                    return Results.Accepted();

                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == grant.UserId, ct);

                if (user is null)
                    return Results.Accepted();

                var hwid = HwidPolicy.Normalize(http.Request.Headers[HwidHeader.Name].ToString());

                if (hwid is not null)
                {
                    hwids.Record(user, hwid);

                    if (await hwids.FindBanAsync(hwid, ct) is { } hwidBan)
                    {
                        AuthEndpoints.Audit(db, user.Id, "discord_device_hwid_banned", HwidPolicy.Cpu(hwid), http);
                        await db.SaveChangesAsync(ct);

                        return Results.Json(
                            new { error = AuthEndpoints.HwidBanMessage(hwidBan) },
                            statusCode: StatusCodes.Status403Forbidden
                        );
                    }
                }

                var token = await sessions.CreateAsync(user, AuthEndpoints.UserAgent(http), AuthEndpoints.Ip(http), ct);
                AuthEndpoints.Audit(db, user.Id, "discord_device_login", null, http);
                await db.SaveChangesAsync(ct);

                return Results.Ok(new TokenResponse(token, await AuthEndpoints.DescribeAsync(user, db, options, ct)));
            }
        ).RequireCors(CorsPolicies.CrossOrigin);
    }

    /// <summary>Discord names allow spaces and symbols; keep only what our username policy admits.</summary>
    private static string? SanitizeUsername(string? discordUsername)
    {
        if (string.IsNullOrWhiteSpace(discordUsername))
            return null;

        var cleaned = new string(
            discordUsername
                .Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c))
                .ToArray()
        );
        if (cleaned.Length > UsernamePolicy.MaxLength)
            cleaned = cleaned[..UsernamePolicy.MaxLength];

        return UsernamePolicy.TryValidate(cleaned, out _) ? cleaned : null;
    }
}
