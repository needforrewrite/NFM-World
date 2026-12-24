using System.Diagnostics;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud;

/// <summary>
/// Flickering blue bar outside every HUD skin for the local player's drowning progress.
/// </summary>
internal sealed class WaterDrownBar : Component
{
    private readonly IHudData _race;
    private long _lastFrame = Stopwatch.GetTimestamp();
    private float _clock;
    private float _lastAmount;
    private bool _recovering;

    public WaterDrownBar(IHudData race)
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
        if (_race.IsPreview)
            return;
        if (_race is UiState.RaceState state && state.Finished.Value)
            return;

        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp((float)Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0, 0.1f);
        _lastFrame = now;
        if (!_race.Paused)
            _clock += dt;

        var amount = Math.Clamp(_race.WaterDamageFraction, 0f, 1f);

        if (amount <= 0)
        {
            _lastAmount = 0;
            _recovering = false;

            return;
        }

        if (amount > _lastAmount + 0.0001f)
            _recovering = false;
        else if (amount < _lastAmount - 0.0001f)
            _recovering = true;
        _lastAmount = amount;

        var scale = MathF.Min(size.X / 960, size.Y / 540) * HudScaleSettings.Default * SettingsMenu.HudScale;

        if (scale <= 0)
            return;

        var bounds = HudSafeZone.Bounds(position, size);
        var width = 260f * scale;
        var height = 11f * scale;
        var x = bounds.X + (bounds.Width - width) * 0.5f;
        var y = bounds.Y + 100f * scale;
        var blink = !_recovering && (int)(_clock * 10f) % 2 == 0;
        var fill = _recovering
            ? new Color(120, 210, 255)
            : blink ? new Color(70, 180, 255) : new Color(180, 235, 255);

        G.SaveState();

        try
        {
            G.SetColor(new Color(8, 25, 55, 190));
            G.FillRect((int)x - 2, (int)y - 2, (int)MathF.Ceiling(width) + 4, (int)MathF.Ceiling(height) + 4);
            G.SetColor(new Color(25, 65, 120, 230));
            G.FillRect((int)x, (int)y, (int)MathF.Ceiling(width), (int)MathF.Ceiling(height));
            G.SetColor(fill);
            G.FillRect((int)x, (int)y, (int)MathF.Ceiling(width * amount), (int)MathF.Ceiling(height));
            G.SetStrokeWidth(MathF.Max(1f, 1.5f * scale));
            G.SetColor(_recovering ? new Color(120, 205, 250) : blink ? new Color(190, 240, 255) : new Color(90, 175, 245));
            G.DrawRect((int)x, (int)y, (int)MathF.Ceiling(width), (int)MathF.Ceiling(height));
        }
        finally
        {
            G.RestoreState();
        }
    }
}
