namespace NFMWorldLibrary.Anticheat;

/// <summary>What a proof was made for, so one cannot be replayed as another.</summary>
public static class ProofPurpose
{
    public const string Handshake = "handshake";
    public const string Heartbeat = "heartbeat";
    public const string TimeTrialRun = "tt-run";
    public const string TimeTrialFinish = "tt-finish";
    public const string TimeTrialUpload = "tt-upload";
}

/// <summary>The guard module in the client.</summary>
public interface IAnticheat
{
    bool Available { get; }
    string BuildId { get; }
    string? UnavailableReason { get; }

    /// <summary>Latest result of the module's own polling thread.</summary>
    GuardFlags Flags { get; }

    /// <summary>
    /// Proves <paramref name="message"/> came from this build. Put the flags inside the message;
    /// outside it a modified client could clear them.
    /// </summary>
    byte[] Prove(string purpose, ReadOnlySpan<byte> message);

    byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt);

    byte[] SealReplay(ReadOnlySpan<byte> plain);

    /// <summary>Null when the data was changed or sealed with another key.</summary>
    byte[]? OpenReplay(ReadOnlySpan<byte> data);

    /// <summary>Opens an encrypted asset. Null when it was changed or sealed with another key.</summary>
    byte[]? OpenAsset(ReadOnlySpan<byte> data);

    /// <summary>Odd per-process key for values masked in memory; 1 leaves them as they are.</summary>
    ulong MemoryKey { get; }
}

/// <summary>The guard module in the lobby, game master and archive.</summary>
public interface IServerAnticheat
{
    bool Available { get; }

    byte[] SealAsset(ReadOnlySpan<byte> plain);

    /// <summary>Null when it was changed or sealed with another key.</summary>
    byte[]? OpenAsset(ReadOnlySpan<byte> data);

    bool Verify(string buildId, string purpose, ReadOnlySpan<byte> message, ReadOnlySpan<byte> proof);

    byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt);

    byte[]? OpenReplay(ReadOnlySpan<byte> data);
}
