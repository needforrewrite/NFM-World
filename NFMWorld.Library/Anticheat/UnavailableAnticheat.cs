namespace NFMWorldLibrary.Anticheat;

/// <summary>Stands in on builds that carry no guard module.</summary>
public sealed class UnavailableAnticheat(string reason = UnavailableAnticheat.NotOfficial) : IAnticheat, IServerAnticheat
{
    public const string NotOfficial = "This is not an official build of NFM World.";
    public const string NotLoaded = "The anti-cheat module could not be loaded. Reinstall the game.";

    public bool Available => false;
    public string BuildId => "";
    public string? UnavailableReason => reason;
    public GuardFlags Flags => GuardFlags.None;
    public ulong MemoryKey => 1;
    public string Hwid => "";

    public byte[] Prove(string purpose, ReadOnlySpan<byte> message) => throw new InvalidOperationException(reason);
    public byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt) => throw new InvalidOperationException(reason);
    public byte[] SealReplay(ReadOnlySpan<byte> plain) => throw new InvalidOperationException(reason);
    public byte[]? OpenReplay(ReadOnlySpan<byte> data) => null;
    public byte[] SealAsset(ReadOnlySpan<byte> plain) => throw new InvalidOperationException(reason);
    public byte[]? OpenAsset(ReadOnlySpan<byte> data) => null;

    public bool Verify(string buildId, string purpose, ReadOnlySpan<byte> message, ReadOnlySpan<byte> proof) => false;
    public bool MatchHwid(string stored, string current) => false;
}
