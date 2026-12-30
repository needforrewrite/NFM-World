using System.Reflection;
using System.Runtime.InteropServices;

namespace NFMWorldLibrary.Anticheat;

/// <summary>Finds the guard modules. Import resolvers are per assembly, so the game's own does not cover these.</summary>
internal static class NativeGuardLibrary
{
    public const string Client = "nfmw_guard";
    public const string Server = "nfmw_server_guard";

    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 0)
            NativeLibrary.SetDllImportResolver(typeof(NativeGuardLibrary).Assembly, Resolve);
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        // The browser links the guard into the module, where the default lookup finds it.
        if (name is not (Client or Server) || OperatingSystem.IsBrowser())
            return 0;

        var file = OperatingSystem.IsWindows() ? $"{name}.dll"
            : OperatingSystem.IsMacOS() ? $"lib{name}.dylib"
            : $"lib{name}.so";
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var rid = $"{os}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";

        foreach (var path in (ReadOnlySpan<string>)
                 [
                     Path.Combine(AppContext.BaseDirectory, "libs", "anticheat", rid, file),
                     Path.Combine(AppContext.BaseDirectory, file)
                 ])
            if (NativeLibrary.TryLoad(path, out var handle))
                return handle;

        return 0;
    }
}
