namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

/// <summary>Monaco's <c>wordTestUtils.ts</c>.</summary>
public static class CursorWordTestUtils
{
    /// <summary>Monaco <c>deserializePipePositions</c>: strips <c>|</c> markers from <paramref name="text"/>.</summary>
    public static (string Text, List<TextPosition> Positions) DeserializePipePositions(string text)
    {
        var resultText = "";
        var lineNumber = 1;
        var charIndex = 0;
        var positions = new List<TextPosition>();

        for (var i = 0; i < text.Length;)
        {
            var len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var c = text.Substring(i, len);
            i += len;

            if (c == "\n")
            {
                resultText += c;
                lineNumber++;
                charIndex = 0;

                continue;
            }

            if (c == "|")
            {
                positions.Add(Pos(lineNumber, charIndex + 1));
            }
            else
            {
                resultText += c;
                charIndex += len;
            }
        }

        return (resultText, positions);
    }

    /// <summary>Monaco <c>serializePipePositions</c>: inserts a <c>|</c> at each position.</summary>
    public static string SerializePipePositions(string text, List<TextPosition> positions)
    {
        positions.Sort();
        var index = 0;
        var resultText = "";
        var lineNumber = 1;
        var charIndex = 0;

        for (var i = 0; i < text.Length;)
        {
            var len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var c = text.Substring(i, len);
            i += len;

            if (index < positions.Count && positions[index] == Pos(lineNumber, charIndex + 1))
            {
                resultText += '|';
                index++;
            }

            resultText += c;

            if (c == "\n")
            {
                lineNumber++;
                charIndex = 0;
            }
            else
            {
                charIndex += len;
            }
        }

        if (index < positions.Count && positions[index] == Pos(lineNumber, charIndex + 1))
        {
            resultText += '|';
            index++;
        }

        Microsoft.VisualStudio.TestTools.UnitTesting.Assert.AreEqual(
            positions.Count,
            index,
            "Unexpected left over positions!!!"
        );

        return resultText;
    }

    /// <summary>Monaco <c>testRepeatedActionAndExtractPositions</c>.</summary>
    public static List<TextPosition> TestRepeatedActionAndExtractPositions(
        string text,
        TextPosition initialPosition,
        CursorConfig config,
        Action<CursorTestEditor> action,
        Func<CursorTestEditor, TextPosition> record,
        Func<CursorTestEditor, bool> stopCondition
    )
    {
        var actualStops = new List<TextPosition>();
        var editor = CursorTestEditor.WithConfig(text, config);
        editor.SetPosition(initialPosition.Row + 1, initialPosition.Column + 1);

        while (true)
        {
            action(editor);
            actualStops.Add(record(editor));

            if (stopCondition(editor))
                break;
            Microsoft.VisualStudio.TestTools.UnitTesting.Assert.IsTrue(
                actualStops.Count <= 1000,
                $"Endless loop detected involving position {editor.Position}!"
            );
        }

        return actualStops;
    }
}
