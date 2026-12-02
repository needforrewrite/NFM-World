using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;

namespace NFMWorld.UI.Hud;

/// <summary>
/// The time-trial ghost list: who is in the run, their recorded time, and the split difference
/// at the player's latest checkpoint. Drawn outside the HUD skin so every skin shows the same
/// information.
/// </summary>
internal sealed class RaceGhosts : Component
{
    private const int MaxRows = 6;
    private const float PanelWidth = 268;
    private const float RowHeight = 23;
    private const float HeaderHeight = 30;
    private const float Padding = 12;
    private const float Margin = 24;

    private readonly UiState.RaceState _race;

    public RaceGhosts(UiState.RaceState race)
    {
        _race = race;
        Styles = Sx.Styles(
            position: Position.Absolute,
            left: 0,
            top: 0,
            width: 100.Percent(),
            height: 100.Percent(),
            flexShrink: 0,
            pointerEvents: false
        );
    }

    protected override void RenderContent(Vector2 position, Vector2 size)
    {
        _ = _race.PresentationRevision.Value;
        var ghosts = _race.Ghosts;

        if (!_race.TimeTrial || ghosts.Count == 0 || _race.IsPreview || _race.Paused.Value)

            return;

        var scale = Math.Clamp(MathF.Min(size.X / 1920f, size.Y / 1080f), 0.75f, 1.35f);
        var rows = Math.Min(ghosts.Count, MaxRows);
        var width = PanelWidth * scale;
        var height = (HeaderHeight + rows * RowHeight + Padding * 2 + (ghosts.Count > MaxRows ? RowHeight : 0)) * scale;
        var x = position.X + size.X - width - Margin * scale;
        var y = position.Y + size.Y - height - Margin * scale;

        G.SetColor(new Color(8, 18, 36, 206));
        G.FillRoundedRect((int)x, (int)y, (int)width, (int)height, 8, 8, 8, 8);
        G.SetColor(Theme.MenuBorder);
        G.SetStrokeWidth(MathF.Max(1, scale));
        G.DrawRoundedRect((int)x, (int)y, (int)width, (int)height, 8, 8, 8, 8);

        var title = new Font(FontFamily.Adventure, FontStyle.Bold, 15 * scale);
        G.SetFont(title);
        G.SetColor(Theme.MenuBlue);
        G.DrawString("GHOSTS", (int)(x + Padding * scale), (int)(y + Padding * scale + 4 * scale));

        var font = new Font(FontFamily.NotoSans, FontStyle.Bold, 12 * scale);
        var small = new Font(FontFamily.NotoSans, FontStyle.Plain, 10.5f * scale);
        var rowY = y + Padding * scale + HeaderHeight * scale;

        for (var i = 0; i < rows; i++)
        {
            var ghost = ghosts[i];
            var textY = rowY + RowHeight * scale * i;
            G.SetFont(font);
            G.SetColor(ghost.Finished ? Theme.TextSecondary : Theme.TextPrimary);
            G.DrawString(Truncate(G, ghost.Name, width * 0.45f), (int)(x + Padding * scale), (int)textY);

            G.SetFont(small);
            G.SetColor(Theme.MenuTextBlue);
            G.DrawString(FormatTicks(ghost.TotalTicks), (int)(x + width * 0.48f), (int)(textY + 1 * scale));

            if (ghost.DeltaMilliseconds is { } delta)
            {
                G.SetColor(delta > 0 ? Theme.Danger : delta < 0 ? Theme.Success : Theme.TextMuted);
                G.DrawString(
                    (delta > 0 ? "+" : delta < 0 ? "-" : " ") + FormatMilliseconds(Math.Abs(delta)),
                    (int)(x + width * 0.7f),
                    (int)(textY + 1 * scale)
                );
            }
            else
            {
                G.SetColor(Theme.TextFaint);
                G.DrawString("--", (int)(x + width * 0.7f), (int)(textY + 1 * scale));
            }
        }

        if (ghosts.Count > MaxRows)
        {
            G.SetFont(small);
            G.SetColor(Theme.TextMuted);
            G.DrawString(
                $"+{ghosts.Count - MaxRows} more",
                (int)(x + Padding * scale),
                (int)(rowY + RowHeight * scale * rows)
            );
        }
    }

    private static string Truncate(IGraphics g, string text, float width)
    {
        if (g.GetFontMetrics().MeasureText(text).X <= width)

            return text;

        var length = text.Length;

        while (length > 1 && g.GetFontMetrics().MeasureText(text[..length] + "…").X > width)
            length--;

        return text[..length] + "…";
    }

    private static string FormatTicks(int ticks)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, ticks) / (double)Physics.TargetTps);

        return time.ToString(@"m\:ss\.fff");
    }

    private static string FormatMilliseconds(int milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Abs(milliseconds));

        return time.ToString(@"s\.fff");
    }
}
