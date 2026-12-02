using System.Diagnostics.CodeAnalysis;

namespace NFMWorldLibrary.Util;

/// <summary>
/// Runtime features a trimmed head can switch off, so the trimmer drops the code behind them.
/// </summary>
/// <remarks>
/// A property is the trimmer's unit of substitution: with the switch configured (a
/// <c>RuntimeHostConfigurationOption</c> with <c>Trim="true"</c>) it folds the getter to a constant and
/// removes the dead branch, which is what <c>OperatingSystem.IsBrowser()</c> cannot do. Every switch
/// defaults to on, so only a head that opts out changes anything.
/// </remarks>
internal static class FeatureSwitches
{
    /// <summary>The JetBrains profiler hooks around each batch of game-thread tasks.</summary>
    [FeatureSwitchDefinition("NFMWorld.ProfilerHooks")]
    public static bool ProfilerHooks => !AppContext.TryGetSwitch("NFMWorld.ProfilerHooks", out var enabled) || enabled;
}
