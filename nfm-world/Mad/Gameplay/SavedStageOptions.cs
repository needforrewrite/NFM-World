using NFMWorld.Accounts;
using NFMWorld.UI.Routes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

internal static class SavedStageOptions
{
    public static async Task<IReadOnlyList<StageOption>> LoadAsync(
        string query,
        StageSelectState state,
        Action? refresh,
        CancellationToken ct,
        Func<bool>? isCurrent = null
    )
    {
        var saved = await GameSparker.AccountManager.ListSavedAssetsAsync(AssetKind.Stage, ct);
        var text = query.Trim();
        var creator = ArchiveUsername.FromSearchQuery(text);
        isCurrent ??= () => !ct.IsCancellationRequested;

        return LobbyStageSelection.RemoteStages(
            saved.Select(entry => entry.Asset)
                .Where(asset => ContentHashes.IsCanonical(asset.ContentHash))
                .Where(asset => creator is not null
                    ? ArchiveUsername.Matches(asset.Author, ArchiveUsername.Normalize(creator))
                : asset.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                  || asset.Tags?.Any(tag => tag.Contains(text.TrimStart('#'), StringComparison.OrdinalIgnoreCase))
                  == true
            )
                .DistinctBy(asset => asset.ContentHash, StringComparer.OrdinalIgnoreCase)
                .OrderBy(asset => asset.Name, StringComparer.OrdinalIgnoreCase),
            refresh is null ? null : asset => () => _ = RemoveStageAsync(asset.Id, state, refresh, isCurrent)
        );
    }

    private static async Task RemoveStageAsync(int assetId, StageSelectState state, Action refresh, Func<bool> isCurrent)
    {
        if (!isCurrent() || !state.OnlineSource.Value || state.Busy.Value)
            return;

        state.Busy.Value = true;
        var error = await SavedAssetRemoval.RemoveAsync(assetId);

        if (!isCurrent() || !state.OnlineSource.Value)
            return;

        state.Busy.Value = false;
        if (error is null)
            refresh();
        else
            state.Status.Value = error;
    }

    public static string Status => GameSparker.AccountManager.LoggedIn ? "" : "Sign in to see your saved stages.";
}
