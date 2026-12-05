using System.Diagnostics;

namespace NFMWorld.UI.Hud;

/// <summary>The radar's zoom, shared by every skin's radar. Not persisted: each launch starts at 1x.</summary>
public static class RadarZoom
{
    /// <summary>World units from the car to the radar's edge at 1x.</summary>
    public const float BaseRange = 6000;

    private static readonly float[] Levels = [0.15f, 0.25f, 0.5f, 0.75f, 1, 1.5f, 2, 3];

    private const int DefaultLevel = 3;

    private const double TransitionSeconds = 0.2;

    private static int _level = DefaultLevel;
    private static float _from = Levels[DefaultLevel];
    private static long _startedAt;

    /// <summary>
    /// The zoom factor right now. Sampled from the clock rather than stepped per frame, so every
    /// reader in a frame agrees to well under a pixel and no skin needs an update hook.
    /// </summary>
    private static float Current
    {
        get
        {
            var target = Levels[_level];
            var t = Math.Clamp(Stopwatch.GetElapsedTime(_startedAt).TotalSeconds / TransitionSeconds, 0, 1);

            if (t >= 1)
                return target;

            // Ease out, interpolated in log space so a step looks the same speed zooming in or out.
            var eased = (float)(1 - Math.Pow(1 - t, 3));

            return _from * MathF.Pow(target / _from, eased);
        }
    }

    /// <summary>World units from the car to the radar's edge at the current zoom.</summary>
    public static float Range => BaseRange / Current;

    public static void ZoomIn() => SetLevel(_level + 1);

    public static void ZoomOut() => SetLevel(_level - 1);

    private static void SetLevel(int level)
    {
        level = Math.Clamp(level, 0, Levels.Length - 1);

        if (level == _level)
            return;

        _from = Current;
        _level = level;
        _startedAt = Stopwatch.GetTimestamp();
    }
}
