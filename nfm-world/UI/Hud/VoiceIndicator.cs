using System.Diagnostics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.ViewModels;

namespace NFMWorld.UI.Hud;

/// <summary>
/// Source-engine style voice panel: the current speakers listed bottom-right, fading out
/// shortly after each stops talking. Drawn outside the HUD skin so every skin gets it.
/// </summary>
internal sealed class VoiceIndicator : Component
{
    private const int MaxRows = 6;
    private const float RowHeight = 23;
    private const float Padding = 10;
    private const float Margin = 24;
    private const float BottomOffset = 124;
    private const double FadeStartSeconds = 0.25;
    private const double VisibleSeconds = 1.4;

    private sealed class Entry
    {
        public required string Name;
        public double LastSeen;
    }

    private readonly UiState.RaceState _race;
    private readonly List<Entry> _entries = [];
    private readonly long _started = Stopwatch.GetTimestamp();

    public VoiceIndicator(UiState.RaceState race)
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

    private double NowSeconds => (double)(Stopwatch.GetTimestamp() - _started) / Stopwatch.Frequency;

    protected override void RenderContent(Vector2 position, Vector2 size)
    {
        _ = _race.PresentationRevision.Value;
        var now = NowSeconds;

        foreach (var racer in _race.Racers)
        {
            if (!racer.Speaking)
                continue;
            var entry = _entries.FirstOrDefault(e => e.Name == racer.Name);

            if (entry is null)
            {
                entry = new Entry { Name = racer.Name };
                _entries.Add(entry);
            }

            entry.LastSeen = now;
        }

        _entries.RemoveAll(e => now - e.LastSeen > VisibleSeconds);
        while (_entries.Count > MaxRows)
            _entries.RemoveAt(0);

        if (_race.IsPreview || _race.Paused.Value || _race.TimeTrial || _entries.Count == 0)
            return;

        var scale = Math.Clamp(MathF.Min(size.X / 1920f, size.Y / 1080f), 0.75f, 1.35f);
        var font = new Font(FontFamily.NotoSans, FontStyle.Bold, 12 * scale);
        G.SetFont(font);
        var textWidth = 0f;
        foreach (var entry in _entries)
            textWidth = Math.Max(textWidth, G.GetFontMetrics(font).MeasureText(entry.Name).X);

        var width = Padding * 2 * scale + 22 * scale + textWidth;
        var height = (Padding * 2 + _entries.Count * RowHeight) * scale;
        var bounds = HudSafeZone.Bounds(position, size);
        var x = bounds.X + bounds.Width - width - Margin * scale;
        // World's speed reaches higher than the other skins' bottom-right gadgets.
        var bottom = _race.Skin.Value == "world" ? 128 * G.Scale * SettingsMenu.HudScale : BottomOffset * scale;
        var y = bounds.Y + bounds.Height - bottom - height;

        static double Fade(double age) => age <= FadeStartSeconds ? 1 : Math.Clamp(
            1 - (age - FadeStartSeconds) / (VisibleSeconds - FadeStartSeconds),
            0,
            1
        );

        var panelAlpha = (byte)(206 * _entries.Max(e => Fade(now - e.LastSeen)));
        var corner = new Vector2(MathF.Round(x), MathF.Round(y));
        var panel = new Vector2(MathF.Round(width), MathF.Round(height));
        CutBox.Fill(corner, panel, 0, 8 * scale, 2 * scale, SignPalette.Panel with { A = panelAlpha });
        CutBox.Stroke(corner, panel, 0, 8 * scale, 2 * scale, SignPalette.Ink with { A = panelAlpha });

        G.SetFont(font);

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var fade = Fade(now - entry.LastSeen);
            var alpha = (byte)(235 * fade);
            var rowY = y + (Padding + i * RowHeight) * scale;
            DrawSpeakerIcon(x + Padding * scale, rowY + RowHeight * scale * 0.5f, scale, new Color(255, 255, 255, alpha));
            G.SetColor(new Color(255, 255, 255, alpha));
            G.DrawString(entry.Name, (int)(x + (Padding + 22) * scale), (int)(rowY + 4 * scale));
        }
    }

    private static void DrawSpeakerIcon(float left, float centerY, float scale, Color color)
    {
        G.SetColor(color);
        G.FillRect((int)left, (int)(centerY - 3 * scale), (int)(4 * scale), (int)(6 * scale));
        G.FillPolygon(
            [(int)(left + 4 * scale), (int)(left + 10 * scale), (int)(left + 10 * scale), (int)(left + 4 * scale)],
            [(int)(centerY - 3 * scale), (int)(centerY - 7 * scale), (int)(centerY + 7 * scale), (int)(centerY + 3 * scale)],
            4
        );

        foreach (var radius in new[] { 9f, 13f })
        {
            var px = new int[7];
            var py = new int[7];

            for (var i = 0; i < px.Length; i++)
            {
                var angle = -0.85 + i * (1.7 / (px.Length - 1));
                px[i] = (int)(left + 10 * scale + Math.Cos(angle) * radius * scale);
                py[i] = (int)(centerY + Math.Sin(angle) * radius * scale);
            }

            G.DrawPolygon(px, py, px.Length);
        }
    }
}
