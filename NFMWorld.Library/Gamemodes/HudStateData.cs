using NFMWorld.PluginSystem;
using NFMWorldLibrary.Hud;

namespace NFMWorld.DriverInterface;

/// <summary>
/// Per-frame HUD state sent from the gamemode to the CEF race overlay.
/// </summary>
[PluginVisible]
public partial class HudStateData
{
    [PluginVisible] public float Speed { get; set; }
    [PluginVisible] public float Power { get; set; }
    [PluginVisible] public float Damage { get; set; }
    [PluginVisible] public float WaterDamage { get; set; }
    [PluginVisible] public int Lap { get; set; }
    [PluginVisible] public int TotalLaps { get; set; }
    [PluginVisible] public int LapTime { get; set; }

    /// <summary>Cumulative elapsed milliseconds at each completed lap.</summary>
    [PluginVisible]
    public List<int> CompletedLapSplits { get; } = [];

    /// <summary>One-based position; zero means the gamemode has no position to report.</summary>
    [PluginVisible]
    public int Position { get; set; }

    /// <summary>Frags for the local player, or -1 when the gamemode has no frag score.</summary>
    [PluginVisible]
    public int Frags { get; set; } = -1;

    /// <summary>Frags by player slot, for the opponent sidebar.</summary>
    [PluginVisible]
    public List<int> RacerFrags { get; } = [];

    /// <summary>Match clock in milliseconds, or -1 when the gamemode has no match timer.</summary>
    [PluginVisible]
    public int MatchTimeMs { get; set; } = -1;

    /// <summary>Seconds until the local player respawns, or -1 when it is alive or not waiting.</summary>
    [PluginVisible]
    public int RespawnSeconds { get; set; } = -1;

    [PluginVisible] public int TotalRacers { get; set; }
    [PluginVisible] public string? StateText { get; set; }
    [PluginVisible] public string? ResultTitle { get; set; }
    [PluginVisible] public DateTime? StateTextEndsAt { get; set; }

    /// <summary>The race is over; the HUD can show its outcome.</summary>
    [PluginVisible]
    public bool Finished { get; set; }

    /// <summary>The client won the race.</summary>
    [PluginVisible]
    public bool ClientWon { get; set; }

    /// <summary>The client lost the race.</summary>
    [PluginVisible]
    public bool ClientLost { get; set; }

    /// <summary>Transient status line from <see cref="NFMWorldLibrary.Hud.RaceAnnouncer"/>.</summary>
    [PluginVisible]
    public HudMessage? StatusMessage { get; set; }

    /// <summary>Transient stunt line, shown above the status line.</summary>
    [PluginVisible]
    public HudMessage? StuntMessage { get; set; }

    [PluginVisible] public int CountdownTimer { get; set; }

    /// <summary>Ghosts raced in this time trial, in race order.</summary>
    [PluginVisible]
    public List<HudGhostStanding> Ghosts { get; } = [];

    [PluginVisible]
    public double? LuaStateTextEndsAt
    {
        get => (StateTextEndsAt?.ToUniversalTime() - DateTime.UnixEpoch)?.TotalSeconds;
        set => StateTextEndsAt = value != null ? DateTime.UnixEpoch.AddSeconds(value.Value) : null;
    }
}
