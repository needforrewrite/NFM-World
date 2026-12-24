using Maxine.Extensions;
using NFMWorld.DriverInterface;
using NFMWorldLibrary.Backend;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static bool UiWantsKeyboard() => GameSparker.UiRenderer?.WantsKeyboard == true;

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        var codeDialogOpen = _stageCode.Value is not null;

        try
        {
            HandleEditorKey(key, imguiWantsKeyboard, in keys);
        }
        finally
        {
            if (!codeDialogOpen)
                Touch();
        }
    }

    private void HandleEditorKey(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (key == Key.Escape && _openEditorMenu.Value is not null)
        {
            _openEditorMenu.Value = null;

            return;
        }

        if (key == Key.Escape && _publish.IsOpen)
        {
            _publish.Close();

            return;
        }

        if (key == Key.Escape && _showLoadStageDialog.Value)
        {
            _showLoadStageDialog.Value = false;

            return;
        }

        if (_stageCode.Value is not null)
        {
            if (key == Key.Escape)
            {
                if (_stageCodeSearch is { IsOpen: true } search)
                    search.Close();
                else
                    HideStageCode();
            }
            else if (keys.ControlKey && key is Key.F or Key.H)
                _stageCodeSearch?.Open(replace: key == Key.H);
            else if (key == Key.F3 && _stageCodeSearch is { IsOpen: true } activeSearch)
                activeSearch.Find(backwards: keys.ShiftKey);
            else if (key == Key.S && keys.ControlKey)
                SaveStageCode(preview: false);

            return;
        }

        if (key == Key.Escape && _paintTarget.Value != null && !EditorModalOpen())
        {
            _paintTarget.Value = null;

            return;
        }

        if (key == Key.Escape && _islandDrag != null)
        {
            _islandDrag = null;
            _isLeftButtonDown = false;
            Touch();

            return;
        }

        if (key == Key.Escape && _startingGridDrag is not null)
        {
            CancelStartingGridDrag();

            return;
        }

        if (imguiWantsKeyboard || UiWantsKeyboard() || EditorModalOpen())
            return;
        if (!_isOpen)
            return;

        // In placement mode

        if (PendingPart is not null)
        {
            // Q/E rotate the pending piece by 45°. Q is also the camera-down key so we handle rotation first and skip the camera binding.

            if (key == Key.E)
            {
                _pendingPlacementYaw = (_pendingPlacementYaw + 45f) % 360f;

                return;
            }

            if (key == Key.Q)
            {
                _pendingPlacementYaw = ((_pendingPlacementYaw - 45f) % 360f + 360f) % 360f;

                return;
            }

            if (key == Key.R)
            {
                // Reset rotation
                _pendingPlacementYaw = 0f;

                return;
            }

            if (key == Key.G)
            {
                _gridSnapEnabled = !_gridSnapEnabled;

                return;
            }
        }

        // Camera movement

        switch (_isCtrlPressed ? (Key)0 : key)
        {
            case Key.W:
                _moveForward = true;

                break;
            case Key.S:
                _moveBackward = true;

                break;
            case Key.A:
                _moveLeft = true;

                break;
            case Key.D:
                _moveRight = true;

                break;
            case Key.Space:
                _moveUp = true;

                break;
            case Key.Q:
                _moveDown = true;

                break;
            case Key.LShiftKey:
            case Key.RShiftKey:
                _isShiftPressed = true;

                break;
            case Key.LControlKey:
            case Key.RControlKey:
                _isCtrlPressed = true;

                break;
        }

        // Handle keyboard shortcuts here

        if (key == Key.Delete && ActiveTab != null)
        {
            if (ActiveTab is { ActiveCampSpot: { } camp, SelectedPieceIds.Count: 0 })
                DeleteCampSpot(camp);

            if (ActiveTab.ActiveDeathZoneId >= 0 && ActiveTab.SelectedPieceIds.Count == 0)
            {
                var zone = ActiveTab.DeathZones.FirstOrDefault(z => z.Id == ActiveTab.ActiveDeathZoneId);

                if (zone is not null)
                {
                    PushUndoSnapshot();
                    ActiveTab.DeathZones.Remove(zone);
                    ActiveTab.ActiveDeathZoneId = -1;
                    SyncTriggers();
                }
            }

            // Build the set of IDs to delete (multi-selection or single)
            int[] idsToDelete = [.. ActiveTab.SelectedPieceIds];

            if (idsToDelete.Length > 0)
            {
                PushUndoSnapshot();

                foreach (var deleteId in idsToDelete)
                {
                    var piece = ActiveTab.ScenePieces.GetValueOrDefault(deleteId);

                    if (piece == null)
                        continue;

                    if (ActiveTab.Stage != null)

                        for (int i = 0; i < ActiveTab.Stage.Pieces.Count; i++)

                            if (ActiveTab.Stage.Pieces[i] == piece.Obj)
                            {
                                ActiveTab.Stage.Pieces.RemoveAt(i);

                                break;
                            }

                    ActiveTab.ScenePieces.Remove(piece);
                    foreach (var grp in ActiveTab.HierarchyGroups)
                        grp.PieceIds.Remove(piece.Id);
                }

                ActiveTab.SelectedPieceIds.Clear();
                ActiveTab.ActivePieceId = -1;
                ActiveTab.HasUnsavedChanges = true;
                RebuildClientRenderer();
            }
        }

        if (key == Key.S && _isCtrlPressed)
        {
            if (ActiveTab?.Stage != null)
                SaveStage();
        }

        if (key == Key.C && keys.ControlKey && ActiveTab is { } sourceTab && sourceTab.SelectedPieceIds.Count > 0)
        {
            _clipboardPieces = sourceTab.ScenePieces
                .Where(piece => sourceTab.SelectedPieceIds.Contains(piece.Id))
                .Select(piece => (piece.Id, piece.PiecePlacement, new WeakReference<StagePieceInstance>(piece)))
                .ToArray();
            var copiedIds = _clipboardPieces.Select(piece => piece.Id).ToHashSet();
            _clipboardGroups = sourceTab.HierarchyGroups
                .Where(group => group.PieceIds.Count > 0 && group.PieceIds.All(copiedIds.Contains))
                .Select(group => new GroupSnapshot(group))
                .ToArray();
        }

        if (key == Key.V && keys.ControlKey && ActiveTab is { Stage: not null } targetTab && _clipboardPieces.Length > 0)
        {
            PushUndoSnapshot();
            targetTab.SelectedPieceIds.Clear();
            targetTab.SelectedWallId = -1;
            targetTab.ActiveDeathZoneId = -1;
            var pastedIds = new Dictionary<int, int>(_clipboardPieces.Length);
            var nextId = targetTab.GetNextPieceId();

            var sources = _clipboardPieces
                .Where(p => p.Source.TryGetTarget(out var original)
                            && ReferenceEquals(targetTab.ScenePieces.GetValueOrDefault(p.Id), original)
                )
                .Select(p => p.Id).ToHashSet();
            int insertAt = HierarchyOrder.AfterSources(targetTab.ScenePieces.Select(p => p.Id), sources);

            foreach (var (sourceId, copiedPlacement, _) in _clipboardPieces)
            {
                var placement = copiedPlacement with { IsWall = false, WallSide = null };
                var mesh = new StageObject(placement.Object, placement.Position, placement.Rotation, placement);
                var instance = new StagePieceInstance(mesh, nextId++);
                targetTab.ScenePieces.Insert(insertAt++, instance);
                targetTab.SelectedPieceIds.Add(instance.Id);
                targetTab.ActivePieceId = instance.Id;
                pastedIds.Add(sourceId, instance.Id);
            }

            var wholeGroups = _clipboardGroups.SelectMany(g => g.PieceIds).ToHashSet();

            foreach (var group in targetTab.HierarchyGroups)
            {
                var members = group.PieceIds.Where(id => sources.Contains(id) && !wholeGroups.Contains(id)).ToArray();
                if (members.Length > 0)
                    group.PieceIds.InsertRange(group.PieceIds.IndexOf(members[^1]) + 1, members.Select(id => pastedIds[id]));
            }

            foreach (var group in _clipboardGroups)
            {
                int index = group.PieceIds.Any(sources.Contains)
                    ? HierarchyGroupIndex(targetTab, group.Id) : -1;
                int position = index < 0 ? targetTab.HierarchyGroups.Count : index + 1;
                if (index >= 0 && position <= targetTab.UngroupedOrderIndex)
                    targetTab.UngroupedOrderIndex++;
                targetTab.HierarchyGroups.Insert(position, new HierarchyGroup
                {
                    Id = targetTab.GetNextGroupId(),
                    Name = group.Name,
                    PieceIds = group.PieceIds.Select(id => pastedIds[id]).ToList(),
                    IsExpanded = group.IsExpanded
                });
            }

            SyncStagePieceOrder(targetTab);
            targetTab.HasUnsavedChanges = true;
            RebuildClientRenderer();
        }

        if (key == Key.Z && _isCtrlPressed && !_isShiftPressed)
        {
            PerformUndo();
        }

        if ((key == Key.Y && _isCtrlPressed) || (key == Key.Z && _isCtrlPressed && _isShiftPressed))
        {
            PerformRedo();
        }

        if (key == Key.Escape)
        {
            // Cancel placement mode, swap mode, and rect selection
            CancelPlacement();
            _isSwapMode = false;
            _isRectSelecting = false;
        }
    }

    public override void KeyReleased(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        // Releases clear held state even when the UI took the keyboard: a key held while a
        // field gained focus must not leave the camera moving.

        if (!_isOpen)
            return;

        // Camera movement

        switch (key)
        {
            case Key.W:
                _moveForward = false;

                break;
            case Key.S:
                _moveBackward = false;

                break;
            case Key.A:
                _moveLeft = false;

                break;
            case Key.D:
                _moveRight = false;

                break;
            case Key.Space:
                _moveUp = false;

                break;
            case Key.Q:
                _moveDown = false;

                break;
            case Key.LShiftKey:
            case Key.RShiftKey:
                _isShiftPressed = false;

                break;
            case Key.LControlKey:
            case Key.RControlKey:
                _isCtrlPressed = false;

                break;
        }
    }
}
