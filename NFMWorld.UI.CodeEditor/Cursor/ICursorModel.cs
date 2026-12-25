namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The text the cursor logic reads (Monaco <c>ICursorSimpleModel</c>).</summary>
public interface ICursorModel
{
    /// <summary>Number of lines; always at least 1.</summary>
    int LineCount { get; }

    /// <summary>Contents of <paramref name="row"/>, without the line break.</summary>
    string LineContent(int row);

    /// <summary>UTF-16 length of <paramref name="row"/>, i.e. the largest valid column on it.</summary>
    int LineMaxColumn(int row);
}

public sealed partial class Rope : ICursorModel
{
    int ICursorModel.LineCount => LineCount;

    string ICursorModel.LineContent(int row) => Line(row);

    int ICursorModel.LineMaxColumn(int row) => LineLength(row);
}

/// <summary>Model helpers shared by the cursor submodules (Monaco <c>ITextModel</c> methods).</summary>
internal static class CursorModelHelpers
{
    public static string LineUnits(ICursorModel model, int row) => model.LineContent(row);

    public static int LastRow(ICursorModel model) => Math.Max(model.LineCount - 1, 0);

    public static TextPosition MaxPosition(ICursorModel model)
    {
        var row = LastRow(model);

        return new TextPosition(row, model.LineMaxColumn(row));
    }

    /// <summary>Monaco <c>getLineFirstNonWhitespaceColumn</c>, 0-based; null for blank lines.</summary>
    public static int? FirstNonWhitespaceColumn(ICursorModel model, int row) =>
        Strings.FirstNonWhitespaceIndex(LineUnits(model, row));

    /// <summary>Monaco <c>TextModel.validatePosition</c>.</summary>
    public static TextPosition ValidatePosition(ICursorModel model, TextPosition p)
    {
        var lineCount = model.LineCount;

        if (p.Row >= lineCount)
            return MaxPosition(model);
        var max = model.LineMaxColumn(p.Row);

        if (p.Column >= max)
            return new TextPosition(p.Row, max);
        if (p.Column > 0 && Strings.SplitsSurrogatePair(model.LineContent(p.Row), p.Column))
            return new TextPosition(p.Row, p.Column - 1);

        return p;
    }

    public static TextRange ValidateRange(ICursorModel model, TextRange r)
    {
        var start = ValidatePosition(model, r.Start);
        var end = ValidatePosition(model, r.End);

        return start <= end ? new TextRange(start, end) : new TextRange(end, start);
    }

    /// <summary>The text in <paramref name="range"/> (lines joined with <c>\n</c>).</summary>
    public static string ValueInRange(ICursorModel model, TextRange range)
    {
        if (range.Start.Row == range.End.Row)
            return Strings.Utf16Slice(model.LineContent(range.Start.Row), range.Start.Column, range.End.Column);
        var result = Strings.Utf16Slice(model.LineContent(range.Start.Row), range.Start.Column, int.MaxValue);

        for (var row = range.Start.Row + 1; row < range.End.Row; row++)
        {
            result += "\n";
            result += model.LineContent(row);
        }

        result += "\n";
        result += Strings.Utf16Slice(model.LineContent(range.End.Row), 0, range.End.Column);

        return result;
    }
}
