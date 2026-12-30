using System.Net.Http;

namespace NFMWorld.Accounts;

internal static class SavedAssetRemoval
{
    public static async Task<string?> RemoveAsync(int assetId)
    {
        string? error = null;

        try
        {
            await GameSparker.AccountManager.SetSavedAssetAsync(assetId, false, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            error = ex.Message;
        }

        await LoadingWork.NextFrame;

        return error;
    }
}
