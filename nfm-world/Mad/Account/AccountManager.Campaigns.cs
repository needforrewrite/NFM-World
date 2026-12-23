using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using NFMWorldLibrary;
using NFMWorldLibrary.Accounts;

namespace NFMWorld.Accounts;

public sealed partial class AccountManager
{
    /// <summary>False when the report should be retried later.</summary>
    internal async Task<bool> ReportCampaignAsync(string campaign, Guid runId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "campaign/complete"));
            request.Headers.Authorization = new("Bearer", ActiveAccount?.Token);
            request.Content = JsonContent.Create(
                new CampaignCompleteRequest(campaign, runId),
                AccountJsonContext.Default.CampaignCompleteRequest
            );
            using var response = await _http.SendAsync(request, ct);

            return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.BadRequest;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            Logging.Warning($"Could not report the campaign: {ex.Message}");

            return false;
        }
    }
}
