using NFMWorld.PluginSystem;

namespace NFMWorld.DriverInterface;

/// <summary>
/// One bindable gamepad input: a standard-mapping button, or a stick/trigger
/// direction past its deadzone. Button ordinals mirror SDL's standard gamepad
/// order (south, east, west, north, …) so the platform layer maps by number;
/// this type itself knows nothing about SDL.
/// </summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public enum GamepadInput
{
    None = 0,
    South,
    East,
    West,
    North,
    Back,
    Guide,
    Start,
    LeftStick,
    RightStick,
    LeftShoulder,
    RightShoulder,
    DPadUp,
    DPadDown,
    DPadLeft,
    DPadRight,
    Touchpad,

    // Past-deadzone axis directions; not buttons, so no bit in GamepadState.Buttons.
    LeftStickLeft,
    LeftStickRight,
    LeftStickUp,
    LeftStickDown,
    RightStickLeft,
    RightStickRight,
    RightStickUp,
    RightStickDown,
    LeftTrigger,
    RightTrigger,
}

public static class GamepadInputExtensions
{
    /// <summary>Every bindable input, in enum order, excluding <see cref="GamepadInput.None"/>.</summary>
    public static readonly GamepadInput[] All =
        Enum.GetValues<GamepadInput>().Where(i => i != GamepadInput.None).ToArray();

    public static bool IsButton(this GamepadInput input) =>
        input is >= GamepadInput.South and <= GamepadInput.Touchpad;

    /// <summary>Short label for binding UI, using Xbox-style names for the standard mapping.</summary>
    public static string DisplayName(this GamepadInput input) => input switch
    {
        GamepadInput.South => "A",
        GamepadInput.East => "B",
        GamepadInput.West => "X",
        GamepadInput.North => "Y",
        GamepadInput.Back => "View",
        GamepadInput.Guide => "Guide",
        GamepadInput.Start => "Menu",
        GamepadInput.LeftStick => "L3",
        GamepadInput.RightStick => "R3",
        GamepadInput.LeftShoulder => "LB",
        GamepadInput.RightShoulder => "RB",
        GamepadInput.DPadUp => "D-Pad Up",
        GamepadInput.DPadDown => "D-Pad Down",
        GamepadInput.DPadLeft => "D-Pad Left",
        GamepadInput.DPadRight => "D-Pad Right",
        GamepadInput.Touchpad => "Touchpad",
        GamepadInput.LeftStickLeft => "LS Left",
        GamepadInput.LeftStickRight => "LS Right",
        GamepadInput.LeftStickUp => "LS Up",
        GamepadInput.LeftStickDown => "LS Down",
        GamepadInput.RightStickLeft => "RS Left",
        GamepadInput.RightStickRight => "RS Right",
        GamepadInput.RightStickUp => "RS Up",
        GamepadInput.RightStickDown => "RS Down",
        GamepadInput.LeftTrigger => "LT",
        GamepadInput.RightTrigger => "RT",
        _ => "None",
    };
}
