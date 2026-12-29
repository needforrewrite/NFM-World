using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud.WorldSkin;

/// <summary>The player's place and lap, with every racer on a board below.</summary>
internal sealed class WorldStandings(IHudData race) : WorldGadget(race)
{
    private const int MaxRows = 8;
    private const float RowPitch = 33;
    private const float RowHeight = 28;
    private const float RowWidth = 252;
    private const float NameWidth = 112;
    private const float BladeLeft = 158;
    private const float BladeLength = 62;

    private static readonly TextStyles Place = Signs.Title(84);
    private static readonly TextStyles Lap = Signs.Label(26, outline: 3);
    private static readonly TextStyles Time = Signs.Label(30, outline: 3);
    private static readonly TextStyles Name = Signs.Label(19);

    private static readonly TextStyles Wasted = Signs.Label(
        15,
        SignPalette.DamageLight,
        1.5f,
        TextHorizontalAlignment.Right
    );

    private readonly Dictionary<string, string> _shortNames = [];
    private float _measuredScale;

    public override void Draw(in Canvas canvas)
    {
        var y = 20f;

        if (Race.HasPosition)
        {
            canvas.Text(Ordinal(Race.Position), 26, y + 72, Place);
            y += 78;
        }

        if (Race.TotalLaps > 0)
        {
            canvas.Text($"LAP {Race.Lap}/{Race.TotalLaps}", 30, y + 26, Lap);
            y += 34;
        }

        if (Race.TimeTrial)
        {
            canvas.Text(HudText.FormatTime(Race.LapTimeMs), 30, y + 28, Time);
            y += 38;
        }

        y += 12;

        if (_measuredScale != canvas.Scale)
        {
            _measuredScale = canvas.Scale;
            _shortNames.Clear();
        }

        // A large HUD scale can leave less room above the radar than there are racers.
        var fitting = (int)((canvas.Height - WorldRadar.Reach - y) / RowPitch);
        var rows = Math.Min(Race.Racers.Count, Math.Clamp(fitting, 1, MaxRows));

        for (var i = 0; i < rows; i++)
        {
            var racer = Race.Racers[i];
            // The player always gets a row: the last one, when their own is cut off.
            if (i == rows - 1)
                for (var j = rows; j < Race.Racers.Count; j++)
                    if (Race.Racers[j].IsClient)
                        racer = Race.Racers[j];
            Row(canvas, y + i * RowPitch, racer);
        }
    }

    private void Row(in Canvas canvas, float y, HudRacer racer)
    {
        var width = racer.IsClient ? RowWidth + 20 : RowWidth;
        var (top, bottom) = racer.IsClient ? (SignPalette.SelectedTop, SignPalette.Selected)
            : racer.Wasted ? (SignPalette.WastedTop, SignPalette.WastedBoard)
            : (SignPalette.BoardTop, SignPalette.Board);
        // Starts off the edge, so only the free end shows an outline.
        canvas.Board(-6, y, width + 6, RowHeight, top, bottom, outline: 2);

        var ink = racer.IsClient ? SignPalette.Ink : Theme.TextPrimary;
        var name = racer.Speaking ? racer.IsClient ? new Color(0, 90, 50) : Theme.Success
            : racer.Wasted && !racer.IsClient ? new Color(170, 180, 200) : ink;
        if (racer.Team is { } team)
            canvas.FillRect(0, y + 2, 33, RowHeight - 4, (Color)team.Color);
        canvas.Text(
            racer.Position.ToString(),
            12,
            y + 21,
            racer.Team is null ? Signs.Label(20, ink) : Signs.Label(20, Theme.TextPrimary, 2)
        );
        canvas.Text(Fit(canvas, racer.Name), 38, y + 21, Name with { ForegroundColor = name });

        if (racer.Wasted)
            canvas.Text("WASTED", BladeLeft + BladeLength, y + 20, Wasted);
        else
            Blade(canvas, y + 14, Math.Clamp(racer.Damage, 0, 1));

        // Mute state first: it says why someone is silent. Otherwise the digit that locks the arrow on.
        var mark = racer.ServerMuted ? "!" : racer.VoiceMutedByMe ? "x"
            : racer.LockSlot > 0 ? (racer.LockSlot % 10).ToString() : "";
        if (mark.Length > 0)
            canvas.Text(mark, RowWidth - 17, y + 20, Signs.Label(14, racer.IsClient ? ink : SignPalette.LogoLight));
    }

    private static void Blade(in Canvas canvas, float y, float damage)
    {
        ReadOnlySpan<Vector2> blade =
        [
            new(BladeLeft, y - 5), new(BladeLeft + BladeLength, y), new(BladeLeft, y + 6)
        ];
        canvas.FillPolygon(blade, SignPalette.Ink);

        if (damage <= 0)
            return;
        var end = BladeLeft + BladeLength * damage;
        ReadOnlySpan<Vector2> filled =
        [
            blade[0], new(end, y - 5 * (1 - damage)), new(end, y + 6 * (1 - damage)), blade[2]
        ];
        canvas.FillPolygon(filled, SignPalette.DamageLight);
    }

    private string Fit(in Canvas canvas, string name)
    {
        if (_shortNames.TryGetValue(name, out var fitted))
            return fitted;
        fitted = name;
        var length = name.Length;
        while (length > 1 && canvas.MeasureText(fitted, Name) > NameWidth)
            fitted = name[..--length].TrimEnd() + "...";

        return _shortNames[name] = fitted;
    }

    private static string Ordinal(int position) => position
                                                   + (position % 100 is 11 or 12 or 13
                                                       ? "TH"
        : (position % 10) switch { 1 => "ST", 2 => "ND", 3 => "RD", _ => "TH" });
}
