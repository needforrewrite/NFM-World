using System.Diagnostics;
using System.Numerics;
using NFMWorldLibrary;

namespace NFMWorld.Reactor;

/// <summary>Says out loud what the UI would otherwise just not do. Every message is logged once.</summary>
public static class UiDiagnostics
{
    private static readonly HashSet<string> Reported = [];

    /// <summary>Replaces the log, for tests. Gets every message, repeated ones too.</summary>
    internal static Action<string>? Sink { get; set; }

    /// <summary>
    /// An accessor threw. The signal machinery drops the exception, which leaves a style unchanged or a
    /// subtree missing.
    /// </summary>
    internal static void Failed(Exception exception)
        => Report($"A UI accessor failed, so its node keeps its old state or never mounts: {exception}", error: true);

    /// <summary>A press nothing handled: names a handler that sits there but cannot be hit.</summary>
    [Conditional("DEBUG")]
    internal static void PressWentNowhere(Component root, Vector2 position)
    {
        if (Unreachable(root, position, null) is var (target, blocker))
            Report(
                $"{Describe(target)} has a press handler, but {Describe(blocker)} above it sets pointerEvents: false, "
                + "which disables everything beneath it."
            );
    }

    /// <summary>
    /// <paramref name="content"/> is rendered from inside another tree instead of being a child of it, so events
    /// never reach it.
    /// </summary>
    [Conditional("DEBUG")]
    internal static void RenderedDetached(Component content)
    {
        if (FirstInteractive(content) is { } control)
            Report(
                $"{Describe(control)} expects input, but its tree is only painted by another component and is not "
                + "part of the hit-tested one. It will never get any."
            );
    }

    private static (Component Target, Component Blocker)? Unreachable(Component node, Vector2 position, Component? blocker)
    {
        if (!node.IsDisplayed || node.ClipRect is { } clip && !clip.Contains(position.X, position.Y))
            return null;
        blocker ??= node.Styles.PointerEvents is false ? node : null;

        for (var i = node.VisualChildren.Count - 1; i >= 0; i--)
            if (node.VisualChildren[i] is Component child && Unreachable(child, position, blocker) is { } found)
                return found;

        var origin = node.LayoutBorderPosition;
        var size = node.LayoutBorderSize;

        return blocker is not null
               && node.MousePressed is not null
               && position.X >= origin.X
               && position.Y >= origin.Y
               && position.X < origin.X + size.X
               && position.Y < origin.Y + size.Y
            ? (node, blocker)
            : null;
    }

    private static Component? FirstInteractive(Component node)
    {
        if (node.IsFocusable || node.MousePressed is not null || node.MouseEntered is not null || node.MouseDragged is not null)
            return node;

        foreach (var child in node.VisualChildren)
            if (child is Component component && FirstInteractive(component) is { } found)
                return found;

        return null;
    }

    private static string Describe(Component node)
        => node.Name is { Length: > 0 } name ? $"'{name}' ({node.GetType().Name})" : $"An unnamed {node.GetType().Name}";

    private static void Report(string message, bool error = false)
    {
        if (Sink is { } sink)
        {
            sink(message);

            return;
        }

        lock (Reported)
            if (Reported.Count >= 200 || !Reported.Add(message))
                return;

        if (error)
            Logging.Error("[UI] " + message);
        else
            Logging.Warning("[UI] " + message);
    }
}
