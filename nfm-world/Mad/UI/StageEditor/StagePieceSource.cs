using System.Globalization;
using NFMWorldLibrary;

namespace NFMWorld.UI;

internal static class StagePieceSource
{
    /// <summary>The 0-based row that places <c>saveOrder[index]</c>, or -1.</summary>
    internal static int FindLine(string text, IReadOnlyList<PiecePlacement> saveOrder, int index)
    {
        static (int X, int Z) At(PiecePlacement piece) => ((int)piece.Position.X, (int)piece.Position.Z);

        var target = At(saveOrder[index]);
        var rank = saveOrder.Take(index).Count(piece => At(piece) == target);
        var found = -1;
        var lines = text.Split('\n');

        for (var row = 0; row < lines.Length; row++)
        {
            if (ReadPosition(lines[row]) != target)
                continue;
            found = row;

            if (rank-- == 0)
                break;
        }

        return found;
    }

    private static (int X, int Z)? ReadPosition(string raw)
    {
        var line = StageSourceMerge.DirectiveLine(raw);
        var open = line.IndexOf('(');
        var close = line.IndexOf(')', Math.Max(open, 0));

        if (open < 0 || close < 0)
            return null;

        var (x, z) = line[..open] switch
        {
            "set" or "fset" or "chk" or "fchk" or "fix" => (1, 2),
            "pile" => (3, 4),
            "model" => (1, 3),
            _ => (-1, -1)
        };
        var arguments = line[(open + 1)..close].Split(',');

        return x >= 0
               && z < arguments.Length
               && TryRead(arguments[x], out var px)
               && TryRead(arguments[z], out var pz)
            ? (px, pz)
            : null;
    }

    private static bool TryRead(string argument, out int value)
    {
        value = 0;

        if (!float.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return false;
        value = (int)number;

        return true;
    }
}
