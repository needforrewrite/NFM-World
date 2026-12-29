using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud.WorldSkin;

/// <summary>One instrument of the World HUD. It draws itself and knows where on the canvas it belongs.</summary>
internal abstract class WorldGadget(IHudData race)
{
    protected readonly IHudData Race = race;

    protected static bool Radial => SettingsMenu.WorldMeters == WorldMeterStyle.Radial;

    public abstract void Draw(in Canvas canvas);
}

/// <summary>The World race HUD: the logo's lettering and stage signboards, one gadget per instrument.</summary>
internal sealed class WorldHud : Component
{
    // Below this the gadgets would overlap, so a large HUD scale stops growing there.
    private const float MinWidth = 960;
    private const float MinHeight = 520;

    private readonly WorldGadget[] _gadgets;

    public WorldHud(IHudData race)
    {
        _gadgets =
        [
            new WorldStandings(race),
            new WorldArrow(race),
            new WorldMeterBars(race),
            new WorldRadar(race),
            new WorldSpeed(race)
        ];
        Styles = Sx.Styles(width: 100.Percent(), height: 100.Percent(), pointerEvents: false);
    }

    protected override void Paint(in Canvas canvas)
    {
        var fitted = canvas.AtLeast(MinWidth, MinHeight);
        // Strokes and clips set here must not reach the nodes drawn next.
        G.SaveState();

        try
        {
            foreach (var gadget in _gadgets)
                gadget.Draw(fitted);
        }
        finally
        {
            G.RestoreState();
        }
    }
}

/// <summary>Power and damage as checkered bars. The radial variant is part of <see cref="WorldRadar"/>.</summary>
internal sealed class WorldMeterBars(IHudData race) : WorldGadget(race)
{
    private const int Columns = 20;
    private const float Cell = 9.6f;
    private const float BoardWidth = 316;
    private static readonly TextStyles Label = Signs.Label(22, outline: 2);

    public override void Draw(in Canvas canvas)
    {
        if (Radial)
            return;
        Bar(canvas, 18, "POWER", Race.PowerFraction, SignPalette.PowerDark, SignPalette.PowerLight);
        Bar(canvas, 60, "DAMAGE", Race.DamageFraction, SignPalette.DamageDark, SignPalette.DamageLight);
    }

    private static void Bar(in Canvas canvas, float y, string label, float fraction, Color dark, Color light)
    {
        var x = canvas.Width - BoardWidth;
        // Runs past the edge, so only the free end shows an outline.
        canvas.Board(x, y, BoardWidth + 6, 34, SignPalette.BoardTop, SignPalette.Board, cutLeft: true);
        canvas.Text(label, x + 18, y + 26, Label);
        canvas.Meter(x + 120, y + 7, Columns, Cell, fraction, dark, light);
    }
}

internal sealed class WorldSpeed(IHudData race) : WorldGadget(race)
{
    private static readonly TextStyles Number = Signs.Title(104, TextHorizontalAlignment.Right);
    private static readonly TextStyles Unit = Signs.Label(26, outline: 3);

    private int _speed = -1;
    private string _text = "";

    public override void Draw(in Canvas canvas)
    {
        if (_speed != Race.SpeedKmh)
        {
            _speed = Race.SpeedKmh;
            _text = _speed.ToString();
        }

        canvas.Text(_text, canvas.Width - 102, canvas.Height - 28, Number);
        canvas.Text("KM/H", canvas.Width - 90, canvas.Height - 28, Unit);
    }
}
