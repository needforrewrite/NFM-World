namespace NFMWorldLibrary.Rad;

/// <summary>A <c>.rad</c> line that could not be read. <see cref="LineNumber"/> starts at 1.</summary>
public sealed class RadParseException(int lineNumber, string message, Exception inner)
    : InvalidOperationException(message, inner)
{
    public int LineNumber { get; } = lineNumber;
}
