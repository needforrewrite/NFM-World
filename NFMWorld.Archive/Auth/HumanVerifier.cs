using Altcha.AspNetCore;

namespace NFMWorld.Archive.Auth;

public sealed class HumanVerifier(IConfiguration configuration, TurnstileVerifier turnstile, IAltchaService altcha)
{
    public static bool UseAltcha(IConfiguration configuration) =>
        string.Equals(configuration["HUMAN_VERIFICATION"], "altcha", StringComparison.OrdinalIgnoreCase);

    public bool IsAltcha => UseAltcha(configuration);

    public async Task<TurnstileOutcome> VerifyAsync(
        string? turnstileToken,
        string? altchaToken,
        string action,
        CancellationToken ct,
        string? remoteIp = null
    )
    {
        if (!IsAltcha)
            return await turnstile.VerifyAsync(turnstileToken, action, ct, remoteIp);

        if (string.IsNullOrWhiteSpace(configuration["ALTCHA_SECRET"]))
            return new(false, TurnstileVerifier.UnavailableError);

        var result = await altcha.VerifyAsync(altchaToken, cancellationToken: ct);
        var data = result.Payload?.Challenge?.Parameters?.Data;

        if (result.Verified
            && data is not null
            && data.TryGetValue("action", out var value)
            && value.ValueKind == System.Text.Json.JsonValueKind.String
            && value.GetString() == action)
            return TurnstileOutcome.Pass;

        return new(false, TurnstileVerifier.Error);
    }
}
