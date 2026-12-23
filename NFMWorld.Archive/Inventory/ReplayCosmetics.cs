using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorld.Archive.Inventory;

public static class ReplayCosmetics
{
    /// <summary>
    /// The replay with its cosmetics cut down to what <paramref name="owned"/> allows, or null when
    /// nothing has to change.
    /// </summary>
    public static byte[]? Restrict(byte[] replay, IReadOnlyList<CosmeticItem> owned)
    {
        if (SavedTimeTrial.Load(replay) is not { Cosmetics: { } requested } loaded)
            return null;

        var restricted = CosmeticEntitlements.Restrict(requested, loaded.CarName, owned);

        if (TightPackSerializer.Serialize(requested).AsSpan().SequenceEqual(TightPackSerializer.Serialize(restricted)))
            return null;

        loaded.Cosmetics = restricted;

        return loaded.ToBytes();
    }
}
