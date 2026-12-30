using NFMWorld.PluginSystem;
using NFMWorldLibrary.Hud;
using TightPack;

namespace NFMWorldLibrary.Gamemodes.Match;

[PluginVisible(Visible.IncludingAllMembersOfType)]
public enum MatchPhase : byte
{
    Waiting,
    Countdown,
    InProgress,
    Finished
}

/// <summary>What everybody needs to know about one player of a match.</summary>
[TightPackable, PluginVisible(Visible.IncludingAllMembersOfType)]
public sealed partial class MatchRacerState
{
    /// <summary>Out of the match for good.</summary>
    [TightPackOrder(0)]
    public bool Out { get; set; }

    [TightPackOrder(1)] public int Score { get; set; }

    /// <summary>Zero-based place in the standings.</summary>
    [TightPackOrder(2)]
    public byte Place { get; set; }

    /// <summary>The gamemode's own number for what this player is, such as a zombie. Zero is nothing special.</summary>
    [TightPackOrder(3)]
    public byte Role { get; set; }

    /// <summary>The shipped car the gamemode handed out, or null for the player's own.</summary>
    [TightPackOrder(4)]
    public string? Car { get; set; }

    /// <summary>Goes up every time the player is put in a car, even the same one.</summary>
    [TightPackOrder(5)]
    public int CarRevision { get; set; }

    /// <summary>The car arrives undamaged and moving, even if the player was wasted.</summary>
    [TightPackOrder(6)]
    public bool Repaired { get; set; }

    [TightPackOrder(7)] public CarModifiers? Modifiers { get; set; }

    /// <summary>Covers the player's paint, or null to leave it.</summary>
    [TightPackOrder(8)]
    public Color3? Paint { get; set; }

    /// <summary>Seconds a wasted car waits before it is back, or -1 when it stays wasted.</summary>
    [TightPackOrder(9)]
    public int RespawnSeconds { get; set; } = -1;

    /// <summary>Seconds the car is still held in place, or 0 when it may drive.</summary>
    [TightPackOrder(10)]
    public int HeldSeconds { get; set; }
}

/// <summary>
/// The whole match. It is sent complete every time, so a late joiner needs nothing else and a client
/// can apply it as often as it likes.
/// </summary>
[TightPackable, PluginVisible(Visible.IncludingAllMembersOfType)]
public sealed partial class MatchState
{
    [TightPackOrder(0)] public MatchPhase Phase { get; set; }
    [TightPackOrder(1)] public int Countdown { get; set; }

    /// <summary>Seconds left to play, or -1 without a time limit.</summary>
    [TightPackOrder(2)]
    public int SecondsLeft { get; set; } = -1;

    /// <summary>In slot order.</summary>
    [TightPackOrder(3)]
    public MatchRacerState[] Racers { get; set; } = [];

    /// <summary>The slot the match revolves around, such as the bomb's carrier, or -1.</summary>
    [TightPackOrder(4)]
    public int Focus { get; set; } = -1;

    /// <summary>Seconds until something happens to <see cref="Focus"/> or the arena, or -1.</summary>
    [TightPackOrder(5)]
    public int FuseSeconds { get; set; } = -1;

    /// <summary>How far the arena still reaches from its centre, or 0 while it is whole.</summary>
    [TightPackOrder(6)]
    public int ArenaRadius { get; set; }

    [TightPackOrder(7)] public ushort Laps { get; set; }

    /// <summary>Slots of everyone who won, once the match is over.</summary>
    [TightPackOrder(8)]
    public int[] Winners { get; set; } = [];

    [TightPackOrder(9)] public string? Result { get; set; }

    /// <summary>Tiles farther out than this are about to fall and blink, or 0 for none.</summary>
    [TightPackOrder(10)]
    public int ArenaWarningRadius { get; set; }
}

[TightPackable]
[TightPackUnion(0, typeof(MatchStateMessage))]
[TightPackUnion(1, typeof(MatchNoticeMessage))]
internal abstract partial record MatchMessage;

[TightPackable]
internal sealed partial record MatchStateMessage(MatchState State) : MatchMessage;

/// <summary>One line of text for everyone; the player in <paramref name="Slot"/> reads their own version.</summary>
[TightPackable]
internal sealed partial record MatchNoticeMessage(
    string Text,
    HudMessageKind Kind,
    float Seconds,
    int Slot,
    string? OwnText,
    bool Alarm
) : MatchMessage;

[TightPackable]
[TightPackUnion(0, typeof(MatchForfeitReport))]
[TightPackUnion(1, typeof(MatchCheckpointReport))]
[TightPackUnion(2, typeof(MatchWastedReport))]
[TightPackUnion(3, typeof(MatchContactReport))]
[TightPackUnion(4, typeof(MatchStuntReport))]
internal abstract partial record MatchReport;

[TightPackable]
internal sealed partial record MatchForfeitReport : MatchReport;

[TightPackable]
internal sealed partial record MatchCheckpointReport(int Slot, ushort Checkpoint, byte Lap) : MatchReport;

/// <param name="DamageBy">Damage taken from each slot since the car was last whole.</param>
[TightPackable]
internal sealed partial record MatchWastedReport(int Slot, int Killer, int[] DamageBy) : MatchReport;

[TightPackable]
internal sealed partial record MatchContactReport(int First, int Second) : MatchReport;

[TightPackable]
internal sealed partial record MatchStuntReport(int Slot, int Power) : MatchReport;
