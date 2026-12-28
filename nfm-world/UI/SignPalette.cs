namespace NFMWorld.UI;

/// <summary>Colours of the World HUD and the menus: the logo's blues, painted like stage signboards.</summary>
public static class SignPalette
{
    // Logo lettering
    public static readonly Color LogoLight = new(143, 180, 255);
    public static readonly Color LogoDark = new(91, 134, 201);
    public static readonly Color LogoInk = new(12, 15, 140);

    /// <summary>Every outline, and text on a selected board.</summary>
    public static readonly Color Ink = new(12, 28, 74);

    // Boards, upper and lower half
    public static readonly Color BoardTop = new(53, 107, 181);
    public static readonly Color Board = new(40, 82, 143);
    public static readonly Color HotTop = new(82, 138, 214);
    public static readonly Color Hot = new(60, 108, 178);
    public static readonly Color SelectedTop = new(169, 198, 255);
    public static readonly Color Selected = new(127, 166, 245);
    public static readonly Color SelectedDark = new(95, 139, 232);
    public static readonly Color QuietTop = new(34, 58, 104);
    public static readonly Color Quiet = new(28, 49, 89);
    public static readonly Color WastedTop = new(70, 81, 107);
    public static readonly Color WastedBoard = new(59, 70, 96);

    // Surfaces behind boards and text
    public static readonly Color Panel = new(20, 40, 79);
    public static readonly Color Field = new(12, 28, 61);
    public static readonly Color Row = new(26, 50, 96);

    // Text
    public static readonly Color Pale = new(201, 220, 255);
    public static readonly Color Dim = new(140, 166, 210);

    // Meters: the two checker shades of each
    public static readonly Color EmptyLight = new(26, 53, 102);
    public static readonly Color EmptyDark = new(22, 41, 79);
    public static readonly Color PowerDark = new(79, 140, 255);
    public static readonly Color PowerLight = new(156, 195, 255);
    public static readonly Color DamageDark = new(226, 67, 47);
    public static readonly Color DamageLight = new(255, 138, 92);
}
