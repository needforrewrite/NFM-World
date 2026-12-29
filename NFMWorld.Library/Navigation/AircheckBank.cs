using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Rad;
using NFMWorld.PhysicsFS;
using TightPack;

namespace NFMWorldLibrary.Navigation;

[TightPackable]
internal sealed partial class AircheckBank
{
    public string Key = "";
    public Dictionary<string, AirLinkResult> Results = new();

    private static List<NavigationDriver.LaunchCandidate> Lanes(BackendStage stage)
    {
        var lanes = new List<NavigationDriver.LaunchCandidate>();

        for (var g = 0; g < stage.Checkpoints.Count; g++)
        {
            var gate = stage.Checkpoints[g].Position;

            if (World.Ground - gate.Y <= 1200)
                continue;

            foreach (var lane in stage.Navigation.ComputeLaunchCandidates())
            {
                if (!NavigationDriver.ServesGate(stage, lane, g))
                    continue;
                var along = (double)(gate.X - lane.Lip.X) * (double)lane.DX
                            + (double)(gate.Z - lane.Lip.Z) * (double)lane.DZ;
                if (along <= 12000 && !lanes.Contains(lane))
                    lanes.Add(lane);
            }
        }

        return lanes;
    }

    /// <summary>Simulates every shipped car, starting from the results already in <paramref name="known"/>.</summary>
    internal static List<AircheckBank>? Bake(BackendStage stage, List<AircheckBank>? known = null)
    {
        var lanes = Lanes(stage);

        if (lanes.Count == 0)
            return null;
        var stageKey = GameplayIdentity.Stage(stage.StageLoader);
        var banks = new List<AircheckBank>();

        foreach (var (collection, models) in BackendGameSparker.cars.OrderBy(c => c.Key))
        {
            if (collection == Collection.User)
                continue;

            foreach (var model in models)
            {
                if (model is null || !BackendCar.IsDrivable(model))
                    continue;
                var key = Identity(stageKey, stage.Navigation.AirModelKey(model));

                if (banks.Any(b => b.Key == key))
                    continue;
                var bank = known?.Find(b => b.Key == key) ?? new AircheckBank { Key = key };
                bank.Fill(stage, new BackendCar(model, 99, 0, 0, false), lanes);
                banks.Add(bank);
            }
        }

        return banks;
    }

    private static string Identity(string stage, string model)
        => $"{StockNavigation.Version}-{stage}-{model}";

    internal static void Prepare(BackendStage stage, IEnumerable<BackendCar> cars, VirtualFS? storage = null)
    {
        var lanes = Lanes(stage);

        if (lanes.Count == 0)
            return;
        var nav = stage.Navigation;
        var stageKey = GameplayIdentity.Stage(stage.StageLoader);
        var seen = new HashSet<string>();
        storage ??= TheVFS.VFS;

        foreach (var car in cars)
        {
            var key = Identity(stageKey, nav.AirModelKey(car.Rad));

            if (!seen.Add(key))
                continue;
            var path = $"cache/airchecks/{key}.bin";
            var persistent = nav.Revision == 0 && storage.WriteRoot != null;
            var bank = nav.BakedAirchecks?.FirstOrDefault(b => b?.Key == key);
            if (bank is null && persistent)
                bank = Read(storage, path, key);
            if (bank?.Results is null)
                bank = new AircheckBank { Key = key };

            if (!bank.Fill(stage, car, lanes) || !persistent)
                continue;

            try
            {
                storage.WriteAllBytesAtomic(path, TightPackSerializer.Serialize(bank));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read-only installation can still use the in-memory results.
            }
        }
    }

    /// <summary>Loads the results a stage was packaged with for every shipped car, without simulating any.</summary>
    internal static void LoadBaked(BackendStage stage)
    {
        var nav = stage.Navigation;

        if (nav.BakedAirchecks is not { Count: > 0 } banks
            || !BackendGameSparker.cars.TryGetValue(Collection.NFMM, out var models)
            || Lanes(stage) is not { Count: > 0 } lanes)
            return;
        var stageKey = GameplayIdentity.Stage(stage.StageLoader);

        foreach (var model in models)
        {
            if (model is null || !BackendCar.IsDrivable(model))
                continue;
            var key = Identity(stageKey, nav.AirModelKey(model));
            if (banks.Find(bank => bank?.Key == key) is { Results: not null } known)
                known.Fill(stage, new BackendCar(model, 99, 0, 0, false), lanes, simulate: false);
        }
    }

    private static AircheckBank? Read(VirtualFS storage, string path, string key)
    {
        try
        {
            if (!storage.FileExists(path))
                return null;
            var bank = TightPackSerializer.Deserialize<AircheckBank>(storage.ReadAllBytes(path));

            return bank?.Key == key ? bank : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TightPackSerializationException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private bool Fill(
        BackendStage stage,
        BackendCar car,
        List<NavigationDriver.LaunchCandidate> lanes,
        bool simulate = true
    )
    {
        var changed = false;

        foreach (var lane in lanes)

            for (var power = 95; power >= 60; power -= 5)
            {
                var key = NavigationProbe.JumpKey(stage, car, lane.Lip, lane, power);

                if (stage.Navigation.AirCache.ContainsKey(key))
                    continue;

                var savedKey = key.ToString();

                if (Results.TryGetValue(savedKey, out var result)
                    && result is { Arc: not null, Path: not null, PathSpeed: not null }
                    && (!result.Success || (double.IsFinite(result.Hi) && result.Lo > 0 && result.Lo <= result.Hi)))
                {
                    NavigationProbe.StoreCachedJump(stage, key, result);

                    continue;
                }

                if (!simulate)
                    continue;

                var session = new NavigationProbe.VJumpSession(stage, car, lane.Lip, lane, power);
                session.Advance(int.MaxValue);
                Results[savedKey] = session.Result;
                changed = true;
            }

        return changed;
    }
}
