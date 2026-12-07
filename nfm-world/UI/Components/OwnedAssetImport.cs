using NFMWorld.Accounts;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

internal static class OwnedAssetImport
{
    public static Node Build(
        Func<bool> isOpen,
        Func<int> session,
        Func<string> kind,
        Func<string> localName,
        Func<OwnedAsset, byte[], string, Func<bool>, Task> import,
        Action close,
        Action create,
        Func<Func<string>, Action, Node> footer
    )
    {
        var uploads = new Signal<IReadOnlyList<OwnedAsset>>([]);
        var loadedKind = new Signal<string>("");
        var selection = new Signal<int>(-1);
        var status = new Signal<string>("");
        var busy = new Signal<bool>(false);
        var manager = GameSparker.AccountManager;
        string? listedFor = null;

        bool HasSelection() => loadedKind.Value == kind() && selection.Value >= 0;

        void Submit()
        {
            if (busy.Value)
                return;
            if (HasSelection())
                _ = RunAsync(true);
            else
                create();
        }

        async Task RunAsync(bool download)
        {
            if (busy.Value)
                return;

            if (manager.ActiveAccount is not { } account)
            {
                status.Value = "Sign in to import one of your uploads.";

                return;
            }

            var type = kind();
            var currentSession = session();
            bool IsCurrent() => isOpen()
                                && session() == currentSession
                                && kind() == type
                                && manager.ActiveAccount?.Token
                                == account.Token;

            using var loading = LoadingWork.Begin(download ? "Importing upload..." : "Loading your uploads...");
            busy.Value = true;
            status.Value = "";

            try
            {
                if (download)
                {
                    if (loadedKind.Value != type || listedFor != account.Token || selection.Value < 0)
                        throw new InvalidOperationException("Load your uploads and select one to import.");
                    var asset = uploads.Value[selection.Value];
                    var name = FileName(localName(), asset);
                    var bytes = await manager.DownloadOwnedAssetAsync(asset, CancellationToken.None);
                    await LoadingWork.NextFrame;
                    if (IsCurrent())
                        await import(asset, bytes, name, IsCurrent);
                    await LoadingWork.NextFrame;
                    if (IsCurrent())
                        close();
                }
                else
                {
                    var results = await manager.ListOwnedAssetsAsync(type);
                    await LoadingWork.NextFrame;

                    if (!IsCurrent())
                        return;
                    loadedKind.Value = type;
                    listedFor = account.Token;
                    uploads.Value = results.Where(asset => !asset.IsTakedown).ToArray();
                    selection.Value = -1;
                    if (uploads.Value.Count == 0)
                        status.Value = "You have no uploads of this type.";
                }
            }
            catch (Exception ex)
            {
                await LoadingWork.NextFrame;
                if (IsCurrent())
                    status.Value = ex.Message;
            }
            finally
            {
                await LoadingWork.NextFrame;
                busy.Value = false;
            }
        }

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6),
            children: [
                Button.Create(() => "BROWSE MY ARCHIVE UPLOADS", () => _ = RunAsync(false)),
                Sx.Show(
                    () => loadedKind.Value == kind() && uploads.Value.Count > 0,
                    () =>
                    Controls.Dropdown(
                        () => uploads.Value.Select(a => $"{a.Name} (#{a.Id})").Prepend("Start from scratch").ToArray(),
                        () => selection.Value + 1,
                        index => selection.Value = index - 1
                    )
                ),
                Sx.Show(
                    () => status.Value.Length > 0,
                    () => Sx.Text(
                        style: () => Sx.WrappingText(fontSize: 12),
                        text: () => status.Value
                    )
                ),
                footer(() => !HasSelection() ? "CREATE" : busy.Value ? "IMPORTING..." : "IMPORT LOCAL COPY", Submit)
            ]
        );
    }

    private static string FileName(string preferredName, OwnedAsset asset)
    {
        var name = preferredName.Trim();

        if (name.Length == 0)
        {
            var fallback = asset.Name.Trim();

            return IsValidLocalFileName(fallback) ? fallback : $"archive-{asset.Id}";
        }

        if (!IsValidLocalFileName(name))
            throw new InvalidOperationException("Enter a valid local file name.");

        return name;
    }

    internal static bool IsValidLocalFileName(string name) => name.Length is > 0 and <= 120
                                                              && !name.EndsWith('.')
                                                              && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                                                              && !name.Contains('/')
                                                              && !name.Contains('\\')
                                                              && !name.Contains(':');
}
