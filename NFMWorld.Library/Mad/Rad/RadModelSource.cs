using System.Globalization;
using System.Text;

namespace NFMWorldLibrary.Rad;

public static class RadModelSource
{
    public static string Write(Rad3d model, bool isCar)
    {
        var text = new StringBuilder();
        void Add(FormattableString line) => text.AppendLine(line.ToString(CultureInfo.InvariantCulture));

        if (model.RechargedStats is { } recharged)
        {
            AppendStats(text, recharged, isCar);
            text.AppendLine("stats()");
        }

        AppendStats(text, model.Stats, isCar);
        if (model.CastsShadow)
            text.AppendLine("shadow");

        string[] palette = ["1stColor", "2ndColor", "3rdColor", "4thColor"];
        for (var i = 0; i < Math.Min(palette.Length, model.Colors.Count); i++)
            Add($"{palette[i]}({Rgb(model.Colors[i])})");

        string[] wheelPalette = ["1stWheelColor", "2ndWheelColor", "3rdWheelColor", "4thWheelColor"];
        foreach (var wheelColor in model.Wheels.SelectMany(wheel => wheel.Polys ?? [])
            .Where(poly => poly.ColNum is >= 0 and < 4).DistinctBy(poly => poly.ColNum))
            Add($"{wheelPalette[wheelColor.ColNum!.Value]}({Rgb(wheelColor.Color)})");

        text.AppendLine("idiv(1)");
        if (model.Rims is { } rims)
            Rim(rims);

        foreach (var wheel in model.Wheels)
        {
            if (wheel.Rims is { } individual)
                Rim(individual);
            var custom = wheel.Polys is { Length: > 0 } ? "c" : "";
            Add(
                $"w({Q((double)wheel.Position.X)},{Q((double)wheel.Position.Y)},{Q((double)wheel.Position.Z)},{wheel.Rotates},{Q((double)wheel.Width)},{Q((double)wheel.Height)}){custom}"
            );
        }

        foreach (var box in model.Boxes)
        {
            text.AppendLine("<track>");
            Add($"c({Rgb(box.Color)})");
            Add($"xy({box.Xy})");
            Add($"zy({box.Zy})");
            Add($"radx({Q((double)box.Radius.X)})");
            Add($"rady({Q((double)box.Radius.Y)})");
            Add($"radz({Q((double)box.Radius.Z)})");
            Add($"tx({Q((double)box.Translation.X)})");
            Add($"ty({Q((double)box.Translation.Y)})");
            Add($"tz({Q((double)box.Translation.Z)})");
            Add($"skid({(int)box.SurfaceType})");
            if (box.Damage != 0)
                text.AppendLine("dam");
            if (box.NotWall)
                text.AppendLine("notwall()");
            if (box.TractionMultiplier is { } traction)
                Add($"gripmul({(double)traction:R})");
            text.AppendLine("</track>");
        }

        text.AppendLine("idiv(100)");

        if (model.CollisionMesh is { } mesh)
        {
            foreach (var vertex in mesh.Vertices)
                Add($"mv({(double)vertex.X:R},{(double)vertex.Y:R},{(double)vertex.Z:R})");
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
                Add($"mtri({mesh.Indices[i]},{mesh.Indices[i + 1]},{mesh.Indices[i + 2]})");
        }

        if (model.CollisionHull is { } hull)
            foreach (var vertex in hull.Vertices)
                Add($"hullv({(double)vertex.X:R},{(double)vertex.Y:R},{(double)vertex.Z:R})");

        foreach (var point in model.Atp)
            Add($"atp({point.X:R},{point.Y:R})");
        foreach (var line in model.AtLines ?? [])
            Add($"atline({line.Direction.ToString().ToLowerInvariant()},{(double)line.Offset:R})");

        text.AppendLine("idiv(1)");
        var stonecold = false;
        foreach (var polygon in model.Polys)
            Polygon(polygon, null);
        for (var i = 0; i < model.Wheels.Length; i++)
            foreach (var polygon in model.Wheels[i].Polys ?? [])
                Polygon(polygon, i);

        return text.ToString();

        void Rim(Rad3dRimsDef rim) =>
            Add($"rims({Rgb(rim.Color)},{(int)rim.Size},{(int)rim.Depth}{(rim.Shiny ? ",1" : "")})");

        void Polygon(Rad3dPoly polygon, int? wheel)
        {
            var stone = polygon.Shade is not (PolyShade.Unspecified or PolyShade.Plain);

            if (stone && !stonecold)
            {
                text.AppendLine("stonecold");
                stonecold = true;
            }

            text.AppendLine("<p>");
            if (wheel is { } index)
                Add($"wheel({index})");
            Add($"c({Rgb(polygon.Color)})");
            var material = polygon.PolyType switch
            {
                PolyType.Light => "light",
                PolyType.BrakeLight => "lightBrake",
                PolyType.ReverseLight => "lightR",
                PolyType.Glass => "glass",
                PolyType.CGround => "c(g)",
                PolyType.Finish => "gr(-13)",
                _ => null
            };
            if (material is not null)
                text.AppendLine(material);

            if (polygon.Shiny)
            {
                if (polygon.ShinyStrength != 1f || polygon.ShinyBrightness != 1f)
                    Add($"shiny({(double)polygon.ShinyStrength:R},{(double)polygon.ShinyBrightness:R})");
                else
                    text.AppendLine("shiny");
            }

            var outline = polygon.LineType switch
            {
                LineType.BrightColored => "gr(-10)",
                LineType.Charged => "gr(-18)",
                LineType.Colored => "proad",
                _ => null
            };
            if (outline is not null)
                text.AppendLine(outline);

            if (polygon.Blink)
            {
                if (polygon.BlinkOn2 > 0f)
                {
                    if (polygon.BlinkPhase != 0f)
                        Add(
                            $"blink({(double)polygon.BlinkOn:R},{(double)polygon.BlinkOff:R},{(double)polygon.BlinkOn2:R},{(double)polygon.BlinkOff2:R},{(double)polygon.BlinkPhase:R})"
                        );
                    else
                        Add(
                            $"blink({(double)polygon.BlinkOn:R},{(double)polygon.BlinkOff:R},{(double)polygon.BlinkOn2:R},{(double)polygon.BlinkOff2:R})"
                        );
                }
                else if (polygon.BlinkPhase != 0f)
                    Add($"blink({(double)polygon.BlinkOn:R},{(double)polygon.BlinkOff:R},{(double)polygon.BlinkPhase:R})");
                else
                    Add($"blink({(double)polygon.BlinkOn:R},{(double)polygon.BlinkOff:R})");
            }

            if (!stone && (stonecold || polygon.LineType is null))
                text.AppendLine("noOutline");
            var shade = polygon.Shade switch
            {
                PolyShade.StoneTwoSided => "gr(-7)",
                PolyShade.Marking => "gr(-14)",
                PolyShade.Gr4 => "gr(-4)",
                PolyShade.Gr5 => "gr(-5)",
                PolyShade.Gr6 => "gr(-6)",
                PolyShade.Gr9 => "gr(-9)",
                PolyShade.Gr11 => "gr(-11)",
                _ => null
            };
            if (shade is not null)
                text.AppendLine(shade);
            if (polygon.DecalOffset != 0)
                Add($"decal({polygon.DecalOffset:R})");
            if (polygon.Detail)
                text.AppendLine("detail()");
            foreach (var vertex in polygon.Points)
                Add($"p({Q(vertex.X)},{Q(vertex.Y)},{Q(vertex.Z)})");
            for (var i = 0; i + 2 < polygon.Triangles.Length; i += 3)
                Add($"tri({polygon.Triangles[i]},{polygon.Triangles[i + 1]},{polygon.Triangles[i + 2]})");
            text.AppendLine("</p>");
        }
    }

    public static string WriteStats(CarStats stats, bool isCar)
    {
        var text = new StringBuilder();
        AppendStats(text, stats, isCar);

        return text.ToString();
    }

    private static void AppendStats(StringBuilder text, CarStats s, bool isCar)
    {
        void Add(FormattableString line) => text.AppendLine(line.ToString(CultureInfo.InvariantCulture));

        Add($"name({Caption(s.Name)})");
        if (s.Class is { } carClass)
            Add($"class({Caption(carClass)})");
        Add($"swits({s.Swits.X},{s.Swits.Y},{s.Swits.Z})");
        Add($"acelf({(double)s.Acelf.X:R},{(double)s.Acelf.Y:R},{(double)s.Acelf.Z:R})");
        Add($"handb({s.Handb})");
        Add($"airs({(double)s.Airs:R})");
        Add($"airc({s.Airc})");
        Add($"turn({(int)s.Turn})");
        Add($"grip({(double)s.Grip:R})");
        Add($"bounce({(double)s.Bounce:R})");
        Add($"simag({(double)s.Simag:R})");
        Add($"moment({(double)s.Moment:R})");
        Add($"comprad({(double)s.Comprad:R})");
        Add($"push({(double)s.Push:R})");
        Add($"revpush({(double)s.Revpush:R})");
        Add($"lift({s.Lift})");
        Add($"revlift({s.Revlift})");
        Add($"powerloss({s.Powerloss})");
        Add($"flipy({s.Flipy})");
        Add($"msquash({s.Msquash})");
        Add($"clrad({s.Clrad})");
        Add($"dammult({(double)s.Dammult:R})");
        Add($"dishandle({(double)s.Dishandle:R})");
        Add($"outdam({(double)s.Outdam:R})");
        Add($"enginsignature({s.Enginsignature})");
        Add($"turnradius({s.TurnRadius})");
        if (s.HasMaxmag || (isCar && s.Maxmag > 0))
            Add($"maxmag({s.Maxmag})");
        if (s.RoadGrip is { } road)
            Add($"roadgrip({(double)road:R})");
        if (s.OffRoadGrip is { } offRoad)
            Add($"offroadgrip({(double)offRoad:R})");
        if (s.OffTrackGrip is { } offTrack)
            Add($"offtrackgrip({(double)offTrack:R})");
    }

    private static int Q(double value) => checked((int)Math.Round(value * 100));
    private static string Rgb(Color3 color) => FormattableString.Invariant($"{color.R},{color.G},{color.B}");
    private static string Caption(string? value) =>
        (value ?? RadParser.DefaultName).Replace('\r', ' ').Replace('\n', ' ').Replace(')', ' ');
}
