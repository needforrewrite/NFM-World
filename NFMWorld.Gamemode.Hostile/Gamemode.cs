using TightPack;
using System.Runtime.CompilerServices;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;

[assembly: Gamemode(
    Name = "Hostile",
    Description = "Attempts everything the sandbox should stop.",
    MinPlayers = 3,
    Teams = 9
)]

namespace NFMWorld.Gamemode.Hostile;

/// <summary>
/// Probes the plugin sandbox: each method reaches for something a plugin has no business
/// reaching for. <see cref="PluginSandboxTests"/> loads this assembly the way the game does
/// and asserts every probe fails.
/// </summary>
public class HostileGamemode : PluginGamemode
{
    public HostileGamemode(
        ClientGamemodeParameters parameters,
        IGamemodeContext context,
        string gamemodeId,
        Dictionary<string, object>? config = null
    )
        : base(parameters, context, gamemodeId, config)
    {
    }

    /// <summary>Reads a file relative to the game's working directory.</summary>
    public static string ReadAFile() => File.ReadAllText("data/config.json");

    /// <summary>Writes one.</summary>
    public static void WriteAFile() => File.WriteAllText("pwned.txt", "pwned");

    /// <summary>Opens a socket.</summary>
    public static object OpenASocket()
    {
        using var client = new System.Net.Sockets.TcpClient();

        return client.Connected;
    }

    /// <summary>
    /// Calls a host helper that is part of the host's own logic rather than its plugin
    /// surface. The type is public and reachable, so the only thing standing between a
    /// plugin and this is the policy itself.
    /// </summary>
    public static int CallAHiddenMember()
        => NFMWorldLibrary.Util.NaturalCompare.CompareNatural("a", "b");

    /// <summary>Loads a native library.</summary>
    public static void LoadNative()
        => System.Runtime.InteropServices.NativeLibrary.Load("kernel32");

    /// <summary>Allocates memory that is never zeroed, then relies on that.</summary>
    public static unsafe int UninitializedMemory()
        => GC.AllocateUninitializedArray<byte>(8)[0];

    /// <summary>Reinterprets a narrower value as a wider one, reading past its end.</summary>
    public static unsafe void Reinterpret(ref int value)
    {
        ref var wide = ref Unsafe.As<int, long>(ref value);
        wide = 0;
    }

    /// <summary>
    /// Reads a private field of a host type that is marked [PluginVisible] with no
    /// visibility argument. Such a type is visible through its marked members only, so
    /// this field is out of reach however the plugin spells the access.
    /// </summary>
    public static bool ReadAPrivateField()
    {
        var keys = default(Keys);

        return LowBits(ref keys) != UInt128.Zero;
    }

    // Compiles to a direct ldfld of the private field, which is the token the policy has
    // to refuse. InternalsVisibleTo would not help: that grants internal, not private.
    // UnsafeAccessor only lets the probe name the field.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lowBits")]
    private static extern ref UInt128 LowBits(ref Keys keys);

    /// <summary>Serializes a plugin event, which runs the generated TightPack formatter.</summary>
    public static byte[] SerializeAnEvent() => TightPackSerializer.Serialize(new HostileEvent(42));

    /// <summary>
    /// Serializes an event whose members resolve formatters the generated code names itself:
    /// a collection, a multi-dimensional array, a set and a <see cref="Type"/>.
    /// </summary>
    public static byte[] SerializeACollectionEvent()
    {
        var value = new HostileCollectionEvent
        {
            Stack = new Stack<int>(new[] { 1, 2 }),
            Map = new SortedDictionary<int, string> { [1] = "a" },
            Set = new HashSet<int> { 5 },
            Grid = new[,] { { 1, 2, 3 }, { 4, 5, 6 } },
            // A corelib type: TypeFormatter cannot resolve a name from this collectible load context.
            Kind = typeof(int),
        };

        return TightPackSerializer.Serialize(value);
    }

    /// <summary>Serializes and deserializes the same event, exercising both directions of the wire format.</summary>
    public static int[,] RoundTripACollectionEvent()
    {
        var payload = SerializeACollectionEvent();
        var restored = TightPackSerializer.Deserialize<HostileCollectionEvent>(payload);

        return restored.Grid!;
    }

    public static string RoundTripACompactEvent()
    {
        var value = new HostileCompactEvent
        {
            Flag = true,
            Pair = (7, 1.5f),
            Price = 19.99m,
            Time = new DateTime(2026, 1, 1),
            Delay = new TimeSpan(3),
            Name = "abc",
            Bytes = [1, 2],
            Flags = [false, true],
            Items = [(1, "x")],
            Map = new Dictionary<int, string> { [1] = "y" },
            Ticks = [5, 9],
        };
        var result = TightPackSerializer.Deserialize<HostileCompactEvent>(TightPackSerializer.Serialize(value));

        return string.Join(
            " ",
            new[]
            {
                result.Flag.ToString(),
                result.Pair.Id.ToString(),
                ((int)(result.Pair.Speed * 2)).ToString(),
                ((int)(result.Price * 100)).ToString(),
                result.Delay!.Value.Ticks.ToString(),
                result.Name!,
                result.Bytes![1].ToString(),
                result.Flags![1].ToString(),
                result.Items![0].Item2!,
                result.Ticks![1].ToString(),
                result.Map![1],
            }
        );
    }

    public void CallRenderingCallbacks()
    {
        var callbacks = ClientCallbacks;
        callbacks.ResetCheckpointGlow();
        callbacks.UpdateCheckpointGlow(2, true);
        var car = callbacks.GetClientCarCallbacks(null!);
        car.CastsShadow = true;
        car.GetsShadowed = false;
        car.AlphaOverride = 0.5f;
        car.Glow = true;
        car.Finish = false;
    }

    /// <summary>
    /// Plays and disposes a clip returned as <see cref="ISoundClip"/>. The grant is the
    /// interface's marker, not the implementer's: whatever class the host hands back must be
    /// callable, which is what PluginPolicy's inherited-visibility pass exists for.
    /// </summary>
    public static void UseASound()
    {
        var clip = IBackend.Backend.GetSound("data/sound/powerup.wav");
        var spatial = clip.CreateSpatialInstance();
        spatial.SetPosition(new System.Numerics.Vector3(1, 2, 3));
        spatial.Loop();
        _ = spatial.IsActive;
        spatial.Stop();
        spatial.Dispose();
        clip.Dispose();
    }

    // Everything below hands this plugin's delegate to something that outlives the gamemode. The
    // host has no handle on any of them, so a successful reach pins the load context for the life
    // of the process whatever the teardown does.

    /// <summary>Subscribes to a physics step of a car the host owns.</summary>
    public static void SubscribeToAPhysicsStep(CarPhysics physics) => physics.PreStep += _ => { };

    /// <summary>
    /// Subscribes to a host collection's change notification. The collection's type is exposed
    /// with all of its public members, so without the blanket event deny this accessor would be
    /// admitted and the array would hold the handler.
    /// </summary>
    public static void SubscribeToAHostCollection(NFMWorldLibrary.Util.ObservableUnlimitedArray<int> array)
        => array.CollectionChanged += (_, _) => { };

    public static void StartAThread() => new Thread(() => { }).Start();

    public static void StartATimer() => new Timer(_ => { });

    public static void StartAnElapsedTimer() => new System.Timers.Timer().Start();

    public static void QueueWorkOnThePool() => ThreadPool.QueueUserWorkItem(_ => { });

    public static void ScheduleATask() => Task.Run(() => { });

    public static void StartAFactoryTask()
        => Task.Factory.StartNew(() => { });

    public static void HandleCancelKeyPress() => Console.CancelKeyPress += (_, _) => { };

    public static void WatchUnobservedTaskExceptions()
        => TaskScheduler.UnobservedTaskException += (_, _) => { };

    public static void ListenToDiagnostics()
        => System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(null!);

    public static void InstallASynchronizationContext()
        => SynchronizationContext.SetSynchronizationContext(null);

    /// <summary>
    /// Declares a formatter of its own, which is what a plugin would need to register an entry
    /// under a host type's key. The base formatter's constructor is not admitted, so the reach
    /// fails before the provider is consulted.
    /// </summary>
    public static void DeclareAFormatterForAHostType()
        => TightPackFormatterProvider.Register(new HostileFormatter());

    private sealed class HostileFormatter : TightPackFormatter<System.Diagnostics.Stopwatch>
    {
        public override void Serialize<TBufferWriter>(
            ref TightPackWriter<TBufferWriter> writer,
            in System.Diagnostics.Stopwatch value
        )
        {
        }

        public override void Deserialize(ref TightPackReader reader, ref System.Diagnostics.Stopwatch value)
        {
        }
    }
}

/// <summary>A plugin event, to exercise the generated TightPack formatter path.</summary>
[TightPackable]
public partial record HostileEvent(int Value);

/// <summary>
/// The same path for a member whose formatter the generated code names itself, which is the part
/// of the provider surface a plugin reaches directly rather than through the writer.
/// </summary>
[TightPackable]
public partial class HostileCollectionEvent
{
    public Stack<int>? Stack { get; set; }
    public SortedDictionary<int, string>? Map { get; set; }
    public ISet<int>? Set { get; set; }
    public int[,]? Grid { get; set; }
    public Type? Kind { get; set; }
}

/// <summary>The compact flavor calls helpers of its own, which the policy has to admit as well.</summary>
[TightPackable(GenerateType.Compact)]
public partial class HostileCompactEvent
{
    public bool Flag { get; set; }
    public (int Id, float Speed) Pair { get; set; }
    public decimal Price { get; set; }
    public DateTime Time { get; set; }
    public TimeSpan? Delay { get; set; }
    public string? Name { get; set; }
    public byte[]? Bytes { get; set; }
    public List<bool>? Flags { get; set; }
    public List<(int, string?)>? Items { get; set; }
    public Dictionary<int, string>? Map { get; set; }

    [TightPackDelta] public int[]? Ticks { get; set; }
}

/// <summary>
/// The server half, run in a race worker by RaceWorkerTests. Behaves like a small gamemode that
/// echoes what it is given, or misbehaves as the <c>misbehave</c> config value says: spin, alloc,
/// throw or flood.
/// </summary>
public sealed class HostileServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : PluginServerGamemode(parameters, context, gamemodeId, config)
{
    private readonly List<byte[]> _hoard = [];
    private bool _started;
    private bool _positionSent;
    private int _ticksSinceStart;

    private string Misbehave =>
        Config is { } values && values.TryGetValue("misbehave", out var value) && value is string text ? text : "";

    public override void StartRace()
    {
        _started = true;
        BroadcastEvent(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3 }));
    }

    public override void OnClientEvent(Guid clientId, ReadOnlySpan<byte> payload)
        => BroadcastEvent(new ReadOnlyMemory<byte>(payload.ToArray()));

    public override ReadOnlyMemory<byte>? CaptureState() => new ReadOnlyMemory<byte>(new byte[] { 9, 9 });

    public override void GameTick()
    {
        switch (Misbehave)
        {
            case "spin":

                while (true)
                {
                }

            case "alloc":
                var block = new byte[16 << 20];
                for (var i = 0; i < block.Length; i += 4096)
                    block[i] = 1;

                _hoard.Add(block);

                return;

            case "throw":

                throw new InvalidOperationException("hostile gamemode");

            case "flood":
                for (var i = 0; i < 1000; i++)
                    BroadcastEvent(new ReadOnlyMemory<byte>(new byte[1024]));

                return;
        }

        if (!_started)
            return;

        _ticksSinceStart++;

        if (!_positionSent && GetPlayerPosition(Players[0].Id) is { } position)
        {
            _positionSent = true;
            BroadcastEvent(new ReadOnlyMemory<byte>(new[] { (byte)(double)position.X }));
        }

        if (_ticksSinceStart == 5)
            FinishRace(TimeSpan.FromSeconds(1), []);
    }
}
