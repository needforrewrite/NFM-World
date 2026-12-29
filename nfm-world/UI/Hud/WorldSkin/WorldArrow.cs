using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud.WorldSkin;

/// <summary>Destination arrow: points at the next checkpoint (or the targeted car), eased toward <see cref="IHudData.ArrowAngle"/>.</summary>
internal sealed class WorldArrow(IHudData race) : WorldGadget(race)
{
    private const float DegreesPerSecond = 300;
    private const float CenterY = 68;

    private static readonly Vector2[] Shape =
        [new(0, -31), new(26, 2), new(10, 2), new(10, 29), new(-10, 29), new(-10, 2), new(-26, 2)];

    private static readonly Vector2[] Shaded =
        [new(0, -31), new(0, 29), new(-10, 29), new(-10, 2), new(-26, 2)];

    private static readonly TextStyles Label = Signs.Label(26, outline: 3, align: TextHorizontalAlignment.Center);
    private static readonly TextStyles Distance = Signs.Label(18, outline: 1.5f, align: TextHorizontalAlignment.Center);

    private float _shown;
    private long _lastTicks;
    private int? _targetPlayerIndex;

    public override void Draw(in Canvas canvas)
    {
        var center = canvas.Width / 2;

        // A wasted client has no heading to point from, but still needs the name of the car it is riding.
        if (Race.ArrowAngle is not { } target)
        {
            _lastTicks = 0;
            if (Race.Spectating && Race.ArrowTarget.Length > 0)
                canvas.Text($"Spectating {Race.ArrowTarget}", center, 32, Label);

            return;
        }

        var label = Race.Spectating ? $"Spectating {Race.ArrowTarget}"
            : Race.ArrowAtCars && Race.ArrowTarget.Length > 0 ? Race.ArrowTarget : "CHECKPOINT";
        canvas.Text(label, center, 32, Label);

        Ease(target);
        var (sin, cos) = MathF.SinCos(_shown * MathF.PI / 180);
        Span<Vector2> points = stackalloc Vector2[7];
        Rotate(Shape, points, center, sin, cos);
        canvas.StrokePolygon(points, SignPalette.Ink, 9);
        canvas.FillPolygon(points, Race.ArrowLocked ? new Color(255, 226, 140) : Theme.TextPrimary);
        var shaded = points[..5];
        Rotate(Shaded, shaded, center, sin, cos);
        canvas.FillPolygon(shaded, Race.ArrowLocked ? Theme.Warning : SignPalette.LogoLight);

        if (Race.ArrowDistanceMeters is { } distance)
            canvas.Text($"{(int)distance} M", center, 118, Distance);
    }

    private void Ease(float target)
    {
        var now = System.Environment.TickCount64;
        var player = Race.ArrowTargetPlayerIndex;

        if (_lastTicks == 0 || (player.HasValue && player != _targetPlayerIndex))
            _shown = target;
        else
        {
            var step = DegreesPerSecond * (now - _lastTicks) / 1000f;
            _shown += Math.Clamp(target - _shown, -step, step);
        }

        _lastTicks = now;
        _targetPlayerIndex = player;
    }

    private static void Rotate(ReadOnlySpan<Vector2> shape, Span<Vector2> points, float center, float sin, float cos)
    {
        for (var i = 0; i < shape.Length; i++)
            points[i] = new Vector2(
                center + shape[i].X * cos - shape[i].Y * sin,
                CenterY + shape[i].X * sin + shape[i].Y * cos
            );
    }
}
