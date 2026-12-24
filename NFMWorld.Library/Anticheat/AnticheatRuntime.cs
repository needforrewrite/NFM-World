using System.Reflection;

namespace NFMWorldLibrary.Anticheat;

/// <summary>The guard modules this process uses. Each is loaded on first use.</summary>
public static class AnticheatRuntime
{
    private static readonly Lock Gate = new();
    private static IAnticheat? _client;
    private static IServerAnticheat? _server;

    /// <summary>True for builds the release workflow made with a guard module.</summary>
    public static bool IsOfficialBuild { get; } = typeof(AnticheatRuntime).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(a => a.Key == "NfmwOfficial" && string.Equals(a.Value, "true", StringComparison.OrdinalIgnoreCase));

    public static IAnticheat Client
    {
        get
        {
            if (Volatile.Read(ref _client) is { } client)
                return client;

            lock (Gate)
                return _client ??= LoadClient();
        }
        internal set => Volatile.Write(ref _client, value);
    }

    /// <summary>A server that has one verifies its clients; without one it admits every build.</summary>
    public static IServerAnticheat Server
    {
        get
        {
            if (Volatile.Read(ref _server) is { } server)
                return server;

            lock (Gate)
                return _server ??= LoadServer();
        }
        internal set => Volatile.Write(ref _server, value);
    }

    // Servers read and seal assets even with client checks disabled, so this ignores that setting.
    private static readonly Lazy<IServerAnticheat?> AssetModule = new(
        () => OperatingSystem.IsBrowser() ? null : NativeServerAnticheat.TryLoad(out _)
    );

    /// <summary>The server module for encrypted assets, or null in a game client or an unofficial build.</summary>
    public static IServerAnticheat? Assets
        => Volatile.Read(ref _server) is { Available: true } server ? server : AssetModule.Value;

    /// <summary>
    /// Loads the server module at startup. False when an official server has none: running it
    /// would silently admit unverified clients.
    /// </summary>
    public static bool TryStartServer()
        => MayStartServer(Server.Available, IsOfficialBuild, Environment.GetEnvironmentVariable("NFMW_ANTICHEAT"));

    internal static bool MayStartServer(bool available, bool official, string? setting)
    {
        if (available)
        {
            Logging.Info("Anti-cheat is on: only official builds may connect.");

            return true;
        }

        if (!official || IsDisabled(setting))
        {
            Logging.Info("Anti-cheat is off: every build may connect.");

            return true;
        }

        Logging
            .Error("The anti-cheat module is missing from this official server. Set NFMW_ANTICHEAT=disabled to run without it.");

        return false;
    }

    internal static bool IsDisabled(string? setting)
        => string.Equals(setting?.Trim(), "disabled", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The web page's own files: <paramref name="hashes"/> holds one "sha256  path" line per file it loaded.
    /// </summary>
    public static void CheckWebFiles(byte[] manifest, string hashes)
    {
        if (OperatingSystem.IsBrowser() && Client.Available)
            NativeAnticheat.CheckWebFiles(manifest, hashes);
    }

    private static IAnticheat LoadClient()
    {
        if (NativeAnticheat.TryLoad(out var error) is { } guard)
            return guard;

        if (!IsOfficialBuild)
            return new UnavailableAnticheat();

        Logging.Error($"The anti-cheat module could not be loaded: {error}");

        return new UnavailableAnticheat(UnavailableAnticheat.NotLoaded);
    }

    private static IServerAnticheat LoadServer()
    {
        if (IsDisabled(Environment.GetEnvironmentVariable("NFMW_ANTICHEAT")))
            return new UnavailableAnticheat();

        if (NativeServerAnticheat.TryLoad(out var error) is { } guard)
            return guard;

        if (IsOfficialBuild)
            Logging.Error($"The anti-cheat server module could not be loaded: {error}");

        return new UnavailableAnticheat();
    }
}
