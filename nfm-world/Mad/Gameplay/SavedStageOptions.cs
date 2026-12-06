using NFMWorld.UI.Routes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

internal static class SavedStageOptions
{
    public static async Task<IReadOnlyList<StageOption>> LoadAsync(string query, CancellationToken ct)
    {
        var saved = await GameSparker.AccountManager.ListSavedAssetsAsync(AssetKind.Stage, ct);
        var text = query.Trim();
        var creator = ArchiveUsername.FromSearchQuery(text);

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
                .OrderBy(asset => asset.Name, StringComparer.OrdinalIgnoreCase)
        );
    }

    public static string Status => GameSparker.AccountManager.LoggedIn ? "" : "Sign in to see your saved stages.";
}
