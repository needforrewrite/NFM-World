using NFMWorldLibrary;

namespace NFMWorld.UI;

/// <summary>A saved group of stage pieces, stored as ordinary placement lines.</summary>
internal static class StagePrefabText
{
    internal static string Write(IEnumerable<PiecePlacement> pieces)
    {
        using var text = new StringWriter();
        var writer = new StagePlacementWriter(text, swapYAndRotation: false, reverseCheckpointY: false);
        foreach (var piece in pieces)
            writer.Write(piece with { TextSource = null });

        return text.ToString();
    }

    internal static PiecePlacement[] Read(string text)
        => StageLoader.FromLines("prefab", text.Split('\n')).pieces.Where(piece => !piece.IsWall).ToArray();
}
