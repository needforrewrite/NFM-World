using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using TightPack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Anticheat;
using NFMWorld.Sentry;

namespace NFMWorldLibrary;

[TightPackable(GenerateType.VersionTolerant)]
[TightPackAllowSerialize]
[PluginVisible]
public partial record struct CarStats
{
    private readonly MaskedInt _switsX, _switsY, _switsZ;
    private readonly MaskedFixed _acelfX, _acelfY, _acelfZ;
    private readonly MaskedInt _handb;
    private readonly MaskedFixed _airs;
    private readonly MaskedInt _airc;
    private readonly MaskedInt _deprecatedTurn;
    private readonly MaskedFixed _grip;
    private readonly MaskedFixed _bounce;
    private readonly MaskedFixed _simag;
    private readonly MaskedFixed _moment;
    private readonly MaskedFixed _comprad;
    private readonly MaskedFixed _push;
    private readonly MaskedFixed _revpush;
    private readonly MaskedInt _lift;
    private readonly MaskedInt _revlift;
    private readonly MaskedInt _powerloss;
    private readonly MaskedInt _flipy;
    private readonly MaskedInt _msquash;
    private readonly MaskedInt _clrad;
    private readonly MaskedFixed _dammult;
    private readonly MaskedInt _maxmag;
    private readonly MaskedFixed _dishandle;
    private readonly MaskedFixed _outdam;
    private MaskedInt _turnRadius;
    private MaskedFixed? _roadGrip;
    private MaskedFixed? _offRoadGrip;
    private MaskedFixed? _offTrackGrip;
    private readonly MaskedFixed _turn;

    [JsonPropertyName("swits"), PluginVisible, TightPackOrder(0), AffectsGameplay]
    public Int3 Swits
    {
        get => new(_switsX, _switsY, _switsZ);
        init => (_switsX, _switsY, _switsZ) = (value.X, value.Y, value.Z);
    }

    [JsonPropertyName("acelf"), PluginVisible, TightPackOrder(1), AffectsGameplay]
    public f64Vector3 Acelf
    {
        get => new(_acelfX, _acelfY, _acelfZ);
        init => (_acelfX, _acelfY, _acelfZ) = (value.X, value.Y, value.Z);
    }

    [JsonPropertyName("handb"), PluginVisible, TightPackOrder(2), AffectsGameplay]
    public int Handb
    {
        get => _handb;
        init => _handb = value;
    }

    [JsonPropertyName("airs"), PluginVisible, TightPackOrder(3), AffectsGameplay]
    public fix64 Airs
    {
        get => _airs;
        init => _airs = value;
    }

    [JsonPropertyName("airc"), PluginVisible, TightPackOrder(4), AffectsGameplay]
    public int Airc
    {
        get => _airc;
        init => _airc = value;
    }

    // ReSharper disable once InconsistentNaming
    [JsonIgnore, TightPackOrder(5), AffectsGameplay]
    public int _deprecated_Turn
    {
        get => _deprecatedTurn;
        init => _deprecatedTurn = value;
    }

    [JsonPropertyName("grip"), PluginVisible, TightPackOrder(6), AffectsGameplay]
    public fix64 Grip
    {
        get => _grip;
        init => _grip = value;
    }

    [JsonPropertyName("bounce"), PluginVisible, TightPackOrder(7), AffectsGameplay]
    public fix64 Bounce
    {
        get => _bounce;
        init => _bounce = value;
    }

    [JsonPropertyName("simag"), PluginVisible, TightPackOrder(8), AffectsGameplay]
    public fix64 Simag
    {
        get => _simag;
        init => _simag = value;
    }

    [JsonPropertyName("moment"), PluginVisible, TightPackOrder(9), AffectsGameplay]
    public fix64 Moment
    {
        get => _moment;
        init => _moment = value;
    }

    [JsonPropertyName("comprad"), PluginVisible, TightPackOrder(10), AffectsGameplay]
    public fix64 Comprad
    {
        get => _comprad;
        init => _comprad = value;
    }

    [JsonPropertyName("push"), PluginVisible, TightPackOrder(11), AffectsGameplay]
    public fix64 Push
    {
        get => _push;
        init => _push = value;
    }

    [JsonPropertyName("revpush"), PluginVisible, TightPackOrder(12), AffectsGameplay]
    public fix64 Revpush
    {
        get => _revpush;
        init => _revpush = value;
    }

    [JsonPropertyName("lift"), PluginVisible, TightPackOrder(13), AffectsGameplay]
    public int Lift
    {
        get => _lift;
        init => _lift = value;
    }

    [JsonPropertyName("revlift"), PluginVisible, TightPackOrder(14), AffectsGameplay]
    public int Revlift
    {
        get => _revlift;
        init => _revlift = value;
    }

    [JsonPropertyName("powerloss"), PluginVisible, TightPackOrder(15), AffectsGameplay]
    public int Powerloss
    {
        get => _powerloss;
        init => _powerloss = value;
    }

    [JsonPropertyName("flipy"), PluginVisible, TightPackOrder(16), AffectsGameplay]
    public int Flipy
    {
        get => _flipy;
        init => _flipy = value;
    }

    [JsonPropertyName("msquash"), PluginVisible, TightPackOrder(17), AffectsGameplay]
    public int Msquash
    {
        get => _msquash;
        init => _msquash = value;
    }

    [JsonPropertyName("clrad"), PluginVisible, TightPackOrder(18), AffectsGameplay]
    public int Clrad
    {
        get => _clrad;
        init => _clrad = value;
    }

    [JsonPropertyName("dammult"), PluginVisible, TightPackOrder(19), AffectsGameplay]
    public fix64 Dammult
    {
        get => _dammult;
        init => _dammult = value;
    }

    [JsonPropertyName("maxmag"), PluginVisible, TightPackOrder(20), AffectsGameplay]
    public int Maxmag
    {
        get => _maxmag;
        init => _maxmag = value;
    }

    [JsonPropertyName("dishandle"), PluginVisible, TightPackOrder(21), AffectsGameplay]
    public fix64 Dishandle
    {
        get => _dishandle;
        init => _dishandle = value;
    }

    [JsonPropertyName("outdam"), PluginVisible, TightPackOrder(22), AffectsGameplay]
    public fix64 Outdam
    {
        get => _outdam;
        init => _outdam = value;
    }

    [JsonPropertyName("name"), PluginVisible, TightPackOrder(23), NoGameplayEffect]
    public string Name { get; init; }

    [JsonPropertyName("enginsignature"), PluginVisible, TightPackOrder(24), NoGameplayEffect]
    public sbyte Enginsignature { get; init; }

    [JsonPropertyName("turnradius"), PluginVisible, TightPackOrder(25), AffectsGameplay]
    public int TurnRadius
    {
        get => _turnRadius;
        set => _turnRadius = value;
    }

    [JsonPropertyName("roadgrip"), PluginVisible, TightPackOrder(26), AffectsGameplay]
    public fix64? RoadGrip
    {
        get => _roadGrip;
        set => _roadGrip = value;
    }

    [JsonPropertyName("offroadgrip"), PluginVisible, TightPackOrder(27), AffectsGameplay]
    public fix64? OffRoadGrip
    {
        get => _offRoadGrip;
        set => _offRoadGrip = value;
    }

    [JsonPropertyName("offtrackgrip"), PluginVisible, TightPackOrder(28), AffectsGameplay]
    public fix64? OffTrackGrip
    {
        get => _offTrackGrip;
        set => _offTrackGrip = value;
    }

    [JsonPropertyName("turn"), PluginVisible, TightPackOrder(29), AffectsGameplay]
    public fix64 Turn
    {
        get => _turn;
        init => _turn = value;
    }

    [JsonPropertyName("class"), PluginVisible, TightPackOrder(30), NoGameplayEffect]
    public string? Class { get; init; }

    [JsonPropertyName("hasMaxmag"), TightPackOrder(31), AffectsGameplay]
    public bool HasMaxmag { get; init; }

    /// <summary>
    /// Tornado Shark stats, used as a fallback if a car has incomplete or invalid stats in the rad file.
    /// </summary>
    public static CarStats Default = new(
        new Int3(50, 185, 282),
        new f64Vector3((fix64)11.0f, (fix64)5.0f, (fix64)3.0f),
        7,
        (fix64)1.0f,
        70,
        6,
        (fix64)20.0f,
        (fix64)1.2f,
        (fix64)0.9f,
        (fix64)1.3f,
        (fix64)0.5f,
        2,
        2,
        0,
        0,
        2500000,
        -50,
        7,
        3300,
        (fix64)0.75f,
        7600,
        (fix64)0.65f,
        (fix64)0.68f,
        "Tornado Shark"
    );

    public CarStats() : this(null)
    {
    }

    [TightPackConstructor]
    public CarStats(
        Int3? Swits = null,
        f64Vector3? Acelf = null,
        int Handb = int.MinValue,
        fix64? Airs = null,
        int Airc = int.MinValue,
        fix64? Turn = null,
        fix64? Grip = null,
        fix64? Bounce = null,
        fix64? Simag = null,
        fix64? Moment = null,
        fix64? Comprad = null,
        fix64? Push = null,
        fix64? Revpush = null,
        int Lift = int.MinValue,
        int Revlift = int.MinValue,
        int Powerloss = int.MinValue,
        int Flipy = -100,
        int Msquash = int.MinValue,
        int Clrad = int.MinValue,
        fix64? Dammult = null,
        int Maxmag = 7,
        fix64? Dishandle = null,
        fix64? Outdam = null,
        string Name = "hogan rewish",
        sbyte Enginsignature = 0,
        int TurnRadius = 36,
        fix64? RoadGrip = null,
        fix64? OffRoadGrip = null,
        fix64? OffTrackGrip = null
    )
    {
        this.Swits = Swits ?? new Int3(int.MinValue, int.MinValue, int.MinValue);
        this.Acelf = Acelf ?? new f64Vector3(fix64.MinValue, fix64.MinValue, fix64.MinValue);
        this.Handb = Handb;
        this.Airs = Airs ?? fix64.MinValue;
        this.Airc = Airc;
        this.Turn = Turn ?? fix64.MinValue;
        this.Grip = Grip ?? fix64.MinValue;
        this.Bounce = Bounce ?? fix64.MinValue;
        this.Simag = Simag ?? (fix64)1.3f;
        this.Moment = Moment ?? fix64.MinValue;
        this.Comprad = Comprad ?? fix64.MinValue;
        this.Push = Push ?? fix64.MinValue;
        this.Revpush = Revpush ?? fix64.MinValue;
        this.Lift = Lift;
        this.Revlift = Revlift;
        this.Powerloss = Powerloss;
        this.Flipy = Flipy;
        this.Msquash = Msquash;
        this.Clrad = Clrad;
        this.Dammult = Dammult ?? fix64.MinValue;
        this.Maxmag = Maxmag;
        this.Dishandle = Dishandle ?? fix64.MinValue;
        this.Outdam = Outdam ?? fix64.MinValue;
        this.Name = Name;
        this.Enginsignature = Enginsignature;
        this.TurnRadius = TurnRadius;
        this.RoadGrip = RoadGrip;
        this.OffRoadGrip = OffRoadGrip;
        this.OffTrackGrip = OffTrackGrip;
    }

    /// <summary>
    /// Validates the car stats by checking they are all defined. Sends error to console if not valid.
    /// </summary>
    /// <returns>the first invalid property name if any, or null if all are valid</returns>
    public string? Validate(string fileName)
    {
        switch (InvalidStat)
        {
            case { } invalid:

                return ValidateFail(invalid);
            case null when Name == "hogan rewish":

                return ValidateFailName(fileName);
            default:

                return null;
        }
    }

    /// <summary>
    /// The first undefined or unusable stat, or null when every one is set. Silent, unlike
    /// <see cref="Validate"/>: a published model is checked before anything gets to log it.
    /// </summary>
    [JsonIgnore, TightPackIgnore]
    public string? InvalidStat
    {
        get
        {
            if (Swits[0] == int.MinValue)
                return nameof(Swits);
            else if (Acelf.AsSpan()[0] == fix64.MinValue)
                return nameof(Acelf);
            else if (Handb == int.MinValue)
                return nameof(Handb);
            else if (Airs == fix64.MinValue)
                return nameof(Airs);
            else if (Airc == int.MinValue)
                return nameof(Airc);
            else if (Turn == fix64.MinValue)
                return nameof(Turn);
            else if (Grip == fix64.MinValue)
                return nameof(Grip);
            else if (Bounce == fix64.MinValue)
                return nameof(Bounce);
            //else if(Simag == fix64.MinValue) return nameof(Simag);
            else if (Moment == fix64.MinValue)
                return nameof(Moment);
            else if (Comprad == fix64.MinValue)
                return nameof(Comprad);
            else if (Push == fix64.MinValue)
                return nameof(Push);
            else if (Revpush == fix64.MinValue)
                return nameof(Revpush);
            else if (Lift == int.MinValue)
                return nameof(Lift);
            else if (Revlift == int.MinValue)
                return nameof(Revlift);
            else if (Powerloss == int.MinValue)
                return nameof(Powerloss);
            else if (Clrad == int.MinValue)
                return nameof(Clrad);
            else if (Dammult == fix64.MinValue)
                return nameof(Dammult);
            else if (Maxmag == int.MinValue)
                return nameof(Maxmag);
            else if (Outdam == fix64.MinValue)
                return nameof(Outdam);
            else if (TurnRadius == int.MinValue)
                return nameof(TurnRadius);
            // Divisors: a zero here throws DivideByZeroException on the first drive tick.
            else if (Simag <= fix64.Zero)
                return nameof(Simag);
            else if (Powerloss == 0)
                return nameof(Powerloss);
            else if (Swits[2] == 0)
                return nameof(Swits);

            return null;
        }
    }

    private string ValidateFailName(string fileName)
    {
        SentrySdk.CaptureMessage($"Car name for car '{fileName}' was invalid or undefined. Falling back to file name.");
        Logging.Error($"Car name for car '{fileName}' was invalid or undefined. Falling back to file name.");

        return nameof(Name);
    }

    private string ValidateFail(string property)
    {
        SentrySdk.CaptureMessage(
            $"Car stat {property} for car '{Name}' was invalid or undefined. Falling back to Tornado Shark stats for all stats."
        );
        Logging.Error(
            $"Car stat {property} for car '{Name}' was invalid or undefined. Falling back to Tornado Shark stats for all stats."
        );

        return property;
    }

    public static CarStats ValidateStats(CarStats stats, string fileName)
    {
        string? invalidStat = stats.Validate(fileName);

        if (invalidStat != null)
        {
            stats = Default;

            if (invalidStat == nameof(Name) || string.IsNullOrEmpty(stats.Name))
            {
                stats = stats with { Name = fileName };
            }
        }

        return stats;
    }
}

/// <summary>
/// Represents a three dimensional mathematical vector.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public partial struct Int3 : IEquatable<Int3>
{
    /// <summary>
    /// A <see cref="Int3"/> with all of its components set to zero.
    /// </summary>
    public static readonly Int3 Zero = new();

    /// <summary>
    /// The X unit <see cref="Int3"/> (1, 0, 0).
    /// </summary>
    public static readonly Int3 UnitX = new(1, 0, 0);

    /// <summary>
    /// The Y unit <see cref="Int3"/> (0, 1, 0).
    /// </summary>
    public static readonly Int3 UnitY = new(0, 1, 0);

    /// <summary>
    /// The Z unit <see cref="Int3"/> (0, 0, 1).
    /// </summary>
    public static readonly Int3 UnitZ = new(0, 0, 1);

    /// <summary>
    /// A <see cref="Int3"/> with all of its components set to one.
    /// </summary>
    public static readonly Int3 One = new(1, 1, 1);

    /// <summary>
    /// The X component of the vector.
    /// </summary>
    [JsonPropertyName("x")]
    [PluginVisible] public int X;

    /// <summary>
    /// The Y component of the vector.
    /// </summary>
    [JsonPropertyName("y")]
    [PluginVisible] public int Y;

    /// <summary>
    /// The Z component of the vector.
    /// </summary>
    [JsonPropertyName("z")]
    [PluginVisible] public int Z;

    /// <summary>
    /// Initializes a new instance of the <see cref="Int3"/> struct.
    /// </summary>
    /// <param name="value">The value that will be assigned to all components.</param>
    public Int3(int value)
    {
        X = value;
        Y = value;
        Z = value;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Int3"/> struct.
    /// </summary>
    /// <param name="x">Initial value for the X component of the vector.</param>
    /// <param name="y">Initial value for the Y component of the vector.</param>
    /// <param name="z">Initial value for the Z component of the vector.</param>
    public Int3(int x, int y, int z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>
    /// Tests for equality between two objects.
    /// </summary>
    /// <param name="left">The first value to compare.</param>
    /// <param name="right">The second value to compare.</param>
    /// <returns><c>true</c> if <paramref name="left"/> has the same value as <paramref name="right"/>; otherwise, <c>false</c>.</returns>
    public static bool operator ==(Int3 left, Int3 right)
    {
        return left.Equals(right);
    }

    /// <summary>
    /// Tests for inequality between two objects.
    /// </summary>
    /// <param name="left">The first value to compare.</param>
    /// <param name="right">The second value to compare.</param>
    /// <returns><c>true</c> if <paramref name="left"/> has a different value than <paramref name="right"/>; otherwise, <c>false</c>.</returns>
    public static bool operator !=(Int3 left, Int3 right)
    {
        return !left.Equals(right);
    }

    /// <summary>
    /// Returns a hash code for this instance.
    /// </summary>
    /// <returns>
    /// A hash code for this instance, suitable for use in hashing algorithms and data structures like a hash table.
    /// </returns>
    public override readonly int GetHashCode()
    {
        return HashCode.Combine(X, Y, Z);
    }

    /// <summary>
    /// Determines whether the specified <see cref="Int3"/> is equal to this instance.
    /// </summary>
    /// <param name="other">The <see cref="Int3"/> to compare with this instance.</param>
    /// <returns>
    /// <c>true</c> if the specified <see cref="Int3"/> is equal to this instance; otherwise, <c>false</c>.
    /// </returns>
    public readonly bool Equals(Int3 other)
    {
        return other.X == X && other.Y == Y && other.Z == Z;
    }

    /// <summary>
    /// Determines whether the specified <see cref="object"/> is equal to this instance.
    /// </summary>
    /// <param name="value">The <see cref="object"/> to compare with this instance.</param>
    /// <returns>
    /// <c>true</c> if the specified <see cref="object"/> is equal to this instance; otherwise, <c>false</c>.
    /// </returns>
    public readonly override bool Equals(object? value)
    {
        return value is Int3 i && Equals(i);
    }

    public int this[int index]
    {
        get
        {
            return index switch
            {
                0 => X,
                1 => Y,
                2 => Z,
                _ => ThrowArgumentOutOfRangeException()
            };
        }
        set
        {
            switch (index)
            {
                case 0:
                    X = value;

                    return;
                case 1:
                    Y = value;

                    return;
                case 2:
                    Z = value;

                    return;
                default:
                    ThrowArgumentOutOfRangeException();

                    return;
            }
        }
    }

    [DoesNotReturn]
    private static int ThrowArgumentOutOfRangeException()
    {
        throw new ArgumentOutOfRangeException();
    }
}
