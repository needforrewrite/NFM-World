using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

/// <summary>The shipped cars and stage parts, loaded once for every test class that drives them.</summary>
internal static class StockModels
{
    private static readonly Lock Gate = new();

    public static void EnsureLoaded(TestContext context)
    {
        lock (Gate)
        {
            AiPluginTests.InitSentry(context);
            TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
            if (!BackendGameSparker.cars.ContainsKey(Collection.NFMM))
                BackendGameSparker.LoadStockModels();
        }
    }
}
