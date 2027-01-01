using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Util;

/// <summary>One editable body colour of an <see cref="Rad3d"/>.</summary>
public readonly record struct CarColorSlot(int Slot, Color3 Color);

public sealed record CarPaintPreset(string Name, IReadOnlyList<Color3?> Colors);

/// <summary>The on-disk shape of the paint overrides.</summary>
internal sealed class CarPaintFile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;

    /// <summary>Car id → slot ("0"…"3") → 0xRRGGBB.</summary>
    [JsonPropertyName("cars")]
    public Dictionary<string, Dictionary<string, int>> Cars { get; set; } = new();

    [JsonPropertyName("presets")] public Dictionary<string, Dictionary<string, int?[]>> Presets { get; set; } = new();
}

/// <summary>
/// Per-car body colours picked in the garage.
/// </summary>
/// <remarks>
/// The RAD text is the definition, but a car can be loaded from a radpack with no text in
/// reach, so colours are applied by rewriting the polys tagged with a slot
/// (<see cref="Rad3dPoly.ColNum"/>) on the <see cref="Rad3d"/> instance itself.
/// Cached models stay unpainted. Previews and players own their painted copies; original
/// colours are captured before rewriting a preview so overrides can be reset.
/// </remarks>
public static class CarPaint
{
    public const string SavePath = "data/cfg/car-colors.json";
    public const int SlotCount = 4;
    public const int MinimumChannel = 15;
    private static readonly Color3 TeamRed = new(255, 0, 0);
    private static readonly Color3 TeamBlue = new(0, 0, 255);
    private static readonly Color3 White = new(255, 255, 255);

    private static readonly CarPaintPreset[] DefaultPresets =
    [
        new("Team Red", Array.AsReadOnly<Color3?>([TeamRed, White])),
        new("Team Blue", Array.AsReadOnly<Color3?>([TeamBlue, White]))
    ];

    public static Color3 ClampColor(Color3 color)
        => new(
            (short)Math.Clamp((int)color.R, MinimumChannel, 255),
            (short)Math.Clamp((int)color.G, MinimumChannel, 255),
            (short)Math.Clamp((int)color.B, MinimumChannel, 255)
        );

    public static Color3 ClampBodyColor(Color3 color)
        => color is { R: >= 0 and <= 255, G: >= 0 and <= 255, B: >= 0 and <= 255 } ? color : ClampColor(color);

    private const int SaveIntervalMs = 250;

    private sealed class PaintState
    {
        public bool Captured;
        public readonly Color3?[] Base = new Color3?[SlotCount];
        public int Version = -1;
    }

    private static readonly Dictionary<string, Dictionary<string, Color3>> Overrides =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Dictionary<string, IReadOnlyList<Color3?>>> Presets =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConditionalWeakTable<Rad3d, PaintState> States = new();

    // GetCar can be reached from a content-preparation thread, so the loaded overrides and
    // the per-instance paint state are guarded.
    private static readonly object Gate = new();
    private static bool _loaded;
    private static int _version;
    private static bool _dirty;
    private static long _lastSave;

    public static string SlotName(int slot) => slot switch
    {
        0 => "First Color",
        1 => "Second Color",
        2 => "Third Color",
        _ => "Fourth Color"
    };

    /// <summary>Reads the saved overrides. Always starts from an empty set.</summary>
    public static void Load(VirtualFS? fileSystem = null)
    {
        lock (Gate)
            LoadCore(fileSystem);
    }

    private static void LoadCore(VirtualFS? fileSystem)
    {
        Overrides.Clear();
        Presets.Clear();
        _loaded = true;
        _version++;
        _dirty = false;

        try
        {
            var fs = fileSystem ?? TheVFS.VFS;

            if (!fs.FileExists(SavePath))
                return;

            var model = JsonSerializer.Deserialize<CarPaintFile>(fs.ReadAllText(SavePath));

            if (model?.Cars is null)
                return;

            foreach (var (carId, slots) in model.Cars)
            {
                if (string.IsNullOrWhiteSpace(carId) || slots is null)
                    continue;

                var bySlot = new Dictionary<string, Color3>();

                foreach (var (slotKey, rgb) in slots)
                {
                    if (int.TryParse(slotKey, out var slot) && slot >= 0 && slot < SlotCount)
                        bySlot[slotKey] = model.Version >= 2 ? ClampBodyColor(Unpack(rgb)) : ClampColor(Unpack(rgb));
                }

                if (bySlot.Count > 0)
                    Overrides[RadpackReader.Identity(carId)] = bySlot;
            }

            foreach (var (carId, presets) in model.Presets ?? [])
            {
                if (string.IsNullOrWhiteSpace(carId) || presets is null)
                    continue;

                var list = new Dictionary<string, IReadOnlyList<Color3?>>(StringComparer.OrdinalIgnoreCase);

                foreach (var (rawName, packed) in presets)
                {
                    var name = rawName.Trim();

                    if (!ValidPresetName(name) || packed is null)
                        continue;

                    var colors = packed.Take(SlotCount)
                        .Select(rgb => rgb is >= 0 and <= 0xffffff ? (Color3?)ClampBodyColor(Unpack(rgb.Value)) : null)
                        .ToArray();
                    if (colors.Any(color => color.HasValue))
                        list.TryAdd(name, Array.AsReadOnly(colors));
                }

                if (list.Count > 0)
                    Presets[Key(carId)] = list;
            }
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not load car colours: {ex.Message}");
        }
    }

    /// <summary>The colours a car declares, in slot order, as they currently render.</summary>
    public static IReadOnlyList<CarColorSlot> Slots(Rad3d rad)
    {
        var result = new List<CarColorSlot>(SlotCount);

        for (var slot = 0; slot < SlotCount; slot++)
        {
            if (LiveColor(rad, slot) is { } color)
                result.Add(new CarColorSlot(slot, color));
        }

        return result;
    }

    /// <summary>Stores one slot's colour and persists it (coalesced while a slider is dragged).</summary>
    public static void Set(string carId, int slot, Color3 color, VirtualFS? fileSystem = null)
    {
        if (slot < 0 || slot >= SlotCount)
            return;

        lock (Gate)
        {
            EnsureLoaded();
            SetOverride(
                Key(carId),
                slot,
                Math.Max(color.R, Math.Max(color.G, color.B)) < MinimumChannel ? ClampColor(color) : ClampBodyColor(color)
            );
            _version++;
            _dirty = true;
            if (Environment.TickCount64 - _lastSave >= SaveIntervalMs)
                Save(fileSystem);
        }
    }

    private static void SetOverride(string key, int slot, Color3 color)
    {
        if (!Overrides.TryGetValue(key, out var slots))
            Overrides[key] = slots = new Dictionary<string, Color3>();
        slots[slot.ToString()] = ClampBodyColor(color);
    }

    public static IReadOnlyList<CarPaintPreset> GetPresets(string carId)
    {
        lock (Gate)
        {
            EnsureLoaded();

            return Presets.TryGetValue(Key(carId), out var saved)
                ? [.. DefaultPresets, .. saved.Select(pair => new CarPaintPreset(pair.Key, pair.Value))]
                : DefaultPresets.ToArray();
        }
    }

    private static bool ValidPresetName(string name) => name.Length is > 0 and <= 48
                                                        && !name.Any(char.IsControl)
                                                        && !DefaultPresets.Any(
                                                            preset => preset.Name.Equals(
                                                                name,
                                                                StringComparison
                                                                    .OrdinalIgnoreCase
                                                            )
                                                        );

    /// <summary>Saves the car's current body colours as a new named preset.</summary>
    public static string? SavePreset(Rad3d rad, string carId, string name, VirtualFS? fileSystem = null)
    {
        name = name.Trim();

        if (!ValidPresetName(name))
            return "Choose a preset name between 1 and 48 characters. Team Red and Team Blue are reserved.";

        lock (Gate)
        {
            EnsureLoaded();
            var colors = new Color3?[SlotCount];
            foreach (var slot in Slots(rad))
                colors[slot.Slot] = ClampBodyColor(slot.Color);

            if (!colors.Any(color => color.HasValue))
                return "This car has no editable body colors.";

            var key = Key(carId);
            if (!Presets.TryGetValue(key, out var saved))
                Presets[key] = saved = new Dictionary<string, IReadOnlyList<Color3?>>(StringComparer.OrdinalIgnoreCase);

            if (!saved.TryAdd(name, Array.AsReadOnly(colors)))
                return "A preset with that name already exists.";

            var wasDirty = _dirty;
            _dirty = true;

            if (Save(fileSystem))
                return null;

            saved.Remove(name);
            _dirty = wasDirty;

            return "Could not save the paint preset.";
        }
    }

    public static void ApplyPreset(Rad3d rad, string carId, CarPaintPreset preset, VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var key = Key(carId);
            var changed = false;

            foreach (var slot in Slots(rad))
            {
                if (slot.Slot >= preset.Colors.Count || preset.Colors[slot.Slot] is not { } color)
                    continue;

                SetOverride(key, slot.Slot, color);
                changed = true;
            }

            if (!changed)
                return;

            _version++;
            _dirty = true;
            Apply(rad, carId);
            Save(fileSystem);
        }
    }

    /// <summary>Drops every override for a car.</summary>
    public static void Reset(string carId, VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            EnsureLoaded();

            if (!Overrides.Remove(Key(carId)))
                return;

            _version++;
            _dirty = true;
            Save(fileSystem);
        }
    }

    /// <summary>Writes pending overrides now.</summary>
    public static bool Save(VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            if (!_dirty)
                return true;

            _lastSave = Environment.TickCount64;
            var model = new CarPaintFile { Version = 2 };

            foreach (var (carId, slots) in Overrides)
            {
                var values = new Dictionary<string, int>();
                foreach (var (slotKey, color) in slots)
                    values[slotKey] = Pack(color);
                if (values.Count > 0)
                    model.Cars[carId] = values;
            }

            foreach (var (carId, presets) in Presets)
            {
                if (presets.Count > 0)
                    model.Presets[carId] = presets.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value.Select(color => color is { } value ? (int?)Pack(value) : null).ToArray()
                    );
            }

            try
            {
                var fs = fileSystem ?? TheVFS.VFS;
                fs.WriteAllBytesAtomic(SavePath, JsonSerializer.SerializeToUtf8Bytes(model, SerializerOptions));
                _dirty = false;

                return true;
            }
            catch (Exception ex)
            {
                Logging.Warning($"Could not save car colours: {ex.Message}");

                return false;
            }
        }
    }

    /// <summary>Writes pending overrides if a write was deferred.</summary>
    public static void Flush()
    {
        Save();
        CarWheels.Flush();
    }

    public static Color3?[] SavedColors(string carId)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var colors = new Color3?[SlotCount];
            if (Overrides.TryGetValue(Key(carId), out var slots))
                for (var slot = 0; slot < SlotCount; slot++)
                    if (slots.TryGetValue(slot.ToString(), out var color))
                        colors[slot] = color;

            return colors;
        }
    }

    public static Color3?[] NormalizeColors(IReadOnlyList<Color3?>? colors, bool bodyPaint = true)
        => colors is null ? [] : colors.Take(SlotCount)
            .Select(color => color is { } value ? (Color3?)(bodyPaint ? ClampBodyColor(value) : ClampColor(value)) : null)
            .ToArray();

    public static Rad3d CreateInstance(
        Rad3d source,
        IReadOnlyList<Color3?>? colors = null,
        WheelAppearance? wheels = null,
        string? wheelAsset = null,
        string? skin = null
    )
    {
        source = CarSkins.Resolve(source, skin);

        lock (Gate)
        {
            States.TryGetValue(source, out var state);
            var polys = source.Polys.ToArray();

            for (var i = 0; i < polys.Length; i++)
            {
                if (polys[i].ColNum is not { } slot || slot < 0 || slot >= SlotCount)
                    continue;
                var color = colors is not null && slot < colors.Count && colors[slot] is { } chosen
                    ? ClampBodyColor(chosen) : state?.Base[slot] ?? polys[i].Color;
                polys[i] = polys[i] with { Color = color };
            }

            var instance = new Rad3d(
                source.Colors.ToArray(),
                source.Stats,
                source.Wheels,
                source.Rims,
                source.Boxes,
                polys,
                source.CastsShadow,
                source.Atp,
                source.FileName,
                source.CollisionMesh,
                source.CollisionHull,
                source.AtLines?.ToArray(),
                source.RechargedStats
            )
            {
                CollisionRadius = source.CollisionRadius,
                SkinWheels = source.SkinWheels
            };
            CarWheels.CopyTo(source, instance, wheels);
            WheelSwap.Apply(instance, wheelAsset, wheels?.Colors);

            return instance;
        }
    }

    /// <summary>Rewrites the painted slots of <paramref name="rad"/>. Cheap to call repeatedly.</summary>
    public static void Apply(Rad3d rad, string carId)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var state = States.GetOrCreateValue(rad);
            var wheels = CarWheels.Get(carId);
            CarWheels.Apply(rad, wheels);
            WheelSwap.Apply(rad, CarCosmeticsStore.Get(carId).WheelAsset, wheels.Colors);

            if (state.Version == _version)
                return;

            if (!state.Captured)
            {
                for (var slot = 0; slot < SlotCount; slot++)
                    state.Base[slot] = LiveColor(rad, slot);
                state.Captured = true;
            }

            Overrides.TryGetValue(Key(carId), out var overrides);
            var polys = rad.Polys;

            for (var slot = 0; slot < SlotCount; slot++)
            {
                Color3? target = overrides is not null && overrides.TryGetValue(slot.ToString(), out var chosen)
                    ? chosen
                    : state.Base[slot];

                if (target is null)
                    continue;

                for (var i = 0; i < polys.Length; i++)
                {
                    var poly = polys[i];
                    if (poly.ColNum == slot && !poly.Color.Equals(target.Value))
                        polys[i] = poly with { Color = target.Value };
                }
            }

            state.Version = _version;
        }
    }

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };

    private static string Key(string carId) => RadpackReader.Identity(carId.Replace('\\', '/'));

    private static void EnsureLoaded()
    {
        if (!_loaded)
            Load();
    }

    /// <summary>The colours slots 0 and 1 currently render with, without allocating a slot list.</summary>
    public static (Color3? First, Color3? Second) BodyColors(Rad3d rad)
    {
        Color3? first = null;
        Color3? second = null;

        foreach (var poly in rad.Polys)
        {
            if (poly.ColNum == 0 && first is null)
                first = poly.Color;
            else if (poly.ColNum == 1 && second is null)
                second = poly.Color;

            if (first is not null && second is not null)
                break;
        }

        first ??= rad.Colors.Count > 0 ? rad.Colors[0] : null;
        second ??= rad.Colors.Count > 1 ? rad.Colors[1] : first;

        return (first, second);
    }

    private static Color3? LiveColor(Rad3d rad, int slot)
    {
        foreach (var poly in rad.Polys)

            if (poly.ColNum == slot)
                return poly.Color;

        return null;
    }

    private static int Pack(Color3 color)
        => (Math.Clamp(color.R, (short)0, (short)255) << 16)
           | (Math.Clamp(color.G, (short)0, (short)255) << 8)
           | Math.Clamp(color.B, (short)0, (short)255);

    private static Color3 Unpack(int rgb)
        => new((short)((rgb >> 16) & 0xFF), (short)((rgb >> 8) & 0xFF), (short)(rgb & 0xFF));
}
