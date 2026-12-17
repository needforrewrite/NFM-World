using TightPack;

namespace NFMWorldLibrary.Multiplayer.HttpMessages;

[TightPackable]
public partial struct Lobby2RaceServer_VoiceMute
{
    [TightPackOrder(0)] public required Guid MatchKey { get; set; }
    [TightPackOrder(1)] public Guid PlayerId { get; set; }
    [TightPackOrder(2)] public bool Muted { get; set; }
}
