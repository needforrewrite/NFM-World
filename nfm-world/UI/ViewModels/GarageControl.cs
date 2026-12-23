namespace NFMWorld.UI.ViewModels;

public enum GarageCustomizeSection
{
    Body,
    Wheels
}

public enum GarageInventoryTab
{
    Finish,
    Outline,
    Trail,
    Wreck,
    Wheels,
    Shop
}

public enum GarageControlKind
{
    Choice,
    Toggle,
    Channel,
    Button,
    Item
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

    /// <summary>Second line under the row, such as the item's name and rarity.</summary>
    public string Detail { get; init; } = "";

    /// <summary>Locked colours of the worn item, packed RGB.</summary>
    public int[] Swatches { get; init; } = [];

    /// <summary>Toggle state, or the equipped item.</summary>
    public bool Selected { get; init; }

    /// <summary>Left (-1) / right (+1).</summary>
    public Action<int>? Adjust { get; init; }
    public Action? Activate { get; init; }

    public HsbColorState? Color { get; init; }
    public int Channel { get; init; }
    public Action<double>? SetChannel { get; init; }

    /// <summary>Title drawn above the control.</summary>
    public string? Header { get; init; }
    public string? Thumbnail { get; init; }
}
