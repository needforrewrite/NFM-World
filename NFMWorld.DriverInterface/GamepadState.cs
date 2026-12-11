using NFMWorld.PluginSystem;

namespace NFMWorld.DriverInterface;

/// <summary>
/// One poll of the first connected standard gamepad. Stick axes run -1..1 with
/// +Y down (SDL's convention, so "up" is negative); triggers run 0..1.
/// </summary>
[PluginVisible]
public readonly struct GamepadState : IEquatable<GamepadState>
{
    /// <summary>Stick deflection past which a direction counts as pressed.</summary>
    public const float StickDeadzone = 0.35f;

    /// <summary>Trigger travel past which the trigger counts as pressed.</summary>
    public const float TriggerDeadzone = 0.3f;

    [PluginVisible] public bool IsConnected { get; init; }

    /// <summary>One bit per button input: bit <c>(int)input - 1</c> for button inputs.</summary>
    [PluginVisible]
    public uint Buttons { get; init; }

    [PluginVisible] public float LeftX { get; init; }
    [PluginVisible] public float LeftY { get; init; }
    [PluginVisible] public float RightX { get; init; }
    [PluginVisible] public float RightY { get; init; }
    [PluginVisible] public float LeftTrigger { get; init; }
    [PluginVisible] public float RightTrigger { get; init; }

    [PluginVisible]
    public bool IsPressed(GamepadInput input) => input switch
    {
        GamepadInput.None => false,
        _ when input.IsButton() => (Buttons & (1u << ((int)input - 1))) != 0,
        GamepadInput.LeftStickLeft => LeftX < -StickDeadzone,
        GamepadInput.LeftStickRight => LeftX > StickDeadzone,
        GamepadInput.LeftStickUp => LeftY < -StickDeadzone,
        GamepadInput.LeftStickDown => LeftY > StickDeadzone,
        GamepadInput.RightStickLeft => RightX < -StickDeadzone,
        GamepadInput.RightStickRight => RightX > StickDeadzone,
        GamepadInput.RightStickUp => RightY < -StickDeadzone,
        GamepadInput.RightStickDown => RightY > StickDeadzone,
        GamepadInput.LeftTrigger => LeftTrigger > TriggerDeadzone,
        GamepadInput.RightTrigger => RightTrigger > TriggerDeadzone,
        _ => false,
    };

    public bool Equals(GamepadState other) =>
        IsConnected == other.IsConnected
        && Buttons == other.Buttons
        && LeftX.Equals(other.LeftX)
        && LeftY.Equals(other.LeftY)
        && RightX.Equals(other.RightX)
        && RightY.Equals(other.RightY)
        && LeftTrigger.Equals(other.LeftTrigger)
        && RightTrigger.Equals(other.RightTrigger);

    public override bool Equals(object? obj) => obj is GamepadState other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(IsConnected, Buttons, LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger);

    public static bool operator ==(GamepadState left, GamepadState right) => left.Equals(right);
    public static bool operator !=(GamepadState left, GamepadState right) => !left.Equals(right);
}
