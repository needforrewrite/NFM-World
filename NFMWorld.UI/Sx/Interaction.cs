using NFMWorld.DriverInterface;
using SignalsDotnet;

namespace NFMWorld.Reactor.Sx;

/// <summary>What the pointer and keyboard are doing to one control. Reading a property inside an accessor subscribes it.</summary>
public sealed class Interaction(Func<bool>? selected = null, Func<bool>? disabled = null)
{
    private readonly Signal<bool> _hovered = new(false);
    private readonly Signal<bool> _focused = new(false);
    private readonly Signal<bool> _pressed = new(false);

    public bool Selected => selected?.Invoke() == true;
    public bool Disabled => disabled?.Invoke() == true;
    public bool Hovered => _hovered.Value && !Disabled;
    public bool Focused => _focused.Value && !Disabled;

    /// <summary>The mouse button is down on it.</summary>
    public bool Pressed => _pressed.Value && !Disabled;

    /// <summary>Hovered or focused, for controls that look the same either way.</summary>
    public bool Hot => Hovered || Focused;

    /// <summary>Follows the pointer over <paramref name="control"/>, beside any handlers it already has.</summary>
    public void Track(Component control)
    {
        control.MouseEntered += _ => _hovered.Value = true;
        control.MouseLeft += _ => _hovered.Value = _pressed.Value = false;
        control.MousePressed += _ => _pressed.Value = true;
        control.MouseReleased += _ => _pressed.Value = false;
    }

    /// <summary>For a control that binds its own keys through <see cref="KeyboardNavigation.Bind{T}"/>.</summary>
    public void SetFocused(bool focused) => _focused.Value = focused;
}

/// <summary>A style that can be laid over another of its kind.</summary>
public interface IStyle<T> where T : struct
{
    T Over(T overlay);
}

/// <summary>
/// A style and what each state changes about it. Later states win: selected, hover, both at once, focus,
/// pressed, disabled. A state may also <c>Unset</c> something the base has.
/// </summary>
public sealed record StateStyles<T> where T : struct, IStyle<T>
{
    public required T Base { get; init; }
    public T? Selected { get; init; }
    public T? Hover { get; init; }
    public T? SelectedHover { get; init; }
    public T? Focus { get; init; }
    public T? Pressed { get; init; }
    public T? Disabled { get; init; }

    public T For(Interaction state)
    {
        var result = Base;
        // A state without a style is not read, so it cannot re-run the accessor either.
        if (Selected is { } selected && state.Selected)
            result = result.Over(selected);
        if (Hover is { } hover && state.Hovered)
            result = result.Over(hover);
        if (SelectedHover is { } both && state.Selected && state.Hovered)
            result = result.Over(both);
        if (Focus is { } focus && state.Focused)
            result = result.Over(focus);
        if (Pressed is { } pressed && state.Pressed)
            result = result.Over(pressed);
        if (Disabled is { } disabled && state.Disabled)
            result = result.Over(disabled);

        return result;
    }
}

/// <summary>Who else hears about a press on a control.</summary>
public enum PressRouting
{
    /// <summary>Nothing around the control does.</summary>
    Stop,

    /// <summary>Nothing around it, and not the phase underneath either.</summary>
    Consume,

    /// <summary>Its ancestors do.</summary>
    Bubble
}

public static partial class Sx
{
    /// <summary>
    /// Something to press, with its hover, focus, pressed, selected and disabled state handled.
    /// </summary>
    /// <param name="content">Builds the children, once. The state is there for their accessors.</param>
    /// <param name="focusable">Takes part in keyboard navigation, where Enter and Space press it.</param>
    /// <param name="handleKey">Sees keys before that; returns whether it used one.</param>
    /// <param name="preferred">Whether it should get the focus first when its scope opens.</param>
    public static View Pressable(
        Action onPress,
        Func<Interaction, Styles> style,
        Func<Interaction, object?>? content = null,
        Func<string?>? name = null,
        Func<bool>? selected = null,
        Func<bool>? disabled = null,
        bool focusable = true,
        PressRouting routing = PressRouting.Stop,
        Func<Key, bool>? handleKey = null,
        Func<bool>? preferred = null
    )
    {
        var state = new Interaction(selected, disabled);

        void Press()
        {
            if (!state.Disabled)
                onPress();
        }

        var control = View(
            style: () => style(state),
            name: name,
            children: content?.Invoke(state)
        );
        state.Track(control);
        control.MousePressed += e =>
        {
            if (routing == PressRouting.Consume)
                e.ConsumeGesture();
            else if (routing == PressRouting.Stop)
                e.StopPropagation();
            Press();
        };

        return focusable
            ? KeyboardNavigation.Bind(
                control,
                key =>
                {
                    if (handleKey?.Invoke(key) == true)
                        return true;
                    if (key is not (Key.Enter or Key.Space))
                        return false;
                    Press();

                    return true;
                },
                state.SetFocused,
                preferred
            )
            : control;
    }

    /// <summary>A pressable box drawn from per-state styles.</summary>
    public static View Pressable(
        Action onPress,
        StateStyles<Styles> style,
        Func<Interaction, object?>? content = null,
        Func<string?>? name = null,
        Func<bool>? selected = null,
        Func<bool>? disabled = null,
        bool focusable = true,
        PressRouting routing = PressRouting.Stop,
        Func<Key, bool>? handleKey = null,
        Func<bool>? preferred = null
    ) => Pressable(onPress, style.For, content, name, selected, disabled, focusable, routing, handleKey, preferred);
}
