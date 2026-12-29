using System.Diagnostics;
using System.Reflection;
using NFMWorld.Server.SharedMemory;
using NFMWorldLibrary.Multiplayer;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Library.Test;

/// <summary>
/// Starts the real race worker (the game master executable) with the hostile plugin's server
/// gamemode and checks what the game master side sees.
/// </summary>
[TestClass]
public class RaceWorkerTests
{
    private const string Stage = "nfm1/1_introductory";

    private static readonly ServerSidePlayerInfo[] Players =
    [
        new() { Id = Guid.NewGuid(), PlayerName = "one", CarName = "nfmm/radical_one", Color = default },
        new() { Id = Guid.NewGuid(), PlayerName = "two", CarName = "nfmm/radical_one", Color = default },
    ];

    private static WorkerLaunch Launch()
    {
        var dll = typeof(RaceWorkerTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "RaceWorkerDll").Value!;
        Assert.IsTrue(File.Exists(dll), $"the race worker has to be built: {dll}");

        return new WorkerLaunch(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [dll]);
    }

    private static RaceWorkerHost StartWorker(
        string? misbehave = null,
        IWorkerSandbox? sandbox = null,
        string gamemode = "sandbox/hostile"
    )
    {
        var parameters = new Dictionary<string, string>();
        if (misbehave is not null)
            parameters["misbehave"] = misbehave;

        return RaceWorkerHost.Start(
            Launch(),
            sandbox ?? new UnsandboxedWorkerSandbox(new WorkerResourceLimits(512, 50, 128)),
            new WorkerInit
            {
                GamemodeId = gamemode,
                Parameters = parameters,
                StageName = Stage,
                Players = Players,
                SessionId = 1
            }
        );
    }

    /// <summary>Flushes and collects events until <paramref name="done"/> or the timeout.</summary>
    private static List<WorkerEvent> Collect(RaceWorkerHost host, TimeSpan timeout, Func<List<WorkerEvent>, bool>? done = null)
    {
        var events = new List<WorkerEvent>();
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < timeout)
        {
            host.Flush();
            while (host.TryDequeueEvents(out var batch))
                events.AddRange(batch.Items ?? []);

            Assert.IsNull(host.CheckHealth());

            if (done?.Invoke(events) == true)
                break;

            Thread.Sleep(50);
        }

        return events;
    }

    private static bool Contains(IEnumerable<WorkerEvent> events, byte[] payload)
        => events.Any(e => e.Kind == WorkerEventKind.Broadcast && e.Payload!.SequenceEqual(payload));

    [TestMethod]
    public void Worker_RelaysBroadcastsAttachStateAndFinish()
    {
        using var host = StartWorker();

        host.QueueAttach(7);
        host.QueueStartRace();
        host.SetPlayerFrame(Players[0].Id, new f64Vector3(42, 0, 0), false);
        host.QueueClientEvent(Guid.NewGuid(), [5, 6]);

        var events = Collect(host, TimeSpan.FromSeconds(10), e => e.Any(x => x.Kind == WorkerEventKind.Finished));

        var attach = events.FindIndex(e => e.Kind == WorkerEventKind.AttachState);
        var started = events.FindIndex(e => e.Kind == WorkerEventKind.RaceStarted);
        Assert.IsTrue(attach >= 0 && started > attach, "the baseline has to come before the start");
        Assert.AreEqual(7u, events[attach].ClientIndex);
        CollectionAssert.AreEqual(new byte[] { 9, 9 }, events[attach].Payload);

        Assert.IsTrue(Contains(events, [1, 2, 3]), "StartRace broadcast");
        Assert.IsTrue(Contains(events, [5, 6]), "the client event reaches the gamemode");
        Assert.IsTrue(Contains(events, [42]), "the relayed position reaches the gamemode");

        var finished = events.Single(e => e.Kind == WorkerEventKind.Finished);
        Assert.AreEqual(0, finished.Results!.Value.Standings.Length);
        Assert.AreEqual("sandbox/hostile", finished.Results!.Value.GamemodeId);
    }

    [TestMethod]
    public void UnknownGamemode_FailsToStartWithTheReason()
    {
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => StartWorker(gamemode: "sandbox/missing"));

        StringAssert.Contains(ex.Message, "sandbox/missing");
    }

    [TestMethod]
    public void PvpGamemode_StartsInsideTheInitBudget_AndRunsARace()
    {
        var watch = Stopwatch.StartNew();
        using var host = StartWorker(gamemode: "nfmm/pvp");
        Assert.IsLessThan(8000, watch.ElapsedMilliseconds, "start has to fit well inside the lobby's 15 s request timeout");

        host.QueueAttach(1);
        host.QueueStartRace();

        var events = Collect(host, TimeSpan.FromSeconds(10), e => e.Any(x => x.Kind == WorkerEventKind.RaceStarted));

        Assert.IsTrue(events.Any(e => e.Kind == WorkerEventKind.AttachState && e.ClientIndex == 1));
        Assert.IsTrue(events.Any(e => e.Kind == WorkerEventKind.RaceStarted));

        Collect(host, TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public void HandedOutCars_ReachTheGameMasterBeforeTheStart()
    {
        using var host = StartWorker(gamemode: "nfmm/zombie");
        host.QueueStartRace();

        var events = Collect(host, TimeSpan.FromSeconds(10), e => e.Any(x => x.Kind == WorkerEventKind.RaceStarted));

        var cars = events.Where(e => e.Kind == WorkerEventKind.PlayerCar).Select(e => e.Car!).ToArray();
        CollectionAssert.AreEquivalent(Players.Select(player => player.Id).ToArray(), cars.Select(car => car.PlayerId).ToArray());
        Assert.AreEqual(1, cars.Count(car => car.Modifiers.Health == 2), "one zombie");
        Assert.IsTrue(cars.All(car => car.CarName.StartsWith("nfmm/")));
    }

    [TestMethod]
    public void SpinningGamemode_IsDetectedAndKilled_WithoutBlockingTheCaller()
    {
        var host = StartWorker("spin");
        var pid = host.ProcessId;

        try
        {
            string? health = null;
            var watch = Stopwatch.StartNew();

            while (watch.Elapsed < TimeSpan.FromSeconds(8) && health is null)
            {
                var call = Stopwatch.StartNew();
                host.Flush();
                health = host.CheckHealth();
                Assert.IsLessThan(100, call.ElapsedMilliseconds, "the tick thread's calls must never wait on the worker");
                Thread.Sleep(50);
            }

            Assert.IsNotNull(health, "a worker that never finishes a tick has to be reported");
            StringAssert.Contains(health, "did not finish a tick");
        }
        finally
        {
            host.Terminate();
        }

        var gone = SpinWait.SpinUntil(() => !IsRunning(pid), TimeSpan.FromSeconds(5));
        Assert.IsTrue(gone, "the worker process has to be killed");
    }

    [TestMethod]
    public void ThrowingGamemode_DoesNotStopTheWorker()
    {
        using var host = StartWorker("throw");

        var ticks = new HashSet<uint>();
        var watch = Stopwatch.StartNew();

        while (watch.Elapsed < TimeSpan.FromSeconds(1.5))
        {
            host.Flush();
            while (host.TryDequeueEvents(out var batch))
                ticks.Add(batch.Tick);

            Assert.IsNull(host.CheckHealth());
            Thread.Sleep(50);
        }

        Assert.IsGreaterThanOrEqualTo(5, ticks.Count);
    }

    [TestMethod]
    public void FloodingGamemode_IsClampedByTheWorker()
    {
        using var host = StartWorker("flood");

        var perTick = new Dictionary<uint, (int Count, int Bytes)>();
        var watch = Stopwatch.StartNew();

        while (watch.Elapsed < TimeSpan.FromSeconds(1.5))
        {
            host.Flush();

            while (host.TryDequeueEvents(out var batch))
            {
                var broadcasts = (batch.Items ?? []).Where(i => i.Kind == WorkerEventKind.Broadcast).ToArray();
                perTick.TryGetValue(batch.Tick, out var seen);
                perTick[batch.Tick] = (seen.Count + broadcasts.Length, seen.Bytes + broadcasts.Sum(b => b.Payload!.Length));
            }

            Assert.IsNull(host.CheckHealth());
            Thread.Sleep(50);
        }

        Assert.IsTrue(perTick.Values.Any(t => t.Count == WorkerProtocolLimits.MaxBroadcastsPerTick), "the flood has to happen");
        Assert.IsTrue(perTick.Values.All(t => t.Count <= WorkerProtocolLimits.MaxBroadcastsPerTick));
        Assert.IsTrue(perTick.Values.All(t => t.Bytes <= WorkerProtocolLimits.MaxBroadcastBytesPerTick));
    }

    [TestMethod]
    public void AllocatingGamemode_CannotExceedTheHeapLimit()
    {
        var before = Process.GetCurrentProcess().WorkingSet64;
        using var host = StartWorker("alloc", new UnsandboxedWorkerSandbox(new WorkerResourceLimits(128, 50, 128)));

        var watch = Stopwatch.StartNew();

        while (watch.Elapsed < TimeSpan.FromSeconds(6))
        {
            host.Flush();

            while (host.TryDequeueEvents(out _))
            {
            }

            Assert.IsNull(host.CheckHealth());
            Thread.Sleep(50);
        }

        using var worker = Process.GetProcessById(host.ProcessId);
        Assert.IsLessThan(250L * 1024 * 1024, worker.WorkingSet64, "the worker's heap is capped under its limit");
        Assert.IsLessThan(
            100L * 1024 * 1024,
            Process.GetCurrentProcess().WorkingSet64 - before,
            "the caller does not pay for it"
        );
    }

    [TestMethod]
    public void CgroupSandbox_AppliesLimits()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/sys/fs/cgroup/cgroup.controllers"))
            Assert.Inconclusive("needs Linux with cgroup v2");

        CgroupV2Sandbox sandbox;

        try
        {
            sandbox = new CgroupV2Sandbox(new WorkerResourceLimits(128, 50, 128));
        }
        catch (InvalidOperationException ex)
        {
            Assert.Inconclusive($"the cgroup is not writable here: {ex.Message}");

            return;
        }

        string? groupPath;

        using (var host = StartWorker(sandbox: sandbox))
        {
            groupPath = Directory.GetDirectories(CgroupBase(), "race-*").Single();
            Assert.AreEqual((128L * 1024 * 1024).ToString(), File.ReadAllText(Path.Combine(groupPath, "memory.max")).Trim());
            Assert.AreEqual("50000 100000", File.ReadAllText(Path.Combine(groupPath, "cpu.max")).Trim());
            Assert.AreEqual("128", File.ReadAllText(Path.Combine(groupPath, "pids.max")).Trim());
            CollectionAssert.Contains(File.ReadAllLines(Path.Combine(groupPath, "cgroup.procs")), host.ProcessId.ToString());
        }

        Assert.IsTrue(SpinWait.SpinUntil(() => !Directory.Exists(groupPath), TimeSpan.FromSeconds(5)));
    }

    private static string CgroupBase()
    {
        var own = File.ReadLines("/proc/self/cgroup").First(l => l.StartsWith("0::", StringComparison.Ordinal));

        return Path.GetFullPath("/sys/fs/cgroup" + own[3..].Trim()) + "/";
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);

            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
