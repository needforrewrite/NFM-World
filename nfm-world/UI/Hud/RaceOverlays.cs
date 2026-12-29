using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud;

/// <summary>
/// Race overlays drawn outside any HUD skin: name tags over each car, the minimap and the
/// opponent panel. phy-addons' player tags / radar / opponent status, as screen-space draws.
/// </summary>
public sealed class RaceOverlays : Component
{
    internal const float RadarSize = 164;
    private static float RadarRange => RadarZoom.Range;

    /// <summary>Radar corner radius in unscaled pixels; scales with the HUD.</summary>
    private const float CornerRadius = 10;

    /// <summary>Name tag font at the camera's usual follow distance, before the HUD scale.</summary>
    private const float TagFontSize = 20;

    /// <summary>Distance the tag sits above the racer's roof, in world units.</summary>
    private const float TagRoofOffset = 120;

    /// <summary>Depth at which a tag is drawn at full size; farther racers get smaller tags.</summary>
    private const float TagFullSizeDepth = 900;

    /// <summary>Floor for the distance falloff, so distant tags stay readable.</summary>
    private const float TagSmallestScale = 0.85f;

    private readonly IHudData _race;

    private readonly Func<bool> _skinDrawsRadar;

    private readonly Func<bool> _classicSkin;

    private readonly Func<Color3> _snap;

    public RaceOverlays(
        IHudData race,
        Func<bool>? skinDrawsRadar = null,
        Func<bool>? classicSkin = null,
        Func<Color3>? snap = null
    )
    {
        _race = race;
        _skinDrawsRadar = skinDrawsRadar ?? (() => false);
        _classicSkin = classicSkin ?? (() => false);
        _snap = snap ?? (() => default);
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
        if (_race.IsPreview || _race.Paused)
            return;
        G.SaveState();

        try
        {
            if (SettingsMenu.HudRadar && !_skinDrawsRadar())
                DrawRadar(position, size);
            // The standings panel belongs to the skin: ClassicHud and JSON skins each draw their
            // own, so one here would be a second list beside theirs.
            if (SettingsMenu.HudNameTags)
                DrawNameTags(position, size);
        }
        finally
        {
            G.RestoreState();
        }
    }

    /// <summary>
    /// Track outline rotated into the client car's frame, with every racer as a blip.
    /// Mirrors <c>GadgetPainter.radarstat</c>.
    /// </summary>
    private void DrawRadar(Vector2 position, Vector2 size)
    {
        if (_race.ClientPosition is not { } client)
            return;
        var scale = MathF.Min(size.X / 960, size.Y / 540) * HudScaleSettings.Default * SettingsMenu.HudScale;

        if (scale <= 0)
            return;
        var bounds = HudSafeZone.Bounds(position, size);
        var x = bounds.X + 8 * scale;
        var y = bounds.Y + bounds.Height - RadarSize * scale - 8 * scale;
        var w = RadarSize * scale;

        var centerX = w / 2;
        var centerY = w / 2;
        // The car's forward direction is (-sin θ, cos θ); the camera sits behind it at
        // (sin θ, -cos θ), so rotating the world by θ puts forward up on the radar.
        var sin = MathF.Sin(_race.ClientHeading);
        var cos = MathF.Cos(_race.ClientHeading);

        // No background fill: the map is the whole radar, and the clip below rounds it to the
        // frame so its square corners do not poke outside the rounded border.
        var corner = CornerRadius * scale;
        G.IntersectScissor(x, y, w, w, corner);

        if (!RadarPolygons.Draw(
            _race.MapPolygons,
            client.X,
            client.Z,
            sin,
            cos,
            x + centerX,
            y + centerY,
            w,
            RadarRange
        ))
        {
            // No stage polygons: connect the checkpoints into a loop.
            G.SetColor(new Color(190, 220, 245, 180));
            G.SetStrokeWidth(MathF.Max(1, 1.5f * scale));
            var checkpoints = _race.Checkpoints;

            for (var i = 0; i < checkpoints.Count; i++)
            {
                var a = checkpoints[i];
                var b = checkpoints[(i + 1) % checkpoints.Count];
                var pa = ToRadar(a.X, a.Z, client.X, client.Z, sin, cos, centerX, centerY, w);
                var pb = ToRadar(b.X, b.Z, client.X, client.Z, sin, cos, centerX, centerY, w);
                G.DrawLine((int)(x + pa.X), (int)(y + pa.Y), (int)(x + pb.X), (int)(y + pb.Y));
            }
        }

        // Checkpoint the player is heading for.

        if (_race.TargetCheckpoint is { } checkpoint)
        {
            var p = ToRadar(checkpoint.X, checkpoint.Z, client.X, client.Z, sin, cos, centerX, centerY, w);
            G.SetColor(new Color(255, 210, 60, 230));
            G.FillOval((int)(x + p.X - 3 * scale), (int)(y + p.Y - 3 * scale), (int)(6 * scale), (int)(6 * scale));
        }

        var classic = _classicSkin();

        foreach (var marker in _race.Markers)
        {
            if (marker.Wasted || marker.Undead)
                continue;
            var p = ToRadar(marker.X, marker.Z, client.X, client.Z, sin, cos, centerX, centerY, w);

            if (classic)
            {
                DrawBlipTriangle(marker, x + p.X, y + p.Y, scale);

                continue;
            }

            // White for the client among teams, whose colours the usual blue and red could be.
            if (marker.IsClient)
                G.SetColor(marker.Team is null ? new Color(90, 195, 255, 255) : Color.White);
            else
                G.SetColor(marker.Team is { } team ? (Color)team.Color : new Color(244, 90, 70, 255));
            var r = (marker.IsClient ? 4 : 3) * scale;
            G.FillOval((int)(x + p.X - r), (int)(y + p.Y - r), (int)(r * 2), (int)(r * 2));
        }

        G.SetColor(new Color(220, 240, 255, 90));
        G.SetStrokeWidth(MathF.Max(1, scale));
        G.DrawRoundedRect((int)x, (int)y, (int)w, (int)w, corner, corner, corner, corner);
        G.ResetScissor();
    }

    /// <summary>
    /// A pointy blip for the classic radar: filled with the car's 1stColor, outlined with its
    /// 2ndColor, nose pointing along the car's heading in the client's frame. Teams use their colour.
    /// </summary>
    private void DrawBlipTriangle(HudRacerMarker marker, float cx, float cy, float scale)
    {
        // RadarMap.ToRadar maps the car's forward (-sin h, cos h) to (sin(c - h), -cos(c - h)).
        var relative = _race.ClientHeading - marker.Heading;
        var dirX = MathF.Sin(relative);
        var dirY = -MathF.Cos(relative);
        var size = marker.IsClient ? 1.15f : 0.95f;
        var front = 8f * size * scale;
        var back = 4f * size * scale;
        var half = 5f * size * scale;

        Span<int> px = stackalloc int[3];
        Span<int> py = stackalloc int[3];
        px[0] = (int)MathF.Round(cx + dirX * front);
        py[0] = (int)MathF.Round(cy + dirY * front);
        px[1] = (int)MathF.Round(cx - dirX * back + dirY * half);
        py[1] = (int)MathF.Round(cy - dirY * back - dirX * half);
        px[2] = (int)MathF.Round(cx - dirX * back - dirY * half);
        py[2] = (int)MathF.Round(cy - dirY * back + dirX * half);

        var fill = marker.FirstColor is { } first ? (Color)first : new Color(90, 195, 255);
        var outline = marker.SecondColor is { } second ? (Color)second : new Color(20, 20, 20);

        if (marker.Team is { } team)
        {
            fill = (Color)team.Color;
            outline = marker.IsClient ? Color.White : new Color(20, 20, 20);
        }

        G.SetColor(fill);
        G.FillPolygon(px, py, 3);
        G.SetColor(outline);
        G.SetStrokeWidth(MathF.Max(1.5f, 1.75f * scale));
        G.DrawPolygon(px, py, 3);
    }

    /// <summary>
    /// Project each visible racer's roof to the screen and label it. The tag shrinks with distance,
    /// and its bottom edge stays above the projected roof so a distant car is never covered.
    /// </summary>
    private void DrawNameTags(Vector2 position, Vector2 size)
    {
        if (_race.Racers.Count <= 1 || _race.ClientPosition is null)
            return;
        var hudScale = HudScaleSettings.Normalize(SettingsMenu.HudScale);

        if (hudScale <= 0)
            return;
        var classic = _classicSkin();

        foreach (var marker in _race.Markers)
        {
            if (marker.IsClient || marker.Wasted)
                continue;
            if (!Project(
                new Vector3(marker.X, marker.Y - TagRoofOffset, marker.Z),
                out var screen,
                out var depth,
                position,
                size
            ))
                continue;

            var tagScale = hudScale * Math.Clamp(TagFullSizeDepth / depth, TagSmallestScale, 1f);

            if (marker.Team is { } team)
            {
                DrawTeamTag(marker.Name, team, screen, tagScale);

                continue;
            }

            var font = new Font(FontFamily.DroidSans, FontStyle.Bold, TagFontSize * tagScale);
            G.SetFont(font);
            var metrics = G.GetFontMetrics();
            var width = metrics.MeasureText(marker.Name).X;
            var height = metrics.LineHeight;
            var x = screen.X - width / 2;

            if (classic)
            {
                // No plate: the name sits over a small triangle that points down at the car.
                var tipY = screen.Y - 2 * tagScale;
                var triangleHeight = 7 * tagScale;
                var halfWidth = 6 * tagScale;

                Span<int> px = [(int)(screen.X - halfWidth), (int)(screen.X + halfWidth), (int)screen.X];
                Span<int> py = [(int)(tipY - triangleHeight), (int)(tipY - triangleHeight), (int)tipY];
                G.SetColor(Snap(0, 0, 0));
                G.FillPolygon(px, py, 3);
                G.SetColor(Snap(new Color(220, 245, 255, 170)));
                G.SetStrokeWidth(MathF.Max(0.5f, 0.5f * tagScale));
                G.DrawPolygon(px, py, 3);

                var textTop = tipY - triangleHeight - height;
                G.SetColor(Snap(0, 0, 0));
                G.DrawString(marker.Name, (int)x, (int)(textTop + height));
            }
            else
            {
                var padX = 4 * tagScale;
                var textTop = screen.Y - 3 * tagScale - height;
                G.SetColor(new Color(0, 0, 0, 110));
                G.FillRoundedRect(
                    (int)(x - padX),
                    (int)(textTop - 2 * tagScale),
                    (int)(width + 2 * padX),
                    (int)(height + 4 * tagScale),
                    4,
                    4,
                    4,
                    4
                );
                G.SetColor(new Color(235, 245, 255));
                G.DrawString(marker.Name, (int)x, (int)(textTop + height));
            }
        }
    }

    /// <summary>A plate in the team's colour, with the side in words above the name.</summary>
    private static void DrawTeamTag(string name, HudTeam team, Vector2 tip, float scale)
    {
        var side = (team.Member ?? team.Name).ToUpperInvariant();
        var sideFont = new Font(FontFamily.DroidSans, FontStyle.Bold, TagFontSize * 0.6f * scale);
        var nameFont = new Font(FontFamily.DroidSans, FontStyle.Bold, TagFontSize * scale);
        G.SetFont(sideFont);
        var sideMetrics = G.GetFontMetrics();
        var sideWidth = sideMetrics.MeasureText(side).X;
        var sideHeight = sideMetrics.LineHeight;
        G.SetFont(nameFont);
        var nameMetrics = G.GetFontMetrics();
        var nameWidth = nameMetrics.MeasureText(name).X;
        var nameHeight = nameMetrics.LineHeight;

        var pointer = 7 * scale;
        var width = MathF.Max(sideWidth, nameWidth) + 12 * scale;
        var height = sideHeight + nameHeight + 4 * scale;
        var bottom = tip.Y - 2 * scale - pointer;
        var top = bottom - height;
        var plate = (Color)team.Color with { A = 225 };
        var corner = (int)MathF.Max(2, 4 * scale);

        G.SetColor(plate);
        G.FillRoundedRect(
            (int)(tip.X - width / 2),
            (int)top,
            (int)width,
            (int)height,
            corner,
            corner,
            corner,
            corner
        );
        Span<int> px = [(int)(tip.X - pointer), (int)(tip.X + pointer), (int)tip.X];
        Span<int> py = [(int)top + (int)height, (int)top + (int)height, (int)(bottom + pointer)];
        G.FillPolygon(px, py, 3);

        var light = plate.R * 0.299f + plate.G * 0.587f + plate.B * 0.114f > 140;
        G.SetColor(light ? new Color(10, 14, 24) : Color.White);
        G.DrawString(name, (int)(tip.X - nameWidth / 2), (int)(top + 2 * scale + sideHeight + nameHeight));
        G.SetFont(sideFont);
        G.DrawString(side, (int)(tip.X - sideWidth / 2), (int)(top + 2 * scale + sideHeight));
    }

    private bool Project(Vector3 world, out Vector2 screen, out float depth, Vector2 position, Vector2 size)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), _race.ViewProjection);
        screen = default;
        depth = clip.W;

        if (clip.W <= 0.001f)
            return false;
        var ndcX = clip.X / clip.W;
        var ndcY = clip.Y / clip.W;

        if (ndcX is < -1 or > 1 || ndcY is < -1 or > 1)
            return false;
        screen = position + new Vector2((ndcX + 1f) * 0.5f * size.X, (1f - ndcY) * 0.5f * size.Y);

        return true;
    }

    private Color Snap(Color color) => HudColorSnap.Apply(color, _snap());

    private Color Snap(int r, int g, int b) => Snap(new Color(r, g, b));


    // World XZ offset from the car, scaled and rotated so forward maps to the top.
    private static Vector2 ToRadar(
        float x,
        float z,
        float clientX,
        float clientZ,
        float sin,
        float cos,
        float centerX,
        float centerY,
        float size
    )
        => RadarMap.ToRadar(x, z, clientX, clientZ, sin, cos, centerX, centerY, size, RadarRange);
}
