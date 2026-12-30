using System.Diagnostics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorldLibrary;
using NFMWorldLibrary.Hud;
using NFMWorld.UI.Hud;
using NFMWorld.Audio.Voice;
using NFMWorld.ClayDom.Events;
using NFMWorld.Reactor;

namespace NFMWorld.UI.Components;

public sealed class ClassicHud(IHudData race) : Component
{
    private const float ArrowSwitchDuration = 0.15f;

    private IImage? _damage = HudImages.TryLoad("data/images/damage.hud.svg", SnapMultiplier(), 225);
    private IImage? _power = HudImages.TryLoad("data/images/power.hud.svg", SnapMultiplier(), 225);
    private Color3 _svgSnap = World.Snap;
    private long _lastFrame = Stopwatch.GetTimestamp();
    private float _clock;
    private float _arrowAngle;
    private float _arrowSwitchTimeRemaining;
    private bool _hadArrow;
    private int? _arrowTargetPlayerIndex;
    private float _oppRightRel;
    private float _oppTopRel;
    private float _oppScale;
    private float _oppBottomRel;

    private IHudData Race => race;

    protected override void RenderContent(Vector2 position, Vector2 size)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp((float)Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0, 0.1f);
        _lastFrame = now;
        if (!Race.Paused)
            _clock += dt;
        var scale = MathF.Min(size.X / 960, size.Y / 540) * HudScaleSettings.ClassicDefault * SettingsMenu.HudScale;

        if (scale <= 0)
            return;
        var bounds = HudSafeZone.Bounds(position, size);
        position = new Vector2(bounds.X, bounds.Y);
        size = new Vector2(bounds.Width, bounds.Height);

        if (_svgSnap != World.Snap)
        {
            if (_damage is not null)
                _damage = HudImages.TryLoad("data/images/damage.hud.svg", SnapMultiplier(), 225);
            if (_power is not null)
                _power = HudImages.TryLoad("data/images/power.hud.svg", SnapMultiplier(), 225);
            _svgSnap = World.Snap;
        }

        G.SaveState();

        try
        {
            var left = position.X;
            var top = position.Y;
            var right = position.X + size.X;
            if (Race.TotalLaps > 0)
                Text($"LAP: {Race.Lap} / {Race.TotalLaps}", left + 14 * scale, top + 5 * scale, scale, adventure: true);

            if (!Race.TimeTrial)
            {
                var wastedX = left + (Race.TotalLaps > 0 ? 128 : 14) * scale;
                Text(
                    $"WASTED: {Race.Wasted} / {Race.Opponents}",
                    wastedX,
                    top + 5 * scale,
                    scale,
                    adventure: true
                );

                if (Race.Frags >= 0)
                    Text(
                        $"FRAGS: {Race.Frags}",
                        wastedX + 130 * scale,
                        top + 5 * scale,
                        scale,
                        adventure: true
                    );
            }

            if (Race.HasPosition)
                PositionReadout(left + 30 * scale, top + 18 * scale, scale);

            if (Race.TimeTrial)
            {
                var timerY = top + (Race.HasPosition ? 49 : 30) * scale;
                Text("TIME TRIAL", left + 14 * scale, timerY, scale, adventure: true);
                Digits(HudText.FormatTime(Race.LapTimeMs), left + 14 * scale, timerY + 16 * scale, 22 * scale);
                var radarMargin = SettingsMenu.HudRadar && Race.ClientPosition is not null
                    ? (RaceOverlays.RadarSize + 8) * HudScaleSettings.Default / HudScaleSettings.ClassicDefault
                    : 0;
                LapTable(left + 14 * scale, timerY + 46 * scale, top + size.Y - (radarMargin + 8) * scale, scale);
            }
            else if (Race.MatchTimeMs >= 0)
            {
                var timerY = top + (Race.HasPosition ? 49 : 30) * scale;
                Text("TIME", left + 14 * scale, timerY, scale, adventure: true);
                Digits(HudText.FormatClock(Race.MatchTimeMs), left + 14 * scale, timerY + 16 * scale, 22 * scale);
            }

            var speedX = left + size.X / 2;
            var speedY = top + size.Y - 55 * scale;
            var speed = Race.SpeedKmh;

            if (Race.IsPreview || SettingsMenu.HudClassicMeters)
            {
                Digits($"{speed}", speedX, speedY, 30 * scale, center: true);
                Text("KM/H", speedX, speedY + 34 * scale, scale, adventure: true, center: true);

                Meter(_damage, right - 166 * scale, top + 5 * scale, scale, Race.DamageFraction, true);
                Meter(_power, right - 166 * scale, top + 24 * scale, scale, Race.PowerFraction, false);
            }

            if (Race.RespawnSeconds >= 0)
                Text(
                    $"Respawning in... {Race.RespawnSeconds}",
                    position.X + size.X / 2,
                    position.Y + size.Y * 0.35f,
                    scale * 1.5f,
                    adventure: true,
                    center: true,
                    color: new Color(20, 20, 120)
                );

            Arrow(position, size, scale, Race.Paused ? 0 : dt);

            var opponentScale = scale * 0.62f;
            var opponentRight = right - 8 * scale;
            var opponentTop = top + 80 * scale;
            var opponentBottom = top + size.Y - 30 * scale;

            if (Race.TimeTrial && SettingsMenu.HudOpponents && !Race.Paused && !Race.IsPreview)
                GhostStandings(opponentRight - 124 * opponentScale, opponentTop, opponentBottom, opponentScale);
            else if ((Race.IsPreview || SettingsMenu.HudOpponents) && !Race.TimeTrial && Race.Racers.Count > 1)
            {
                var y = opponentTop;
                _oppRightRel = opponentRight - position.X;
                _oppTopRel = opponentTop - position.Y;
                _oppScale = opponentScale;
                _oppBottomRel = opponentBottom - position.Y;

                foreach (var racer in Race.Racers)
                {
                    if (racer.Wasted)
                        continue;

                    // No partial rows: stop once the row plus its bar would not fit above the HUD's bottom margin.

                    if (y + 29 * opponentScale > opponentBottom)
                        break;

                    if (racer.Team is { } team)
                    {
                        G.SetColor((Color)team.Color);
                        G.FillRect(
                            (int)(opponentRight - 142 * opponentScale),
                            (int)y,
                            Math.Max(2, (int)(6 * opponentScale)),
                            (int)(24 * opponentScale)
                        );
                    }

                    if (racer.IsClient || racer.Team is not null)
                    {
                        G.SetColor(
                            racer.Team is { } side
                                ? (Color)side.Color with { A = racer.IsClient ? (byte)170 : (byte)75 }
                                : Snap(new Color(90, 195, 255, 60))
                        );
                        G.FillRect(
                            (int)(opponentRight - 136 * opponentScale),
                            (int)y,
                            (int)(136 * opponentScale),
                            (int)(24 * opponentScale)
                        );
                    }

                    // The digit comes from the phase, which numbered opponents in the same order
                    // the lock keys resolve, so this can never drift from what a key does. Past the
                    // tenth opponent there is no key, so show nothing rather than repeat a digit.
                    var key = racer.LockSlot is > 0 and <= 10 ? $"{racer.LockSlot % 10}" : "";
                    Text(key, opponentRight - 134 * opponentScale, y, opponentScale, color: new Color(20, 20, 120));
                    Text(
                        Ordinal(racer.Position),
                        opponentRight - 124 * opponentScale,
                        y + 5 * opponentScale,
                        opponentScale,
                        color: new Color(20, 20, 120)
                    );
                    Text(
                        racer.Name,
                        opponentRight - 96 * opponentScale,
                        y,
                        opponentScale,
                        color: racer.Speaking ? new Color(30, 160, 60) : null,
                        maxWidth: racer.Frags >= 0 ? 70 * opponentScale : null
                    );
                    if (racer.ServerMuted)
                        Text("!", opponentRight - 24 * opponentScale, y, opponentScale, color: new Color(200, 40, 40));
                    else if (racer.VoiceMutedByMe)
                        Text("x", opponentRight - 24 * opponentScale, y, opponentScale, color: new Color(200, 40, 40));
                    if (racer.Frags >= 0)
                        Text(
                            racer.Frags.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            opponentRight - 16 * opponentScale,
                            y,
                            opponentScale,
                            color: new Color(20, 20, 120)
                        );
                    var barX = opponentRight - 102 * opponentScale;
                    var barY = y + 15 * opponentScale;
                    G.SetColor(new Color(0, 0, 0));
                    G.FillRect((int)barX, (int)barY, (int)(88 * opponentScale), Math.Max(1, (int)(7 * opponentScale)));
                    G.SetColor(Snap(190, 240, 245));
                    G.FillRect(
                        (int)(barX + opponentScale),
                        (int)(barY + opponentScale),
                        (int)(86 * opponentScale),
                        Math.Max(1, (int)(5 * opponentScale))
                    );
                    G.SetColor(DamageColor(racer.Damage, blink: false));
                    G.FillRect(
                        (int)(barX + opponentScale),
                        (int)(barY + opponentScale),
                        (int)(86 * opponentScale * Clamp(racer.Damage)),
                        Math.Max(1, (int)(5 * opponentScale))
                    );
                    y += 29 * opponentScale;
                }
            }
        }
        finally
        {
            G.RestoreState();
        }
    }

    protected override void OnMousePressed(MouseEvent @event)
    {
        base.OnMousePressed(@event);

        if (Race.TimeTrial || Race.Racers.Count <= 1 || _oppScale <= 0)
            return;
        var rel = @event.RelativePosition;

        if (rel.X < _oppRightRel - 136 * _oppScale || rel.X > _oppRightRel)
            return;
        if (rel.Y < _oppTopRel || rel.Y > _oppBottomRel)
            return;
        var y = _oppTopRel;

        foreach (var racer in Race.Racers)
        {
            if (racer.Wasted)
                continue;

            if (y + 29 * _oppScale > _oppBottomRel)
                break;

            if (rel.Y >= y && rel.Y < y + 29 * _oppScale)
            {
                if (!racer.IsClient)
                    VoiceService.ToggleMuteRequested?.Invoke(racer.PlayerId, racer.AccountId);

                return;
            }

            y += 29 * _oppScale;
        }
    }

    private void GhostStandings(float x, float y, float bottom, float scale)
    {
        var rowHeight = 29 * scale;
        var nameX = x + 28 * scale;
        var ranks = new Color(20, 20, 120);
        var showPlayer = Race.HasPosition;

        foreach (var ghost in Race.Ghosts.OrderBy(ghost => ghost.Position))
        {
            if (y + rowHeight > bottom)
                break;

            if (showPlayer && Race.Position <= ghost.Position)
            {
                DrawPlayer();
                showPlayer = false;
                y += rowHeight;
            }

            if (y + (showPlayer ? 2 : 1) * rowHeight > bottom)
                break;

            Text(Ordinal(ghost.Position), x, y + 5 * scale, scale, color: ranks);
            Text(ghost.Name, nameX, y, scale, maxWidth: 96 * scale);
            Text(HudText.FormatTime((int)(ghost.TotalTicks * 1000.0 / Physics.TargetTps)), nameX, y + 14 * scale, scale);

            if (ghost.DeltaMilliseconds is { } delta)
            {
                var color = delta > 0 ? new Color(160, 25, 30) : delta < 0 ? new Color(0, 100, 54) : ranks;
                Text(
                    FormattableString.Invariant($"{delta / 1000.0:+0.000;-0.000;0.000}"),
                    nameX + 52 * scale,
                    y + 14 * scale,
                    scale,
                    color: color
                );
            }

            y += rowHeight;
        }

        if (showPlayer && y + rowHeight <= bottom)
            DrawPlayer();

        void DrawPlayer()
        {
            G.SetColor(Snap(new Color(90, 195, 255, 60)));
            G.FillRect((int)(x - 12 * scale), (int)y, (int)(136 * scale), (int)(27 * scale));
            Text(Ordinal(Race.Position), x, y + 5 * scale, scale, color: ranks);
            Text("You", nameX, y, scale);
            Text(HudText.FormatTime(Race.LapTimeMs), nameX, y + 14 * scale, scale);
        }
    }

    private void LapTable(float x, float y, float bottom, float scale)
    {
        const float rowSize = 14;
        var rowHeight = rowSize * scale;

        if (bottom - y < rowHeight)
            return;

        var splits = Race.LapSplits;
        var completed = Math.Max(0, splits.Count - 1);
        var rows = Math.Min(completed, (int)((bottom - y) / rowHeight) - 1);

        var width = 148 * scale;
        var height = rowHeight * (rows + 1);
        var firstDivider = x + 28 * scale;
        var secondDivider = x + 88 * scale;
        var border = new Color(193, 169, 99);
        var heading = new Color(250, 223, 145);

        G.SetColor(new Color(10, 17, 35, 222));
        G.FillRect((int)x, (int)y, (int)width, (int)height);
        G.SetColor(new Color(24, 35, 64));
        G.FillRect((int)x, (int)y, (int)width, (int)rowHeight);
        G.SetColor(border);
        G.SetStrokeWidth(MathF.Max(1, scale * 0.5f));
        G.DrawRect((int)x, (int)y, (int)width, (int)height);
        G.DrawLine((int)firstDivider, (int)y, (int)firstDivider, (int)(y + height));
        G.DrawLine((int)secondDivider, (int)y, (int)secondDivider, (int)(y + height));

        G.SetFont(new Font(FontFamily.DroidSans, FontStyle.Bold, 8.8f * scale));
        var metrics = G.GetFontMetrics();
        DrawRow("Lap", "Lap time", "Split time", y, heading);
        var total = 0;

        for (var lap = 0; lap < completed; lap++)
        {
            total += splits[lap];

            if (lap < completed - rows)
                continue;

            var rowY = y + (lap - (completed - rows) + 1) * rowHeight;
            G.SetColor(border);
            G.DrawLine((int)x, (int)rowY, (int)(x + width), (int)rowY);
            DrawRow($"{lap + 1}", HudText.FormatTime(splits[lap]), HudText.FormatTime(total), rowY, Color.White);
        }

        void DrawRow(string lap, string time, string split, float rowY, Color color)
        {
            var baseline = rowY + (rowHeight + metrics.LineHeight) * 0.5f - scale;
            G.SetColor(color);
            DrawCell(lap, x + 14 * scale, baseline);
            DrawCell(time, firstDivider + 30 * scale, baseline);
            DrawCell(split, secondDivider + 30 * scale, baseline);
        }

        void DrawCell(string text, float center, float baseline)
            => G.DrawString(text, (int)(center - metrics.MeasureText(text).X * 0.5f), (int)baseline);
    }

    private void Meter(IImage? image, float x, float y, float scale, float value, bool damage)
    {
        const float width = 156;
        const float artWidth = 1403.6f;
        const float height = width * 134.36f / artWidth;
        // Shared transparent opening in the current meter artwork.
        var fillX = x + width * 491.88f / artWidth * scale;
        var fillY = y + width * 28.08f / artWidth * scale;
        var fillWidth = width * (1313.48f - 491.88f) / artWidth * scale;
        var fillHeight = width * (103.51f - 28.08f) / artWidth * scale;
        G.SetColor(Snap(new Color(190, 225, 230, 90)));
        G.FillRect((int)fillX, (int)fillY, (int)MathF.Ceiling(fillWidth), (int)MathF.Ceiling(fillHeight));
        G.SetColor(damage ? DamageColor(value) : Snap(RaceMeterColors.Power(value)));
        if (value > 0)
            G.FillRect((int)fillX, (int)fillY, (int)MathF.Ceiling(fillWidth * value), (int)MathF.Ceiling(fillHeight));
        if (image is not null)
            G.DrawImage(image, (int)x, (int)y, (int)(width * scale), (int)(height * scale));
    }

    private Color DamageColor(float damage, bool blink = true)
    {
        var amount = (int)(98 * damage);

        if (blink && amount > 70 && SettingsMenu.HudFlash)
        {
            var period = (168 - amount * 1.5f) / 30;
            var phase = _clock % period;

            if (phase < 10f / 30 && (int)(phase * 30) % 2 == 0)
                return Snap(RaceMeterColors.Damage(damage, highlighted: true));
        }

        return Snap(RaceMeterColors.Damage(damage));
    }

    private void Arrow(Vector2 position, Vector2 size, float scale, float dt)
    {
        if (Race.Spectating)
        {
            _hadArrow = false;
            Text(
                $"Spectating: {Race.ArrowTarget}",
                position.X + size.X / 2,
                position.Y + 3 * scale,
                scale,
                center: true,
                color: new Color(20, 20, 120)
            );

            return;
        }

        var angle = Race.ArrowAngle ?? (Race.IsPreview ? 0f : (float?)null);

        if (angle is not { } target)
        {
            _hadArrow = false;

            return;
        }

        var targetPlayerIndex = Race.ArrowTargetPlayerIndex;
        var targetChanged = targetPlayerIndex.HasValue && targetPlayerIndex != _arrowTargetPlayerIndex;

        if (!_hadArrow || targetChanged)
        {
            if (_hadArrow && _arrowTargetPlayerIndex.HasValue && !Race.ArrowLocked)
                _arrowSwitchTimeRemaining = ArrowSwitchDuration;
            else
            {
                _arrowAngle = target;
                _arrowSwitchTimeRemaining = 0;
            }
        }

        _hadArrow = true;
        _arrowTargetPlayerIndex = targetPlayerIndex;

        if (targetPlayerIndex.HasValue && !Race.ArrowLocked && _arrowSwitchTimeRemaining > 0.0001f)
        {
            _arrowAngle = float.Lerp(_arrowAngle, target, Math.Min(dt / _arrowSwitchTimeRemaining, 1));
            _arrowSwitchTimeRemaining = Math.Max(0, _arrowSwitchTimeRemaining - dt);
        }
        else
        {
            _arrowSwitchTimeRemaining = 0;
            _arrowAngle += Math.Clamp(target - _arrowAngle, -300 * dt, 300 * dt);
        }

        var center = position.X + size.X / 2;
        var top = position.Y;
        if (Race.ArrowAtCars)
            Text(
                Race.ArrowLocked ? $"< {Race.ArrowTarget} >" : $"[ {Race.ArrowTarget} ]",
                center,
                top + 3 * scale,
                scale,
                center: true,
                color: new Color(20, 20, 120)
            );

        if (!Race.IsPreview && !Race.ArrowAtCars && MathF.Abs(_arrowAngle) <= 7)
            return;

        // xtGraphics.arrow: rotate its seven X/Z vertices, then project at y=-90.
        ReadOnlySpan<float> xs = [0, -35, -15, -15, 15, 15, 35];
        ReadOnlySpan<float> zs = [110, 50, 50, -50, -50, 50, 50];
        Span<int> px = stackalloc int[7];
        Span<int> py = stackalloc int[7];
        var radians = _arrowAngle * (MathF.PI / 180);
        var sin = MathF.Sin(radians);
        var cos = MathF.Cos(radians);

        for (var i = 0; i < xs.Length; i++)
        {
            var x = xs[i] * cos + zs[i] * sin;
            var z = 700 - xs[i] * sin + zs[i] * cos;
            px[i] = (int)(center + x * 400 / z * scale);
            py[i] = (int)(top + (200 - 290 * 400 / z) * scale);
        }

        var turn = MathF.Abs(_arrowAngle);
        // A locked arrow takes the palette of the car it is following (phy's alocked), so you can
        // tell at a glance that it is no longer picking for itself.
        var locked = Race.ArrowLocked;
        G.SetColor(
            locked ? Snap(255, 128, 0) :
            Race.ArrowAtCars ? Snap(159, 207, 255) :
            Snap((int)(190 + 65 * Math.Clamp((turn - 90) / 50, 0, 1)), 255, 0)
        );
        G.FillPolygon(px, py, 7);
        G.SetColor(locked ? Snap(160, 70, 0) : Race.ArrowAtCars ? Snap(120, 114, 255) : Snap(115, 170, 0));
        G.SetStrokeWidth(MathF.Max(1, scale));
        G.DrawPolygon(px, py, 7);
    }

    private void PositionReadout(float x, float y, float scale)
    {
        const string label = "POSITION:";
        var valueFont = new Font(FontFamily.Adventure, FontStyle.Bold, 22 * scale);
        var baseline = y + G.GetFontMetrics(new Font(FontFamily.Adventure, FontStyle.Bold, 18 * scale)).LineHeight;
        G.SetFont(new Font(FontFamily.Adventure, FontStyle.Bold, 11 * scale));
        var labelWidth = G.GetFontMetrics().MeasureText(label).X;
        G.SetColor(new Color(0, 0, 0));
        G.DrawStringOutlined(label, (int)x, (int)baseline, Snap(new Color(220, 245, 255, 170)), 0.5f * scale);
        G.SetFont(valueFont);
        var number = $"{Race.Position}";
        var numberX = x + labelWidth + 6 * scale;
        var numberWidth = G.GetFontMetrics().MeasureText(number).X;
        G.SetColor(Snap(25, 35, 145));
        G.DrawStringOutlined(
            number,
            (int)numberX,
            (int)(baseline + 8 * scale),
            Snap(new Color(220, 245, 255, 170)),
            0.5f * scale
        );
        G.SetFont(new Font(FontFamily.Adventure, FontStyle.Bold, 9 * scale));
        G.SetColor(new Color(0, 0, 0));
        G.DrawStringOutlined(
            OrdinalSuffix(Race.Position),
            (int)(numberX + numberWidth + 6 * scale),
            (int)(baseline - 5 * scale),
            Snap(new Color(220, 245, 255, 170)),
            0.5f * scale
        );
    }

    private static Vector3 SnapMultiplier() => new(1 + World.Snap.R / 100f, 1 + World.Snap.G / 100f, 1 + World.Snap.B / 100f);

    private static Color Snap(Color color) => HudColorSnap.Apply(color, World.Snap);

    private static Color Snap(int r, int g, int b) => Snap(new Color(r, g, b));

    private static void Text(
        string text,
        float x,
        float y,
        float scale,
        bool adventure = false,
        bool center = false,
        Color? color = null,
        float? maxWidth = null
    )
    {
        G.SetFont(new Font(adventure ? FontFamily.Adventure : FontFamily.DroidSans, FontStyle.Bold, 11 * scale));
        G.SetColor(Snap(color ?? new Color(0, 0, 0)));
        var metrics = G.GetFontMetrics();

        if (maxWidth is { } width && metrics.MeasureText(text).X > width)
        {
            var length = text.Length;
            while (length > 0 && metrics.MeasureText(text[..length] + "…").X > width)
                length--;
            text = text[..length] + "…";
        }

        if (center)
            x -= metrics.MeasureText(text).X / 2f;
        G.DrawStringOutlined(text, (int)x, (int)(y + metrics.LineHeight), Snap(new Color(220, 245, 255, 170)), 0.5f * scale);
    }

    private static void Digits(string text, float x, float y, float fontSize, bool center = false)
    {
        G.SetFont(new Font(FontFamily.Adventure, FontStyle.Bold, fontSize));
        G.SetColor(Snap(25, 35, 145));
        var metrics = G.GetFontMetrics();
        if (center)
            x -= metrics.MeasureText(text).X / 2;
        G.DrawStringOutlined(text, (int)x, (int)(y + metrics.LineHeight), Snap(220, 245, 255), fontSize / 18);
    }

    private static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    private static string Ordinal(int value) => $"{value}{OrdinalSuffix(value)}";

    private static string OrdinalSuffix(int value) => value % 100 is 11 or 12 or 13
        ? "th"
        : (value % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
}
