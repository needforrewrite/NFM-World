using System.Security.Cryptography;
using System.Text;

namespace NFMWorldLibrary.Accounts;

/// <summary>Body of <c>POST /auth/discord/device/poll</c>.</summary>
public sealed record DeviceLoginRequest(string Secret);

/// <summary>
/// Hands a browser sign-in back to the game that started it. The game keeps a random secret and
/// puts only its hash in the URL it opens, so whoever sees the URL cannot redeem the session; both
/// sides show the same short code so the player can tell their own sign-in from one someone sent them.
/// </summary>
public static class DeviceLogin
{
    public const int HashLength = 64;

    public static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public static bool IsHash(string? value)
        => value is { Length: HashLength } && value.All(char.IsAsciiHexDigitLower);

    /// <summary>The first eight hash digits as <c>ABCD-1234</c>.</summary>
    public static string Code(string hash) => $"{hash[..4]}-{hash[4..8]}".ToUpperInvariant();
}
