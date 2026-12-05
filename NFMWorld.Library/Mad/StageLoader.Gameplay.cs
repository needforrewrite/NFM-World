using NFMWorldLibrary.Util;

namespace NFMWorldLibrary;

public partial class StageLoader
{
    /// <summary>
    /// Serialized members the simulation reads. <see cref="GameplayIdentity"/> hashes them, and
    /// <c>pieces</c> through each piece's own gameplay projection.
    /// </summary>
    internal static readonly string[] GameplayMembers =
    [
        nameof(nlaps), nameof(Sx), nameof(Sz), nameof(Ncx), nameof(Ncz), nameof(pieces), nameof(walls),
        nameof(maxr), nameof(maxl), nameof(maxt), nameof(maxb), nameof(Aerial), nameof(Physics),
        nameof(wallDefs), nameof(Starts), nameof(WallCentres)
    ];

    /// <summary>
    /// Serialized members that never reach the simulation, each with how to neutralise it. A new
    /// member must be placed in one list or the other (see <c>GameplayIdentityTests</c>); leaving it
    /// out of both is a test failure, and listing it here is a promise that a time trial does not
    /// care what it holds.
    /// </summary>
    internal static readonly (string Name, Action<StageLoader, StageLoader> Reset)[] CosmeticMembers =
    [
        (nameof(Path), (s, b) => s.Path = b.Path),
        (nameof(musicPath), (s, b) => s.musicPath = b.musicPath),
        (nameof(remasteredMusicPath), (s, b) => s.remasteredMusicPath = b.remasteredMusicPath),
        (nameof(musicFreqMul), (s, b) => s.musicFreqMul = b.musicFreqMul),
        (nameof(musicTempoMul), (s, b) => s.musicTempoMul = b.musicTempoMul),
        (nameof(Name), (s, b) => s.Name = b.Name),
        (nameof(indexOffset), (s, b) => s.indexOffset = b.indexOffset),
        (nameof(CloudCoverage), (s, b) => s.CloudCoverage = b.CloudCoverage),
        (nameof(FogDensity), (s, b) => s.FogDensity = b.FogDensity),
        (nameof(FadeFrom), (s, b) => s.FadeFrom = b.FadeFrom),
        (nameof(LightsOn), (s, b) => s.LightsOn = b.LightsOn),
        (nameof(DrawMountains), (s, b) => s.DrawMountains = b.DrawMountains),
        (nameof(MountainSeed), (s, b) => s.MountainSeed = b.MountainSeed),
        (nameof(MountainCoverage), (s, b) => s.MountainCoverage = b.MountainCoverage),
        (nameof(LightDirection), (s, b) => s.LightDirection = b.LightDirection),
        (nameof(EnvironmentInstructions), (s, b) => s.EnvironmentInstructions = b.EnvironmentInstructions),
        (nameof(DrawPolys), (s, b) => s.DrawPolys = b.DrawPolys),
        (nameof(DrawClouds), (s, b) => s.DrawClouds = b.DrawClouds),
        (nameof(unknownParameters), (s, b) => s.unknownParameters = b.unknownParameters),
        (nameof(DrawStars), (s, b) => s.DrawStars = b.DrawStars),
        (nameof(Pulse), (s, b) => s.Pulse = b.Pulse),
        (nameof(FlameColors), (s, b) => s.FlameColors = b.FlameColors),
        (nameof(Description), (s, b) => s.Description = b.Description),
        (nameof(RainEnabled), (s, b) => s.RainEnabled = b.RainEnabled),
        (nameof(SnowColor), (s, b) => s.SnowColor = b.SnowColor),
        (nameof(RainColor), (s, b) => s.RainColor = b.RainColor)
    ];

    /// <summary>
    /// A copy holding only what the simulation reads. Every cosmetic member is reset to a fresh
    /// stage's value, so the copy is the same whichever stage-file spelling or archive revision
    /// produced the original. <c>pieces</c> is emptied: pieces are projected one by one.
    /// </summary>
    internal StageLoader GameplayShell()
    {
        var copy = (StageLoader)MemberwiseClone();
        var blank = new StageLoader();

        foreach (var (_, reset) in CosmeticMembers)
            reset(copy, blank);

        // The guidance arrow is HUD only.
        copy.Physics = Physics with { NoArrow = false };
        copy.pieces = [];

        return copy;
    }
}
