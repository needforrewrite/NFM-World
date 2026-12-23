using TightPack;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>Something notable a car did in a race. Reported to the archive by name.</summary>
public enum RaceFeat : byte
{
    /// <summary>Landed a stunt of the best tier.</summary>
    SuperStar,

    /// <summary>Landed five stunts in a row that each left the power at 90% or more.</summary>
    PowerStreak,

    /// <summary>Bounced ten times in the air without landing.</summary>
    BounceChain,

    /// <summary>Got fixed at 95% damage or more.</summary>
    CloseFix,

    /// <summary>Got back in the race after being wasted.</summary>
    Revived,

    /// <summary>Wasted an undamaged opponent with one hit.</summary>
    Assassination,

    /// <summary>Knocked an opponent over the stage's boundary.</summary>
    Launch,

    /// <summary>Dealt one opponent 150% of its health.</summary>
    Overkill,

    /// <summary>Wasted the last car of the race.</summary>
    FinalKill,

    /// <summary>Was never damaged.</summary>
    Undamaged,

    /// <summary>Ended the race alive at 95% damage or more.</summary>
    NearlyWasted
}

[TightPackable]
public readonly partial record struct RaceFeatCount(
    [property: TightPackOrder(0)] RaceFeat Feat,
    [property: TightPackOrder(1)] int Count
);
