namespace NFMWorldLibrary.Anticheat;

/// <summary>What the guard found. The values are part of the wire format and the native ABI.</summary>
[Flags]
public enum GuardFlags : ushort
{
    None = 0,

    Debugger = 1,
    Timing = 2,
    KnownCheat = 4,
    CodeModified = 8,
    Integrity = 16,

    // Reported to the server for staff, never a reason to refuse.
    UnknownModule = 256,
    SyntheticInput = 512,

    /// <summary>A Windows library is hooked. Antivirus and overlays do this too.</summary>
    SystemHook = 1024,

    /// <summary>A known cheat or vulnerable kernel driver is loaded. Hardware monitors load some of them too.</summary>
    KernelDriver = 2048,

    /// <summary>A hypervisor or virtual machine was found. Cloud gaming and some Windows security features trigger it.</summary>
    VirtualMachine = 4096
}

public static class GuardFlagsExtensions
{
    public const GuardFlags Blocking = GuardFlags.Debugger
                                       | GuardFlags.Timing
                                       | GuardFlags.KnownCheat
                                       | GuardFlags.CodeModified
                                       | GuardFlags.Integrity;

    public static bool IsBlocking(this GuardFlags flags) => (flags & Blocking) != 0;

    /// <summary>The player-facing reason for the first blocking flag.</summary>
    public static string Describe(this GuardFlags flags) => flags switch
    {
        _ when (flags & GuardFlags.Debugger) != 0 => "a debugger is attached to the game",
        _ when (flags & GuardFlags.KnownCheat) != 0 => "a cheating program is running",
        _ when (flags & GuardFlags.CodeModified) != 0 => "the game's code was changed in memory",
        _ when (flags & GuardFlags.Integrity) != 0 => "the game's files were changed. Reinstall the game",
        _ when (flags & GuardFlags.Timing) != 0 => "the game's clock does not match real time",
        _ => "unknown reason"
    };
}
