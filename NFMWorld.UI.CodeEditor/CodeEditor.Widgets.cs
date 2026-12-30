using System.Numerics;
using NFMWorld.Reactor.Sx;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Identifies a view zone, content widget or overlay widget.</summary>
public readonly record struct WidgetId(ulong Value);

/// <summary>The height of a view zone.</summary>
public readonly record struct ZoneHeight(float Value, bool IsPixels)
{
    /// <summary>A multiple of the editor's line height.</summary>
    public static ZoneHeight Lines(float lines) => new(lines, false);

    /// <summary>A fixed height in window pixels.</summary>
    public static ZoneHeight Pixels(float pixels) => new(pixels, true);

    public float Resolve(float lineHeight) => IsPixels ? Value : Value * lineHeight;
}

/// <summary>A host view inserted between lines, pushing text down (Monaco <c>IViewZone</c>).</summary>
public sealed class ViewZone
{
    /// <summary>Monaco <c>afterLineNumber</c>: shows after this 1-based line; 0 puts it above the first line.</summary>
    public int AfterLine { get; set; }

    public ZoneHeight Height { get; set; }

    public Component View { get; set; } = null!;
}

/// <summary>Where a content widget prefers to show relative to its anchor.</summary>
public enum ContentWidgetPreference
{
    /// <summary>Above the anchor's line, ending at its top.</summary>
    Above,
    /// <summary>Below the anchor's line, starting at its bottom.</summary>
    Below,
    /// <summary>With its top at the anchor's line top.</summary>
    Exact,
}

/// <summary>A host view anchored to a text position (Monaco <c>IContentWidget</c>).</summary>
public sealed class ContentWidget
{
    /// <summary>The anchor; it follows edits.</summary>
    public TextPosition Position { get; set; }

    /// <summary>Tried in order; the first that fits in the editor is used.</summary>
    public IReadOnlyList<ContentWidgetPreference> Preference { get; set; } = [];

    public Component View { get; set; } = null!;
}

public enum OverlayPositionKind
{
    TopRight,
    BottomRight,
    TopCenter,
    Custom,
}

/// <summary>Where an overlay widget is pinned (Monaco <c>OverlayWidgetPositionPreference</c>).</summary>
public readonly record struct OverlayPosition(OverlayPositionKind Kind, Vector2 Offset = default)
{
    public static OverlayPosition TopRight => new(OverlayPositionKind.TopRight);
    public static OverlayPosition BottomRight => new(OverlayPositionKind.BottomRight);
    public static OverlayPosition TopCenter => new(OverlayPositionKind.TopCenter);
    public static OverlayPosition Custom(Vector2 offset) => new(OverlayPositionKind.Custom, offset);
}

/// <summary>A host view pinned to the editor (Monaco <c>IOverlayWidget</c>).</summary>
public sealed class OverlayWidget
{
    public OverlayPosition Position { get; set; }

    public Component View { get; set; } = null!;
}

internal sealed class ZoneState
{
    public required WidgetId Id { get; init; }
    public required Anchor? Anchor { get; init; }
    public required ZoneHeight Height { get; set; }
    public required Component View { get; init; }
    public required Display BaseDisplay { get; init; }
}

internal sealed class ContentWidgetState
{
    public required WidgetId Id { get; init; }
    public required Anchor Anchor { get; set; }
    public required IReadOnlyList<ContentWidgetPreference> Preference { get; init; }
    public required Component View { get; init; }
    public required Display BaseDisplay { get; init; }
}

internal sealed class OverlayWidgetState
{
    public required WidgetId Id { get; init; }
    public required OverlayPosition Position { get; init; }
    public required Component View { get; init; }
    public required Display BaseDisplay { get; init; }
}

internal sealed class Widgets
{
    private ulong _nextId;
    public List<ZoneState> Zones { get; } = [];
    public List<ContentWidgetState> Content { get; } = [];
    public List<OverlayWidgetState> Overlays { get; } = [];

    public WidgetId NextId() => new(++_nextId);

    public bool Remove(WidgetId id)
    {
        var before = Zones.Count + Content.Count + Overlays.Count;
        Zones.RemoveAll(zone => zone.Id == id);
        Content.RemoveAll(widget => widget.Id == id);
        Overlays.RemoveAll(widget => widget.Id == id);

        return before != Zones.Count + Content.Count + Overlays.Count;
    }
}

public sealed partial class CodeEditor
{
    private readonly Widgets _widgets = new();
    private readonly Dictionary<Component, (bool Visible, float X, float Y)> _widgetPlacement = [];

    /// <summary>Inserts a host view between lines (Monaco <c>changeViewZones</c> + <c>addZone</c>).</summary>
    public WidgetId AddViewZone(ViewZone zone)
    {
        var id = _widgets.NextId();
        var buffer = _model.Buffer;
        Anchor? anchor = null;

        if (zone.AfterLine > 0)
        {
            var row = Math.Min(zone.AfterLine - 1, buffer.Rope.MaxPosition.Row);
            anchor = buffer.AnchorBefore(buffer.Rope.PositionToOffset(new TextPosition(row, int.MaxValue)));
        }

        var state = new ZoneState
        {
            Id = id,
            Anchor = anchor,
            Height = zone.Height,
            View = zone.View,
            BaseDisplay = zone.View.Styles.Display ?? Display.Flex,
        };
        zone.View.Styles = zone.View.Styles with
        {
            Position = Position.Absolute,
            Display = state.BaseDisplay,
        };
        _widgets.Zones.Add(state);
        _zoneLayer.AddChild(zone.View);

        return id;
    }

    /// <summary>Changes the height of a zone added with <see cref="AddViewZone"/>.</summary>
    public void SetViewZoneHeight(WidgetId id, ZoneHeight height)
    {
        foreach (var zone in _widgets.Zones)
        {
            if (zone.Id == id)
            {
                zone.Height = height;

                return;
            }
        }
    }

    /// <summary>Adds a host view anchored to a text position (Monaco <c>addContentWidget</c>).</summary>
    public WidgetId AddContentWidget(ContentWidget widget)
    {
        var id = _widgets.NextId();
        var state = new ContentWidgetState
        {
            Id = id,
            Anchor = AnchorFor(widget.Position),
            Preference = widget.Preference,
            View = widget.View,
            BaseDisplay = widget.View.Styles.Display ?? Display.Flex,
        };
        widget.View.Styles = widget.View.Styles with
        {
            Position = Position.Absolute,
            ZIndex = 10,
            Display = state.BaseDisplay,
        };
        _widgets.Content.Add(state);
        InsertWidgetChild(widget.View);

        return id;
    }

    /// <summary>Moves a content widget (Monaco <c>layoutContentWidget</c>).</summary>
    public void SetContentWidgetPosition(WidgetId id, TextPosition position)
    {
        foreach (var widget in _widgets.Content)
        {
            if (widget.Id == id)
            {
                widget.Anchor = AnchorFor(position);

                return;
            }
        }
    }

    /// <summary>Adds a host view pinned to the editor (Monaco <c>addOverlayWidget</c>).</summary>
    public WidgetId AddOverlayWidget(OverlayWidget widget)
    {
        var id = _widgets.NextId();
        var state = new OverlayWidgetState
        {
            Id = id,
            Position = widget.Position,
            View = widget.View,
            BaseDisplay = widget.View.Styles.Display ?? Display.Flex,
        };
        widget.View.Styles = widget.View.Styles with
        {
            Position = Position.Absolute,
            ZIndex = 10,
            Display = state.BaseDisplay,
        };
        _widgets.Overlays.Add(state);
        InsertWidgetChild(widget.View);

        return id;
    }

    /// <summary>Removes a view zone, content widget or overlay widget.</summary>
    public void RemoveWidget(WidgetId id)
    {
        ZoneState? zone = null;
        ContentWidgetState? content = null;
        OverlayWidgetState? overlay = null;

        foreach (var z in _widgets.Zones)

            if (z.Id == id)
            {
                zone = z;

                break;
            }

        foreach (var c in _widgets.Content)

            if (c.Id == id)
            {
                content = c;

                break;
            }

        foreach (var o in _widgets.Overlays)

            if (o.Id == id)
            {
                overlay = o;

                break;
            }

        if (!_widgets.Remove(id))
            return;
        if (zone is not null)
            RemoveChildFromParent(zone.View);
        if (content is not null)
            RemoveChildFromParent(content.View);
        if (overlay is not null)
            RemoveChildFromParent(overlay.View);
    }

    private void InsertWidgetChild(Component view)
    {
        var menuIndex = Children.IndexOf(_contextMenu);
        if (menuIndex >= 0)
            Children.Insert(menuIndex, view);
        else
            Children.Add(view);
    }

    private static void RemoveChildFromParent(Component view)
    {
        if (view.VisualParent is View parent)
        {
            var index = parent.Children.IndexOf(view);
            if (index >= 0)
                parent.Children.RemoveAt(index);
        }
    }

    private Anchor AnchorFor(TextPosition position)
    {
        var buffer = _model.Buffer;
        var clipped = buffer.Rope.ClipPosition(position, Bias.Left);

        return buffer.AnchorBefore(buffer.Rope.PositionToOffset(clipped));
    }
}
