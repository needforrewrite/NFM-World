using System.Text;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private const string PrefabDirectory = "data/cfg/stage-prefabs";

    /// <summary>Pieces is null while the prefab loads; Failed means one of its parts is not installed.</summary>
    private sealed class StagePrefab
    {
        public PiecePlacement[]? Pieces;
        public bool Failed;
    }

    private readonly Dictionary<string, StagePrefab> _prefabs = new(StringComparer.OrdinalIgnoreCase);
    private string[]? _prefabNames;
    private bool _showSavePrefabDialog;
    private string _prefabNameBuffer = "";

    private static string PrefabPath(string name) => $"{PrefabDirectory}/{name}.txt";
    private static string PrefabPreviewKey(string name) => "\0prefab/" + name;

    private bool CanSavePrefab() => ActiveTab?.SelectedPieceIds.Count > 1;

    private void OpenSavePrefab()
    {
        if (!CanSavePrefab())
        {
            GameSparker.MessageWindow.ShowMessage("Save prefab", "Select at least two pieces first.");

            return;
        }

        _prefabNameBuffer = "";
        _showSavePrefabDialog = true;
        Touch();
    }

    private void CloseSavePrefab()
    {
        _showSavePrefabDialog = false;
        Touch();
    }

    private void RequestSavePrefab()
    {
        var name = _prefabNameBuffer.Trim();

        if (!OwnedAssetImport.IsValidLocalFileName(name))
        {
            GameSparker.MessageWindow.ShowMessage("Save prefab", "Enter a name that can be used as a file name.");

            return;
        }

        if (!VFS.FileExists(PrefabPath(name)))
        {
            SavePrefab(name);

            return;
        }

        GameSparker.MessageWindow.ShowYesNo(
            "Replace prefab?",
            $"A prefab named '{name}' already exists. Replace it?",
            result =>
            {
                if (result == MessageWindow.MessageResult.Yes)
                    SavePrefab(name);
            }
        );
    }

    private void SavePrefab(string name)
    {
        if (ActiveTab is not { } tab)
            return;

        var pieces = PieceGroupsInSaveOrder(tab)
            .SelectMany(group => group.Pieces)
            .Where(piece => tab.SelectedPieceIds.Contains(piece.Id))
            .Select(piece => piece.PiecePlacement);

        try
        {
            VFS.WriteAllBytesAtomic(PrefabPath(name), Encoding.UTF8.GetBytes(StagePrefabText.Write(pieces)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GameSparker.MessageWindow.ShowMessage("Could not save prefab", ex.Message);

            return;
        }

        ForgetPrefab(name);
        _showSavePrefabDialog = false;
        _partsCategory = PrefabsCategory;
        _partsSearch = "";
        SelectBottomTab(BottomTab.Parts);
    }

    private void RequestDeletePrefab(string name) => GameSparker.MessageWindow.ShowYesNo(
        "Delete prefab?",
        $"Delete the prefab '{name}'? Stages that already use its pieces keep them.",
        result =>
        {
            if (result != MessageWindow.MessageResult.Yes)
                return;

            try
            {
                VFS.DeleteWriteFile(PrefabPath(name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GameSparker.MessageWindow.ShowMessage("Could not delete prefab", ex.Message);

                return;
            }

            ForgetPrefab(name);
            Touch();
        }
    );

    private void ForgetPrefab(string name)
    {
        _prefabs.Remove(name);
        _prefabNames = null;
        var key = PrefabPreviewKey(name);
        if (_partPreviews.Remove(key, out var preview))
            preview.RT.Dispose();
        _previewQueued.Remove(key);
        if (_partPreviewSignals.TryGetValue(key, out var ready))
            ready.Value = false;
    }

    private string[] PrefabNames()
    {
        if (_prefabNames is { } cached)
            return cached;

        try
        {
            return _prefabNames = VFS.EnumerateFiles(PrefabDirectory, "*.txt", SearchOption.TopDirectoryOnly)
                .Select(file => Path.GetFileNameWithoutExtension(file))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return _prefabNames = [];
        }
    }

    /// <summary>A prefab tile, keyed by its loaded state so a replaced prefab gets a fresh tile.</summary>
    private readonly record struct PrefabKey(string Name, StagePrefab Prefab);

    private IReadOnlyList<PrefabKey> FilteredPrefabs()
    {
        _ = _uiRevision.Value;

        if (_partsCategory != PrefabsCategory)
            return [];

        var query = _partsSearch.Trim();
        var result = new List<PrefabKey>();

        foreach (var name in PrefabNames())
        {
            if (!Matches(name, query))
                continue;
            if (!_prefabs.TryGetValue(name, out var prefab))
                _prefabs[name] = prefab = new StagePrefab();
            result.Add(new PrefabKey(name, prefab));
        }

        return result;
    }

    private async Task LoadPrefabAsync(string name, StagePrefab prefab)
    {
        try
        {
            var text = VFS.ReadAllText(PrefabPath(name));
            await PrepareStageArchivePartsAsync(
                StageLoader.ReferencedArchiveModels(text.Split('\n')),
                _editorLoading.Token,
                strict: true
            );
            await LoadingWork.NextFrame;

            if (_editorDisposed)
                return;

            var pieces = StagePrefabText.Read(text);

            if (pieces.Length == 0 || pieces.Any(piece => ReferenceEquals(piece.Object, BackendGameSparker.error_mesh)))
                prefab.Failed = true;
            else
            {
                prefab.Pieces = pieces;
                if (ReferenceEquals(_prefabs.GetValueOrDefault(name), prefab))
                    QueuePartPreview(PrefabPreviewKey(name), MergePieces(name, pieces));
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            Logging.Warning($"Could not load prefab '{name}': {ex.Message}");
            prefab.Failed = true;
        }

        if (!_editorDisposed)
            Touch();
    }

    private static Rad3d MergePieces(string name, PiecePlacement[] pieces)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var piece in pieces)
        {
            min = Vector3.Min(min, (Vector3)piece.Position);
            max = Vector3.Max(max, (Vector3)piece.Position);
        }

        var center = (min + max) / 2;
        var polys = new List<Rad3dPoly>();

        foreach (var piece in pieces)
        {
            var transform = Matrix.CreateScale(piece.Scale)
                            * Matrix.CreateFromEuler((NFMWorldLibrary.Util.Euler)piece.Rotation)
                            * Matrix.CreateTranslation((Vector3)piece.Position - center);
            foreach (var poly in piece.Object.Polys)
                polys.Add(
                    poly.WithPoints(poly.Points.Select(point => Vector3.Transform(point, transform)).ToArray(), poly.Triangles)
                );
        }

        return new Rad3d(polys.ToArray(), castsShadow: false, name);
    }

    private void CarryPrefab(string name, StagePrefab prefab)
    {
        if (prefab.Failed)
        {
            GameSparker.MessageWindow.ShowMessage(name, "This prefab uses stage parts that are not installed.");
            // A fresh tile tries again, for a download that failed only once.
            _prefabs.Remove(name);
            Touch();
        }
        else if (prefab.Pieces is { } pieces)
            BeginCarry(
                pieces.Select((piece, index) => (index, piece, (WeakReference<StagePieceInstance>?)null)).ToArray(),
                [],
                name
            );
    }

    private Node PrefabTile(PrefabKey key)
    {
        var (name, prefab) = key;
        var previewKey = PrefabPreviewKey(name);
        var hovered = new Signal<bool>(false);
        var previewReady = PartPreviewSignal(previewKey);
        var requested = false;

        return Sx.View(
            name: () => $"Stage prefab {name}",
            style: () => PartTileStyle.Over(
                Sx.Styles(backgroundColor: hovered.Value ? new Color(39, 66, 108) : PartTileStyle.BackgroundColor)
            ),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: e =>
            {
                if (e.Button == MouseButton.Primary)
                    CarryPrefab(name, prefab);
            },
            children:
            [
                new VisiblePartTileView(() =>
                    {
                        if (requested || prefab.Pieces is not null || prefab.Failed)
                            return;
                        requested = true;
                        _ = LoadPrefabAsync(name, prefab);
                    }
                )
                {
                    Styles = Sx.Styles(position: Position.Absolute, top: 0, right: 0, bottom: 0, left: 0, pointerEvents: false)
                },
                Sx.Show(
                    () => previewReady.Value,
                    () => new NFMWorld.DriverInterface.UI.Image
                    {
                        ImageData = _partPreviews.TryGetValue(previewKey, out var stored) ? stored.Image : null,
                        Styles = Sx.Styles(
                            width: PartPreviewWidth,
                            height: PartPreviewHeight,
                            flexShrink: 0,
                            pointerEvents: false
                        )
                    },
                    () => Sx.View(
                        style: () => Sx.Styles(
                            width: PartPreviewWidth,
                            height: PartPreviewHeight,
                            flexShrink: 0,
                            alignItems: Align.Center,
                            justifyContent: Justify.Center,
                            pointerEvents: false
                        ),
                        children: EditorText(
                            style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(150, 190, 255)),
                            text: () => prefab.Failed ? "Missing parts" : "Loading…"
                        )
                    )
                ),
                PartTileLabel(name, () => hovered.Value),
                CompactButton(
                    () => "×",
                    () => RequestDeletePrefab(name),
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        top: 2,
                        right: 2,
                        width: 16,
                        height: 16,
                        minWidth: 16,
                        minHeight: 16,
                        paddingTop: 0,
                        paddingBottom: 0,
                        paddingLeft: 0,
                        paddingRight: 0
                    ),
                    name: () => $"Delete stage prefab {name}"
                )
            ]
        );
    }

    private Node SavePrefabDialog()
        => Dialog(
            () => _showSavePrefabDialog,
            "SAVE PREFAB",
            () =>
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 12, foregroundColor: new Color(140, 166, 202)),
                    text: () => $"Saves {ActiveTab?.SelectedPieceIds.Count ?? 0} selected pieces for use in any stage."
                ),
                EditorField(
                    () => _prefabNameBuffer,
                    value => { _prefabNameBuffer = value; Touch(); },
                    () => "Prefab name",
                    onSubmit: RequestSavePrefab
                ),
                DialogButtons("SAVE", RequestSavePrefab, CloseSavePrefab)
            ]
        );
}
