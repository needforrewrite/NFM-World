using NFMWorld.DriverInterface;
using NFMWorld.UI;
using NFMWorld.UI.Hud;
using NFMWorldLibrary;

namespace NFMWorld.Gameplay;

/// <summary>
/// Translates raw keyboard state into the client car's <see cref="Control"/>.
/// Owns the pressed-key set and binding lookups so the race phase stays free
/// of input plumbing.
/// </summary>
public sealed class RaceInputController
{
    private readonly HashSet<Key> _pressedKeys = new();
    private GamepadState _lastPad;

    private bool _freelook;
    public bool CarCamHeld { get; private set; }
    public bool PushToTalkHeld { get; private set; }
    public int CameraLookback { get; private set; }

    /// <summary>
    /// Aerial bounce only applies while airborne.
    /// </summary>
    private bool _airborne;

    /// <summary>
    /// While free-looking, the driving keys fly the camera instead of the car (Q/E climb and
    /// descend), so the car coasts.
    /// </summary>
    public void SetFreelook(bool freelook, Control? control)
    {
        _freelook = freelook;
        UpdateControlState(control);
    }

    public FreelookInput Navigation
    {
        get
        {
            var bindings = SettingsMenu.Bindings;

            return new FreelookInput(
                Pressed(bindings.Accelerate, bindings.PadAccelerate),
                Pressed(bindings.Brake, bindings.PadBrake),
                Pressed(bindings.TurnLeft, bindings.PadTurnLeft),
                Pressed(bindings.TurnRight, bindings.PadTurnRight),
                Pressed(bindings.AerialBounce, bindings.PadAerialBounce),
                Pressed(bindings.AerialStrafe, bindings.PadAerialStrafe)
            );
        }
    }

    /// <summary>An action is held when its key is down, its pad-virtual key was pressed, or its pad input is currently deflected.</summary>
    private bool Pressed(Key keyboard, GamepadInput pad) =>
        (keyboard != Key.None && _pressedKeys.Contains(keyboard))
        || (pad != GamepadInput.None
            && (_pressedKeys.Contains(SettingsMenu.KeyBindings.PadVirtualKey(pad)) || _lastPad.IsPressed(pad)));

    public void Reset(Control? control)
    {
        _pressedKeys.Clear();
        _lastPad = default;
        CarCamHeld = false;
        PushToTalkHeld = false;
        CameraLookback = 0;
        UpdateControlState(control);

        if (control is null)
            return;
        control.Enter = false;
        control.Lookback = 0;
    }

    public void RefreshCamera(in Keys keys, Control? control, GamepadState pad = default)
    {
        _lastPad = pad;
        var bindings = SettingsMenu.Bindings;
        var carCamHeld = (bindings.CarCam != Key.None && keys[bindings.CarCam])
                         || pad.IsPressed(bindings.PadCarCam);

        if (CarCamHeld != carCamHeld)
        {
            CarCamHeld = carCamHeld;
            UpdateControlState(control);
        }

        CameraLookback = keys[bindings.LookRight] || pad.IsPressed(bindings.PadLookRight) ? 2
            : keys[bindings.LookLeft] || pad.IsPressed(bindings.PadLookLeft) ? 3
            : keys[bindings.LookBack] || pad.IsPressed(bindings.PadLookBack) ? -1
            : 0;
    }

    /// <summary>
    /// Synchronizes movement keys with physical state, including releases missed by event routing.
    /// </summary>
    public void Refresh(in Keys keys, Control? control, bool airborne, GamepadState pad = default)
    {
        _airborne = airborne;
        _lastPad = pad;

        if (control is null)
            return;

        var bindings = SettingsMenu.Bindings;
        Hold(bindings.Accelerate, bindings.PadAccelerate, in keys, in pad);
        Hold(bindings.Brake, bindings.PadBrake, in keys, in pad);
        Hold(bindings.TurnLeft, bindings.PadTurnLeft, in keys, in pad);
        Hold(bindings.TurnRight, bindings.PadTurnRight, in keys, in pad);
        Hold(bindings.AerialBounce, bindings.PadAerialBounce, in keys, in pad);
        Hold(bindings.AerialStrafe, bindings.PadAerialStrafe, in keys, in pad);
        Hold(bindings.Handbrake, bindings.PadHandbrake, in keys, in pad);
        PushToTalkHeld = Pressed(bindings.PushToTalk, bindings.PadPushToTalk)
                         || (bindings.PushToTalk != Key.None && keys[bindings.PushToTalk]);

        UpdateControlState(control);
    }

    /// <summary>
    /// Applies both pressed and released states from the same snapshot used for key events.
    /// </summary>
    private void Hold(Key key, GamepadInput pad, in Keys keys, in GamepadState state)
    {
        if (key == Key.None)
            return;

        if (keys[key] || state.IsPressed(pad))
            _pressedKeys.Add(key);
        else
            _pressedKeys.Remove(key);
    }

    private static bool Matches(Key key, Key keyboard, GamepadInput pad) =>
        SettingsMenu.KeyBindings.KeyMatches(key, keyboard, pad);

    /// <summary>Call on key press with the client car's control (may be null).</summary>
    /// <param name="lockTarget">
    /// Resolves a lock slot (0-based, in sidebar order) to the opponent's stable player index, or
    /// -1 when that slot holds no lockable opponent. Null when there is nothing to lock onto.
    /// </param>
    public void KeyPressed(Key key, Control? control, bool canTargetCars, Func<int, int>? lockTarget)
    {
        var bindings = SettingsMenu.Bindings;

        // Track pressed keys and update movement state before handling
        // non-movement keys.
        var firstPress = _pressedKeys.Add(key);
        UpdateControlState(control);

        if (firstPress && Matches(key, bindings.ToggleSFX, bindings.PadToggleSFX))
            SettingsMenu.ToggleSfxMute();

        if (firstPress && Matches(key, bindings.RadarZoomIn, bindings.PadRadarZoomIn))
            RadarZoom.ZoomIn();

        if (firstPress && Matches(key, bindings.RadarZoomOut, bindings.PadRadarZoomOut))
            RadarZoom.ZoomOut();

        if (control is null)
            return;

        if (Matches(key, bindings.Enter, bindings.PadEnter))
            control.Enter = true;

        if (Matches(key, bindings.LookBack, bindings.PadLookBack))
            control.Lookback = -1;

        if (Matches(key, bindings.LookLeft, bindings.PadLookLeft))
            control.Lookback = 3;

        if (Matches(key, bindings.LookRight, bindings.PadLookRight))
            control.Lookback = 2;

        if (Matches(key, bindings.ToggleArrace, bindings.PadToggleArrace))
        {
            control.Arrace = canTargetCars && !control.Arrace;
            // Turning the car targeting on by hand starts from the automatic pick, not from
            // whatever slot was locked when it was last switched off.
            if (!control.Arrace)
                control.ArrowLock = -1;
        }

        if (firstPress && canTargetCars)
        {
            var slots = bindings.LockSlots;

            for (var slot = 0; slot < slots.Length; slot++)
            {
                if (!Matches(key, slots[slot], bindings.PadLockSlots[slot]))
                    continue;
                var target = lockTarget?.Invoke(slot) ?? -1;

                if (target < 0)
                    break;
                // Locking implies targeting; pressing the same digit again releases it.
                control.ArrowLock = control.ArrowLock == target ? -1 : target;
                control.Arrace = true;

                break;
            }
        }

        if (Matches(key, bindings.ToggleRadar, bindings.PadToggleRadar))
            control.Radar = !control.Radar;
    }

    /// <summary>Call on key release with the client car's control (may be null).</summary>
    public void KeyReleased(Key key, Control? control)
    {
        var bindings = SettingsMenu.Bindings;

        _pressedKeys.Remove(key);
        UpdateControlState(control);

        if (control is null)
            return;

        if (key == Key.Escape)
        {
            // this seems to be currently unused
            control.Exit = false;
        }

        if (Matches(key, bindings.LookBack, bindings.PadLookBack)
            || Matches(key, bindings.LookLeft, bindings.PadLookLeft)
            || Matches(key, bindings.LookRight, bindings.PadLookRight))
            control.Lookback = 0;
    }

    private void UpdateControlState(Control? control)
    {
        if (control is null)
            return;

        var bindings = SettingsMenu.Bindings;

        bool acceleratePressed = Pressed(bindings.Accelerate, bindings.PadAccelerate);
        bool brakePressed = Pressed(bindings.Brake, bindings.PadBrake);
        bool turnLeftPressed = Pressed(bindings.TurnLeft, bindings.PadTurnLeft);
        bool turnRightPressed = Pressed(bindings.TurnRight, bindings.PadTurnRight);
        bool aerialBouncePressed = _airborne && Pressed(bindings.AerialBounce, bindings.PadAerialBounce);
        bool aerialStrafePressed = Pressed(bindings.AerialStrafe, bindings.PadAerialStrafe);
        bool handbrakePressed = Pressed(bindings.Handbrake, bindings.PadHandbrake);
        var driving = !_freelook || CarCamHeld;

        // apply Up/Down controls
        control.Up = driving && (acceleratePressed || aerialBouncePressed);
        control.Down = driving && (brakePressed || aerialBouncePressed);
        control.Left = driving && (turnLeftPressed || aerialStrafePressed);
        control.Right = driving && (turnRightPressed || aerialStrafePressed);
        control.Handb = handbrakePressed;
        var gamemodeKeys = bindings.GamemodeActionKeys;
        var gamemodePads = bindings.PadGamemodeActionKeys;
        for (var i = 0; i < gamemodeKeys.Length; i++)
            control.SetGamemodeAction(i, driving && Pressed(gamemodeKeys[i], gamemodePads[i]));
    }
}
