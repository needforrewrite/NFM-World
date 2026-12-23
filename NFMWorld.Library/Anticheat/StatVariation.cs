namespace NFMWorldLibrary.Anticheat;

/// <summary>
/// Changes a car's stats slightly from a server-issued seed, so inputs recorded or computed for
/// one run do not reproduce it in another. Integer stats are left alone: the change rounds away.
/// </summary>
public static class StatVariation
{
    /// <summary>
    /// Largest change, in parts per 100 million: 0.01%. Part of the replay format. Measured over 10 stock
    /// recordings with 100 seeds each: 0.001% left 16% of the playbacks finishing, this leaves 0.1%.
    /// </summary>
    private const int MaxParts = 10_000;

    public static CarStats Apply(CarStats stats, int seed)
    {
        var acelf = stats.Acelf;

        return stats with
        {
            Acelf = new f64Vector3(Vary(acelf.X, seed, 0), Vary(acelf.Y, seed, 1), Vary(acelf.Z, seed, 2)),
            Airs = Vary(stats.Airs, seed, 3),
            Grip = Vary(stats.Grip, seed, 4),
            Bounce = Vary(stats.Bounce, seed, 5),
            Simag = Vary(stats.Simag, seed, 6),
            Moment = Vary(stats.Moment, seed, 7),
            Comprad = Vary(stats.Comprad, seed, 8),
            Push = Vary(stats.Push, seed, 9),
            Revpush = Vary(stats.Revpush, seed, 10),
            Dammult = Vary(stats.Dammult, seed, 11),
            Dishandle = Vary(stats.Dishandle, seed, 12),
            Outdam = Vary(stats.Outdam, seed, 13),
            Turn = Vary(stats.Turn, seed, 14),
            RoadGrip = Vary(stats.RoadGrip, seed, 15),
            OffRoadGrip = Vary(stats.OffRoadGrip, seed, 16),
            OffTrackGrip = Vary(stats.OffTrackGrip, seed, 17)
        };
    }

    private static fix64? Vary(fix64? value, int seed, int field) => value is { } v ? Vary(v, seed, field) : null;

    // The field numbers are part of the replay format: renumbering one desyncs every seeded replay.
    private static fix64 Vary(fix64 value, int seed, int field)
    {
        const ulong range = 2 * MaxParts + 1;
        var parts = (long)(Mix(((ulong)(uint)seed << 32) | (uint)field) % range) - MaxParts;

        return fix64.FromRaw((long)(value.rawValue + (Int128)value.rawValue * parts / 100_000_000));
    }

    // splitmix64
    private static ulong Mix(ulong x)
    {
        x += 0x9E37_79B9_7F4A_7C15;
        x = (x ^ (x >> 30)) * 0xBF58_476D_1CE4_E5B9;
        x = (x ^ (x >> 27)) * 0x94D0_49BB_1331_11EB;

        return x ^ (x >> 31);
    }
}
