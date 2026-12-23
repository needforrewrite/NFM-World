using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.UI.ViewModels;

public enum GarageCustomizeSection
{
    Body,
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
    Tile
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

    /// <summary>The item a tile stands for. Id 0 is a style everybody has.</summary>
    public CosmeticItem? Item { get; init; }

    /// <summary>Owned, but the current car cannot wear it.</summary>
    public bool Unusable { get; init; }

    /// <summary>Toggle state, or the equipped item.</summary>
    public bool Selected { get; init; }

    /// <summary>What double-clicking the tile does, for the detail line.</summary>
    public string Hint { get; init; } = "";

    /// <summary>Not looked at yet.</summary>
    public bool New { get; init; }

    /// <summary>Progress towards an achievement, 0 to 1.</summary>
    public float Progress { get; init; } = 1;

    /// <summary>Left (-1) / right (+1).</summary>
    public Action<int>? Adjust { get; init; }
    public Action? Activate { get; init; }

    public HsbColorState? Color { get; init; }
    public int Channel { get; init; }
    public Action<double>? SetChannel { get; init; }

    /// <summary>Title drawn above the control.</summary>
    public string? Header { get; init; }
}
