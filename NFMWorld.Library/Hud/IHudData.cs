using Maxine.Extensions.Collections;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Hud;

public interface IHudData
{
    int SpeedKmh { get; }
    float PowerFraction { get; }
    float DamageFraction { get; }

    /// <summary>Progress towards drowning while submerged, 0 normal to 1 about to drown.</summary>
    float WaterDamageFraction => 0;
    int Lap { get; }
    int TotalLaps { get; }
    int LapTimeMs { get; }
    int Position { get; }
    int TotalRacers { get; }
    bool HasPosition => Position > 0 && Position <= TotalRacers;

    /// <summary>The local player's frags, or -1 for gamemodes without a frag score.</summary>
    int Frags => -1;

    /// <summary>Remaining match time in milliseconds, or -1 when there is no match clock.</summary>
    int MatchTimeMs => -1;

    /// <summary>Seconds until the local car respawns, or -1 while alive/not waiting.</summary>
    int RespawnSeconds => -1;

    int Countdown { get; }
    string Message { get; }

    /// <summary>Transient status line (checkpoints, warnings), or null.</summary>
    HudMessage? StatusMessage => null;

    /// <summary>Transient stunt line, shown above the status line.</summary>
    HudMessage? StuntMessage => null;

    bool Paused { get; }
    bool TimeTrial { get; }
    bool IsPreview => false;
    int Wasted { get; }
    int Opponents { get; }
    float? ArrowAngle { get; }

    /// <summary>
    /// The client's speed as a signed fraction of its top speed (negative when reversing), for the analogue needles.
    /// Null when the car's top speed is unknown.
    /// </summary>
    float? SpeedFraction => null;

    /// <summary>
    /// Completed lap times in milliseconds, plus the running current lap last. The chronometer
    /// rows show the finished ones.
    /// </summary>
    IReadOnlyList<int> LapSplits => [];

    /// <summary>Distance to the arrow's target, in metres, when the arrow points at one.</summary>
    float? ArrowDistanceMeters => null;

    /// <summary>The viewed car's top-speed stat, matching <see cref="SpeedFraction"/>'s denominator.</summary>
    float? TopSpeed => null;

    /// <summary>The name of the music track playing, or null when none.</summary>
    string? MusicTrack => null;
    string ArrowTarget { get; }
    int? ArrowTargetPlayerIndex => null;
    bool ArrowAtCars { get; }

    /// <summary>
    /// The client car is wasted and the camera is riding <see cref="ArrowTarget"/> instead. The
    /// arrow itself is meaningless here - a dead car has no heading - so the HUD shows only who
    /// is being watched.
    /// </summary>
    bool Spectating => false;

    /// <summary>Whether the arrow is locked onto a chosen opponent rather than the automatic pick.</summary>
    bool ArrowLocked => false;

    IReadOnlyList<HudRacer> Racers { get; }

    /// <summary>
    /// Ghosts being raced in a time trial, in race order. Empty for every other mode, and for a
    /// time trial with no ghost selected.
    /// </summary>
    IReadOnlyList<HudGhostStanding> Ghosts => [];

    // ── World-space data for overlays that draw outside the HUD skin ──────
    /// <summary>The client car's world position, when there is one.</summary>
    (float X, float Y, float Z)? ClientPosition { get; }

    float ClientHeading { get; }

    /// <summary>Track centre in world XZ, used to un-rotate the minimap.</summary>
    (float X, float Z) TrackCenter { get; }

    /// <summary>The checkpoint the client is currently heading for.</summary>
    (float X, float Z)? TargetCheckpoint { get; }

    /// <summary>All checkpoints in lap order, for drawing the minimap track.</summary>
    IReadOnlyList<(float X, float Z)> Checkpoints { get; }

    /// <summary>Racers with world positions, for the minimap and name tags.</summary>
    IReadOnlyList<HudRacerMarker> Markers { get; }

    /// <summary>Live camera view-projection, for projecting name tags onto the screen.</summary>
    System.Numerics.Matrix4x4 ViewProjection { get; }

    /// <summary>Stage surfaces projected into world XZ, in back-to-front drawing order.</summary>
    IReadOnlyList<MinimapPolygon> MapPolygons => [];
}

/// <summary>A colored stage surface in world XZ coordinates.</summary>
public readonly record struct MinimapPolygon(
    SafeInlineArray3<Vector2> Vertices,
    byte R,
    byte G,
    byte B
);

/// <summary>The side a racer is on, wherever the HUD shows that racer.</summary>
/// <param name="Name">The side, e.g. "Zombies".</param>
/// <param name="Member">One of its members, for the name tags; the side's name when null.</param>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public sealed record HudTeam(string Name, Color3 Color, string? Member = null);

/// <param name="LockSlot">
/// The digit that locks this racer, 1 through 10, or 0 for the client and for opponents past the
/// last key. Opponents are numbered in sidebar order.
/// </param>
public readonly record struct HudRacer(
    int Position,
    string Name,
    float Damage,
    bool IsClient,
    bool Wasted,
    int LockSlot = 0,
    int Frags = -1,
    Guid PlayerId = default,
    int AccountId = 0,
    bool Speaking = false,
    bool VoiceMutedByMe = false,
    bool ServerMuted = false,
    HudTeam? Team = null
);

/// <param name="Heading">World yaw in radians, the same angle <see cref="IHudData.ClientHeading"/> uses.</param>
/// <param name="FirstColor">The car's 1stColor as it currently renders, for a filled radar blip.</param>
/// <param name="SecondColor">The car's 2ndColor as it currently renders, for a radar blip's outline.</param>
public readonly record struct HudRacerMarker(
    string Name,
    float X,
    float Y,
    float Z,
    int Position,
    bool IsClient,
    bool Wasted,
    float Heading = 0,
    Color3? FirstColor = null,
    Color3? SecondColor = null,
    HudTeam? Team = null,
    bool Undead = false
);

/// <summary>
/// One ghost in a time trial. <paramref name="DeltaMilliseconds"/> is positive when the ghost is
/// ahead of the player at the player's latest checkpoint; null when no split is comparable yet.
/// </summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct HudGhostStanding(
    string Name,
    int Position,
    int TotalTicks,
    int? DeltaMilliseconds,
    bool Finished
);
