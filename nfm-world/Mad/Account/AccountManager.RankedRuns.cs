using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using NFMWorldLibrary;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Accounts;

public sealed partial class AccountManager
{
    /// <summary>Proves the request came from this build. Returns why it could not, or null.</summary>
    private async Task<string?> AddGuardProofAsync(
        HttpRequestMessage request,
        Account account,
        string purpose,
        params string[] fields
    )
    {
        using var challenge = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "anticheat/challenge"));
        challenge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        using var response = await _http.SendAsync(challenge);

        if (!response.IsSuccessStatusCode)
            return await ReadErrorAsync(response);

        var body = await response.Content.ReadFromJsonAsync(AccountJsonContext.Default.GuardChallengeResponse);

        if (body?.Nonce is not { } nonce)
            return null;

        var guard = AnticheatRuntime.Client;

        if (!guard.Available)
            return guard.UnavailableReason ?? UnavailableAnticheat.NotOfficial;

        request.Headers.Add(GuardHeader.Name, GuardHeader.Create(guard, purpose, Base64Url.DecodeFromChars(nonce), fields));

        return null;
    }

    /// <summary>Asks for one ranked attempt. Exactly one of the results is set.</summary>
    internal async Task<(RankedRunResponse? Run, string? Error)> StartRankedRunAsync(string stageKey, string carKey)
    {
        if (ActiveAccount is not { } account)
            return (null, "sign in to rank your times");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "tt/run"))
            {
                Content = JsonContent.Create(new RankedRunRequest(stageKey, carKey), AccountJsonContext.Default.RankedRunRequest)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);

            if (await AddGuardProofAsync(request, account, ProofPurpose.TimeTrialRun, stageKey, carKey) is { } refused)
                return (null, refused);

            using var response = await _http.SendAsync(request);

            if (!response.IsSuccessStatusCode)
                return (null, await ReadErrorAsync(response));

            return await response.Content.ReadFromJsonAsync(AccountJsonContext.Default.RankedRunResponse) is { } run
                ? (run, null)
                : (null, "the Archive sent no run");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json
            .JsonException or FormatException)
        {
            Logging.Warning($"[TT] Could not start a ranked run: {ex.Message}");

            return (null, "the Archive could not be reached");
        }
    }

    /// <summary>Reports a finish the moment it happens; the Archive compares the run's length with real time.</summary>
    internal async Task<RequestResult> FinishRankedRunAsync(string runId, int ticks, string digest, Account account)
    {
        const int attempts = 3;

        for (var attempt = 1;; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, $"tt/run/{runId}/finish"))
                {
                    Content = JsonContent.Create(
                        new RankedRunFinishRequest(ticks, digest),
                        AccountJsonContext.Default.RankedRunFinishRequest
                    )
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
                var length = ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

                if (await AddGuardProofAsync(
                    request,
                    account,
                    ProofPurpose.TimeTrialFinish,
                    runId,
                    length,
                    digest
                ) is { } refused)
                    return new RequestResult(refused, false);

                using var response = await _http.SendAsync(request);

                return response.IsSuccessStatusCode
                    ? new RequestResult(null, true)
                    : new RequestResult(await ReadErrorAsync(response), false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                return new RequestResult($"Could not reach the archive: {ex.Message}", false);
            }
        }
    }
}
