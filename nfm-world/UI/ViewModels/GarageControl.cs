using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.UI.ViewModels;

public enum GarageCustomizeSection
{
    Paint,
    Outline,
    Trail,
    Wreck,
    Wheels
}

public enum GarageInventoryTab
{
    All,
    Paint,
    Outline,
    Trail,
    Wreck,
    Wheels,
    Achievements,
    Shop
}

public enum GarageControlKind
{
    Choice,
    Toggle,
    Channel,
    Button,
    Tile,
    Slot
}

/// <summary>
/// One keyboard-selectable line of a cosmetics section. The list is rebuilt whenever a choice changes,
/// so everything but a channel's colour is a snapshot.
/// </summary>
public sealed class GarageControl
{
    public required GarageControlKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Label { get; init; }
    public string Value { get; init; } = "";

    /// <summary>The item a tile stands for, or a slot is wearing. Id 0 is a style everybody has.</summary>
    public CosmeticItem? Item { get; init; }

    /// <summary>A slot's name where its group is not shown.</summary>
    public string Title { get; init; } = "";

    /// <summary>The colours of a slot, live while they are edited.</summary>
    public IReadOnlyList<HsbColorState> Swatches { get; init; } = [];

    /// <summary>Toggle state, the equipped item, or the slot whose options are showing.</summary>
    public bool Selected { get; init; }

    /// <summary>What double-clicking the tile does, or a note about the slot, for the detail line.</summary>
    public string Hint { get; init; } = "";

    /// <summary>Shown dimmed after the others: it cannot be had here.</summary>
    public bool Locked { get; init; }

    /// <summary>Not looked at yet.</summary>
    public bool New { get; init; }

    /// <summary>Progress towards an achievement, 0 to 1.</summary>
    public float Progress { get; init; } = 1;
    public DateTimeOffset? UnlockedAt { get; init; }

    /// <summary>Left (-1) / right (+1).</summary>
    public Action<int>? Adjust { get; init; }
    public Action? Activate { get; init; }

    public HsbColorState? Color { get; init; }
    public int Channel { get; init; }
    public Action<double>? SetChannel { get; init; }
    public Action<Color3>? SetColor { get; init; }

    /// <summary>Title drawn above the control.</summary>
    public string? Header { get; init; }
}
