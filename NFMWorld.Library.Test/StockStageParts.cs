using NFMWorldLibrary;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

internal static class StockStageParts
{
    internal static void Load()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        if (BackendGameSparker.stage_parts.Count != 0)
            return;
        var n = 0;
        foreach (var part in BackendGameSparker.StageRads)
            BackendGameSparker.stage_parts[n++] = Read(part);
    }

    internal static Rad3d Read(string part)
        => RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/stage/{part}.rad"), $"nfmm/{part}");
}
