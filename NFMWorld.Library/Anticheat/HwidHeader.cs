namespace NFMWorldLibrary.Anticheat;

/// <summary>
/// Carries the client guard's hardware fingerprint to the archive. The archive treats it as a
/// heuristic, not a proof: it is client-reported and used for ban evasion checks.
/// </summary>
public static class HwidHeader
{
    public const string Name = "X-Nfmw-Hwid";

    public static void Add(HttpRequestMessage request)
    {
        var hwid = AnticheatRuntime.Client.Hwid;
        if (!string.IsNullOrEmpty(hwid))
            request.Headers.TryAddWithoutValidation(Name, hwid);
    }
}
