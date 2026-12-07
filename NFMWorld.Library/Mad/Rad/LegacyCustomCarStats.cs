using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Rad;

internal static class LegacyCustomCarStats
{
    // NFMM CarDefine.loadstat interpolates these stock-car values at fixed cutoffs.
    private static readonly (int Rating, Vector3 Value)[] ShiftSpeeds =
    [
        (88, new(50, 130, 210)),
        (107, new(50, 160, 270)),
        (112, new(70, 210, 290)),
        (133, new(70, 200, 295)),
        (148, new(80, 200, 300)),
        (192, new(90, 200, 305)),
        (200, new(100, 200, 310))
    ];

    private static readonly (int Rating, Vector3 Value)[] Accelerations =
    [
        (81, new(11, 5, 3)),
        (98, new(12, 6, 3)),
        (119, new(11, 6, 3.5f)),
        (122, new(11.5f, 6.5f, 3.5f)),
        (128, new(12, 6, 3.5f)),
        (139, new(7, 9, 4)),
        (144, new(12, 7, 3.5f)),
        (150, new(11, 7.5f, 4)),
        (200, new(14, 7, 5))
    ];

    public static CarStats? Convert(ReadOnlySpan<char> source, Rad3d model, ReadOnlySpan<Vector2> wheelCenters)
    {
        int[]? ratings = null;
        int[]? physics = null;
        int? handling = null;

        foreach (var range in source.Split('\n'))
        {
            var line = source[range].Trim();
            var open = line.IndexOf('(');

            if (open < 0)
                continue;

            switch (line[..open])
            {
                case "stat":
                    ratings = ReadValues(line, 5);

                    break;
                case "physics":
                    physics = ReadValues(line, 16);

                    break;
                case "handling":
                    handling = ReadValues(line, 1)?[0];

                    break;
                case "stats" or "swits" or "acelf" or "handb" or "airs" or "airc" or "turn" or "grip"
                    or "bounce" or "simag" or "moment" or "comprad" or "push" or "revpush" or "lift" or "revlift"
                    or "powerloss" or "flipy" or "msquash" or "clrad" or "dammult" or "maxmag" or "dishandle"
                    or "outdam" or "enginsignature" or "turnradius" or "roadgrip" or "offroadgrip" or "offtrackgrip":

                    return null;
            }
        }

        if (ratings is null || physics is null || physics[15] <= 0)
            return null;

        var ratingTotal = NormalizeRatings(ratings);
        for (var i = 0; i < 14; i++)
            physics[i] = Math.Clamp(physics[i], 0, i == 11 ? int.MaxValue : 100);

        var speed = ratings[0];
        var shifts = speed <= 88 ? ShiftSpeeds[0].Value * MathF.Max(0.76f, speed / 88f) : Interpolate(ShiftSpeeds, speed);
        var acceleration = ratings[1];
        var throttle = speed <= 88 ? new Vector3(7.5f, 3.5f, 3f) : acceleration switch
        {
            <= 70 => new Vector3(9f, 4f, 3f),
            <= 80 => new Vector3(10f, 5f, 3.5f),
            _ => Interpolate(Accelerations, acceleration)
        };

        var stunts = Math.Clamp((ratings[2] - 88) / 109f, -0.55f, 1f);
        var airStrength = MathF.Max(0.3f, 0.55f + 0.45f * stunts + 0.4f * (physics[9] / 100f));
        var airControl = Math.Max(0, (int)(10f + 70f * stunts + 30f * (physics[10] / 100f)));

        if (physics[3] > 67)
        {
            var airMultiplier = 0.76f + (1f - physics[3] / 100f) * 0.24f;
            airStrength *= airMultiplier;
            airControl = (int)(airControl * airMultiplier);
        }

        var recovery = (physics[9] + physics[10]) / 200f;
        var powerLoss = speed <= 88 ? (int)(1670f - recovery * 1420f) : (int)(670f - recovery * 420f);
        if (ratings[2] > 190)
            powerLoss = Math.Max(300, powerLoss);

        var strength = (ratings[3] - 16) / 184f;
        var moment = speed < 110 ? 0.75f + strength * 1.25f : 0.7f + strength;
        if (speed <= 88 && ratings[3] == 200 && ratings[4] == 200)
            moment = 3f;
        var durability = speed <= 88 && ratings[4] == 200 ? 3f : MathF.Max(0.6f, 0.9f + (ratings[4] - 90) * 0.01f);

        var grip = 16f + physics[2] / 100f * 14f;
        if (grip < 21f)
            shifts.X = MathF.Min(100f, (int)shifts.X + 40f * ((21f - grip) / 5f));

        var lift = (int)(physics[5] * physics[5] / 10000f * 30f);
        var wheelHeight = model.Wheels.Length == 0 ? 0 : model.Wheels.Sum(wheel => (int)wheel.Height) / model.Wheels.Length;
        var crashRadius = (int)Math.Clamp(physics[11] * (double)physics[11] * 1.5, 1000, int.MaxValue);
        var legacyMaxmag = (int)Math.Clamp((double)(physics[15] * durability), 1, int.MaxValue);
        var name = model.Stats.Name;
        if (string.IsNullOrWhiteSpace(name) || name == RadParser.DefaultName)
            name = model.FileName == RadParser.DefaultName ? "Custom Car" : Path.GetFileNameWithoutExtension(model.FileName);

        return model.Stats with
        {
            Name = name,
            Class = model.Stats.Class ?? (ratingTotal switch { 520 => "C", 560 => "B & C", 600 => "B", 640 => "A & B", _ => "A" }),
            Enginsignature = physics[14] is >= 0 and <= 4 ? (sbyte)physics[14] : (sbyte)0,
            Swits = new Int3((int)shifts.X, (int)shifts.Y, (int)shifts.Z),
            Acelf = new f64Vector3((fix64)throttle.X, (fix64)throttle.Y, (fix64)throttle.Z),
            Handb = (int)(7f + physics[0] / 100f * 8f),
            Turn = (int)(4f + physics[1] / 100f * 6f),
            Grip = (fix64)grip,
            Bounce = (fix64)(0.8f + physics[3] / 100f * 0.6f),
            Airs = (fix64)airStrength,
            Airc = airControl,
            Powerloss = powerLoss * 10000,
            Moment = (fix64)moment,
            Comprad = (fix64)MathF.Max(0.4f, Rad3d.CalculateMaxRadius(model.Polys) / 400f + strength * 0.2f),
            Simag = (fix64)((Math.Max(0, wheelHeight) - 17) * 0.0167f + 0.85f),
            Flipy = CarModelMeasurements.DetectFlipy(model) ?? 0,
            Lift = lift,
            Revlift = (int)(physics[6] / 100f * 32f),
            // NFMM truncates the lift factor before calculating push.
            Push = (int)(2f + physics[7] / 100f * 2f * ((30 - lift) / 30)),
            Revpush = (int)(1f + physics[8] / 100f * 2f),
            Clrad = crashRadius,
            Dammult = (fix64)(0.3f + physics[12] * 0.005f),
            Msquash = (int)(2.0 + physics[13] / 7.6),
            Maxmag = ConvertMaxmag(legacyMaxmag, crashRadius, model.Polys, wheelCenters),
            Outdam = (fix64)Math.Clamp(0.35f + (durability - 0.6f) * 0.5f, 0.35f, 1f),
            Dishandle = (fix64)(handling is { } value ? Math.Clamp(value, 50, 200) / 200f : 0f)
        };
    }

    private static int ConvertMaxmag(int legacyMaxmag, int crashRadius, Rad3dPoly[] body, ReadOnlySpan<Vector2> wheelCenters)
    {
        // NFMM samples each polygon vertex in a wheel's damage radius, including shared vertices.
        long legacySamples = 0;

        foreach (var wheel in wheelCenters)

        foreach (var polygon in body)

        foreach (var point in polygon.Points)
        {
            var x = (int)point.X - (double)wheel.X;
            var z = (int)point.Z - (double)wheel.Y;
            if (x * x + z * z < crashRadius)
                legacySamples++;
        }

        if (legacySamples == 0)
            return legacyMaxmag;

        return (int)Math.Clamp(
            (long)legacyMaxmag * CarPhysics.DamageSamplesPerImpact * wheelCenters.Length / legacySamples,
            1,
            int.MaxValue
        );
    }

    private static int[]? ReadValues(ReadOnlySpan<char> line, int count)
    {
        try
        {
            var numbers = BracketParser.GetNumbers(line, stackalloc float[count]);

            if (numbers.Length != count)
                return null;

            var result = new int[count];

            for (var i = 0; i < count; i++)
            {
                if (!float.IsFinite(numbers[i]))
                    return null;

                result[i] = (int)Math.Clamp((double)numbers[i], int.MinValue, int.MaxValue);
            }

            return result;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static int NormalizeRatings(int[] ratings)
    {
        for (var i = 0; i < ratings.Length; i++)
            ratings[i] = Math.Clamp(ratings[i], 16, 200);

        var total = ratings.Sum();
        var classTotal = Math.Clamp(total / 40 * 40, 520, 680);
        var change = Math.Sign(classTotal - total);

        for (var i = 0; total != classTotal; i = (i + 1) % ratings.Length)
        {
            var next = ratings[i] + change;

            if (next is < 16 or > 200)
                continue;

            ratings[i] = next;
            total += change;
        }

        return classTotal;
    }

    private static Vector3 Interpolate((int Rating, Vector3 Value)[] curve, int rating)
    {
        for (var i = 1; i < curve.Length; i++)
        {
            var (upper, to) = curve[i];

            if (rating > upper)
                continue;

            var (lower, from) = curve[i - 1];

            return from + (to - from) * ((rating - lower) / (float)(upper - lower));
        }

        return curve[^1].Value;
    }
}
