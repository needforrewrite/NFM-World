using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Rad;

[PluginVisible]
public enum PolyType
{
    Flat,
    Light,
    BrakeLight,
    ReverseLight,
    Finish,
    Fullbright,
    CGround, // SRC extension
    Glass,
    // Serialized separately, batched with Flat so glass still draws last.
    PaintedFlat,

    MaxValue = PaintedFlat
}
