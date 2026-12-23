using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;

namespace NFMWorld.Archive.Endpoints;

/// <summary>The fields of Ko-fi's webhook payload that are used. The email is deliberately not read.</summary>
public sealed record KofiPayload(
    [property: JsonPropertyName("verification_token")] string? VerificationToken,
    [property: JsonPropertyName("kofi_transaction_id")] string? TransactionId,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("from_name")] string? FromName,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("amount")] string? Amount,
    [property: JsonPropertyName("currency")] string? Currency,
    [property: JsonPropertyName("discord_userid")] string? DiscordUserId
);

public static partial class KofiEndpoints
{
    private const int MaxBodyBytes = 64 * 1024;

    [GeneratedRegex("NFMW-[A-Z0-9]{10}", RegexOptions.IgnoreCase)]
    private static partial Regex SupporterCode();

    public static void MapKofiEndpoints(this WebApplication app) => app.MapPost("/kofi", ReceiveAsync);

    private static async Task<IResult> ReceiveAsync(
        HttpRequest request,
        ArchiveDbContext db,
        ArchiveOptions options,
        CancellationToken ct
    )
    {
        if (string.IsNullOrEmpty(options.KofiVerificationToken))
            return Results.NotFound();

        if (request.ContentLength > MaxBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        if (!request.HasFormContentType)
            return Results.BadRequest();

        var form = await request.ReadFormAsync(ct);
        KofiPayload? payload;

        try
        {
            payload = JsonSerializer.Deserialize<KofiPayload>(form["data"].ToString());
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (payload is null || !TokenMatches(payload.VerificationToken, options.KofiVerificationToken))
            return Results.Unauthorized();

        if (string.IsNullOrEmpty(payload.TransactionId))
            return Results.BadRequest();

        if (await db.Donations.AnyAsync(d => d.TransactionId == payload.TransactionId, ct))
            return Results.Ok();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var userId = await MatchAsync(db, payload, ct);
        db.Donations.Add(
            new Donation
            {
                TransactionId = payload.TransactionId,
                UserId = userId,
                FromName = payload.FromName ?? "",
                Message = payload.Message,
                Amount = payload.Amount,
                Currency = payload.Currency,
                Type = payload.Type,
                DiscordUserId = payload.DiscordUserId
            }
        );
        await db.SaveChangesAsync(ct);

        if (userId is { } id)
            await CosmeticInventory.MakeSupporterAsync(db, id, ct);

        await transaction.CommitAsync(ct);

        return Results.Ok();
    }

    private static bool TokenMatches(string? given, string expected) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(given ?? "")),
        SHA256.HashData(Encoding.UTF8.GetBytes(expected))
    );

    private static async Task<int?> MatchAsync(ArchiveDbContext db, KofiPayload payload, CancellationToken ct)
    {
        foreach (System.Text.RegularExpressions.Match match in SupporterCode().Matches(payload.Message ?? ""))
        {
            var code = match.Value.ToUpperInvariant();
            var owner = await db.CosmeticAccounts
                .Where(a => a.SupporterCode == code && db.Users.Any(u => u.Id == a.UserId && u.DeletedAt == null))
                .Select(a => (int?)a.UserId)
                .FirstOrDefaultAsync(ct);

            if (owner is not null)
                return owner;
        }

        if (string.IsNullOrEmpty(payload.DiscordUserId))
            return null;

        return await db.ExternalLogins
            .Where(l => l.Provider == "discord" && l.ProviderUserId == payload.DiscordUserId && l.User.DeletedAt == null)
            .Select(l => (int?)l.UserId)
            .FirstOrDefaultAsync(ct);
    }
}
