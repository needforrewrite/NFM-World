using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

/// <summary>What makes a notification a celebration.</summary>
/// <param name="Heading">On the board above the card.</param>
/// <param name="Color">Of the board, the rays and part of the confetti.</param>
/// <param name="Confetti">How many pieces fly.</param>
internal sealed record Unlock(string Heading, Color Color, int Confetti);

/// <summary>The moving parts of an unlock card. Ages are seconds since the card appeared.</summary>
internal static class UnlockFlourish
{
    /// <summary>When the card has landed and the picture and the confetti come out.</summary>
    private const float Landed = 0.28f;

    /// <summary>When nothing that needs a new layout moves any more.</summary>
    public const float Settled = 1f;

    /// <summary>How far to the right of its place the card is.</summary>
    public static float Slide(float age) => 360 * (1 - BackOut(age / 0.42f, 1.1f));

    /// <summary>The size of the picture, from nothing to 1.</summary>
    public static float Pop(float age) => MathF.Max(0, BackOut((age - Landed) / 0.4f, 2.4f));

    /// <summary>Eases to 1, going past it on the way.</summary>
    private static float BackOut(float t, float overshoot)
    {
        t = Math.Clamp(t, 0, 1) - 1;

        return 1 + t * t * ((overshoot + 1) * t + overshoot);
    }

    /// <summary>The board along the top of the card, with a gleam running over it once.</summary>
    public static View Heading(Unlock unlock, Func<float> age, bool paddedCard = true) => Sx.View(
        style: () => UiThemes.Board(Color.Lerp(unlock.Color, Color.White, 0.35f), unlock.Color).Over(
            Sx.Styles(
                position: Position.Relative,
                margin: paddedCard ? (-12, -14, 0, -14) : (0, 0, 0, 0),
                height: 32,
                flexShrink: 0,
                alignItems: Align.Center,
                paddingLeft: 14
            )
        ),
        children:
        [
            new CheckerView(SignPalette.Ink with { A = 45 }, Theme.Transparent, 3)
            {
                Styles = Sx.Styles(
                    position: Position.Absolute,
                    inset: (0, 12, 0, null),
                    width: 66,
                    pointerEvents: false
                )
            },
            Sx.Text(style: () => Signs.Label(18, SignPalette.Ink), text: () => unlock.Heading),
            new Gleam(age) { Styles = Sx.Styles(position: Position.Absolute, inset: 0, pointerEvents: false) }
        ]
    );

    /// <summary>The picture popping out, with rays turning behind it and confetti flying from it.</summary>
    public static View Picture(Unlock unlock, Func<Node> picture, Func<float> age, Func<float> layoutAge) => Sx.View(
        name: () => "Notification picture",
        style: () => Sx.Styles(
            position: Position.Relative,
            width: 64,
            height: 64,
            flexShrink: 0,
            alignItems: Align.Center,
            justifyContent: Justify.Center
        ),
        children:
        [
            new Rays(unlock.Color, age)
            {
                Styles = Sx.Styles(position: Position.Absolute, inset: -11, pointerEvents: false)
            },
            Sx.View(
                style: () => Sx.Styles(
                    position: Position.Relative,
                    width: 64 * Pop(layoutAge()),
                    flexDirection: FlexDirection.Column,
                    justifyContent: Justify.Center
                ),
                children: picture()
            ),
            new Confetti(unlock, age)
            {
                Styles = Sx.Styles(position: Position.Absolute, inset: -220, zIndex: 1, pointerEvents: false)
            }
        ]
    );

    private sealed class Gleam(Func<float> age) : Component
    {
        protected override void Paint(in Canvas canvas)
        {
            var t = (age() - Landed) / 0.7f;

            if (t is <= 0 or >= 1)
                return;
            const float slant = 18, width = 26;
            var x = -width - slant + t * (canvas.Width + width + 2 * slant);
            using var clip = canvas.Clip(0, 0, canvas.Width, canvas.Height);
            canvas.FillPolygon(
                [
                    new Vector2(x + slant, 0), new Vector2(x + slant + width, 0),
                    new Vector2(x + width, canvas.Height), new Vector2(x, canvas.Height)
                ],
                new Color(255, 255, 255, 150)
            );
        }
    }

    internal sealed class Rays(Color color, Func<float> age) : Component
    {
        protected override void Paint(in Canvas canvas)
        {
            const int count = 8;
            var seconds = age();
            var radius = canvas.Width / 2 * Pop(seconds);

            if (radius <= 0)
                return;
            var center = new Vector2(canvas.Width, canvas.Height) / 2;
            var shade = color with { A = 95 };

            for (var i = 0; i < count; i++)
            {
                var angle = i * MathF.Tau / count + seconds * 0.5f;
                canvas.FillPolygon(
                    [center, center + radius * Direction(angle), center + radius * Direction(angle + MathF.PI / count)],
                    shade
                );
            }
        }
    }

    internal sealed class Confetti(Unlock unlock, Func<float> age, float delay = Landed) : Component
    {
        protected override void Paint(in Canvas canvas)
        {
            var t = age() - delay;

            if (t < 0 || t >= 1.6f)
                return;
            var center = new Vector2(canvas.Width, canvas.Height) / 2;
            Span<Vector2> piece = stackalloc Vector2[4];

            for (var i = 0; i < unlock.Confetti; i++)
            {
                var life = 0.9f + 0.7f * Scatter(i, 0);

                if (t >= life)
                    continue;
                // Mostly upwards, slowed by the air and pulled down again.
                var velocity = Direction(-MathF.PI / 2 + (Scatter(i, 1) - 0.5f) * 4.4f) * (140 + 260 * Scatter(i, 2));
                var at = center + velocity * (1 - MathF.Exp(-2.6f * t)) / 2.6f + new Vector2(0, 110 * t * t);
                var size = 3 + 2.5f * Scatter(i, 3);
                var along = Direction(t * (4 + 6 * Scatter(i, 4)) + i) * size;
                // Tumbling: the piece turns its edge to the viewer and back.
                var across = new Vector2(-along.Y, along.X) * MathF.Cos(t * (7 + 8 * Scatter(i, 5)) + i);
                piece[0] = at - along - across;
                piece[1] = at + along - across;
                piece[2] = at + along + across;
                piece[3] = at - along + across;
                var color = (i % 3) switch { 0 => unlock.Color, 1 => SignPalette.SelectedTop, _ => Color.White };
                canvas.FillPolygon(piece, color with { A = (byte)(255 * Math.Clamp((life - t) / 0.35f, 0, 1)) });
            }
        }

        /// <summary>A fixed number from 0 to 1 for a piece, different for every <paramref name="use"/>.</summary>
        private static float Scatter(int piece, int use)
        {
            var value = MathF.Sin(piece * 12.9898f + use * 78.233f) * 43758.547f;

            return value - MathF.Floor(value);
        }
    }

    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
}
