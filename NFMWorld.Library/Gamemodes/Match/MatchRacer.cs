using NFMWorld.PluginSystem;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorldLibrary.Gamemodes.Match;

/// <summary>One player as the server side of a match keeps it.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public sealed class MatchRacer
{
    internal MatchRacer(int slot, ServerSidePlayerInfo info)
    {
        Slot = slot;
        Info = info;
        Car = info.CarName;
    }

    public int Slot { get; }
    public ServerSidePlayerInfo Info { get; }
    public string Name => Info.PlayerName;
    public int Team => Info.Team;

    /// <summary>The car the player drives now.</summary>
    public string Car { get; internal set; }

    public CarModifiers Modifiers { get; internal set; } = CarModifiers.None;
    public Color3? Paint { get; internal set; }

    /// <summary>The gamemode's own number for what this player is; the client gets it too.</summary>
    public int Role { get; internal set; }

    /// <summary>What the match counts. The base only shows it and ranks by it.</summary>
    public int Score { get; set; }

    /// <summary>Seconds before a wasted car is back, or -1 when being wasted ends the player's match.</summary>
    public int RespawnSeconds { get; set; } = -1;

    /// <summary>Seconds the car is still held in place, or 0 when it may drive.</summary>
    public int HeldSeconds { get; internal set; }

    public bool Out { get; internal set; }
    public bool Forfeited { get; internal set; }

    /// <summary>Tick the player went out at, which ranks whoever lasted longer first.</summary>
    public int OutAt { get; internal set; } = -1;

    public byte Lap { get; internal set; }
    public ushort Checkpoint { get; internal set; }

    internal bool Repaired { get; set; }
    internal int CarRevision { get; set; }
    internal int LastStuntTick { get; set; } = -1;
}
