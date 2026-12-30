using FixedMathSharp;
using TightPack;

namespace NFMWorldLibrary.Navigation;

[TightPackable(GenerateType.VersionTolerant)]
public partial class NavCacheData
{
    [TightPackOrder(0)] public string Key { get; set; } = "";
    [TightPackOrder(1)] public List<NavCacheCell> Cells { get; set; } = [];
    [TightPackOrder(2)] public List<NavCacheLaunch> Launches { get; set; } = [];

    /// <summary>One entry per checkpoint, in checkpoint order; empty in caches written before gate routes were stored.</summary>
    [TightPackOrder(3)]
    public List<NavCacheGateRoute> GateRoutes { get; set; } = [];

    [TightPackInclude, TightPackOrder(4)] internal List<AircheckBank>? Airchecks { get; set; }
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class NavCacheGateRoute
{
    [TightPackOrder(0)] public List<NavCachePoint> Points { get; set; } = [];
    [TightPackOrder(1)] public List<NavCacheGap> Gaps { get; set; } = [];
}

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
public partial class NavCachePoint
{
    [TightPackOrder(0)] public fix64 X { get; set; }
    [TightPackOrder(1)] public fix64 Y { get; set; }
    [TightPackOrder(2)] public fix64 Z { get; set; }
}

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
public partial class NavCacheGap
{
    [TightPackOrder(0)] public int From { get; set; }
    [TightPackOrder(1)] public int To { get; set; }
    [TightPackOrder(2)] public fix64 Ax { get; set; }
    [TightPackOrder(3)] public fix64 Az { get; set; }
    [TightPackOrder(4)] public fix64 Bx { get; set; }
    [TightPackOrder(5)] public fix64 Bz { get; set; }
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class NavCacheCell
{
    [TightPackOrder(0)] public int Cx { get; set; }
    [TightPackOrder(1)] public int Cz { get; set; }
    [TightPackOrder(2)] public List<NavCacheSupport> Supports { get; set; } = [];
}

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
public partial class NavCacheSupport
{
    [TightPackOrder(0)] public fix64 Y { get; set; }
    [TightPackOrder(1)] public int OwnerIndex { get; set; }
    [TightPackOrder(2)] public fix64 Grip { get; set; }
    [TightPackOrder(3)] public bool Blocked { get; set; }
    [TightPackOrder(4)] public double HazardPerSec { get; set; }
    [TightPackOrder(5)] public bool Bumpy { get; set; }
}

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
public partial class NavCacheLaunch
{
    [TightPackOrder(0)] public fix64 LipX { get; set; }
    [TightPackOrder(1)] public fix64 LipY { get; set; }
    [TightPackOrder(2)] public fix64 LipZ { get; set; }
    [TightPackOrder(3)] public fix64 LandX { get; set; }
    [TightPackOrder(4)] public fix64 LandY { get; set; }
    [TightPackOrder(5)] public fix64 LandZ { get; set; }
    [TightPackOrder(6)] public fix64 DirX { get; set; }
    [TightPackOrder(7)] public fix64 DirZ { get; set; }
    [TightPackOrder(8)] public int OwnerIndex { get; set; }
    [TightPackOrder(9)] public int LandingOwnerIndex { get; set; }
}
