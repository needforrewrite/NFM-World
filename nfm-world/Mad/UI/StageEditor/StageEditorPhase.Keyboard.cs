using Maxine.Extensions;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorldLibrary;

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

        if (key == Key.Escape && _showStageGeneration)
        {
            CloseStageGeneration();

            return;
        }

        if (key == Key.Escape && _publish.IsOpen)
        {
            _publish.Close();

            return;
        }

        if (key == Key.Escape && _showSavePrefabDialog && !GameSparker.MessageWindow.IsOpen)
        {
            CloseSavePrefab();

            return;
        }

        if (key == Key.Escape && _showMusicFolderWarning)
        {
            _showMusicFolderWarning = false;

            return;
        }

        if (key == Key.Escape && _renameStageTab != null && !GameSparker.MessageWindow.IsOpen)
        {
            _renameStageTab = null;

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
                if (_stageCodeArea?.ConsumeHandledKey(Key.Escape) != true)
                    HideStageCode();
            }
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

        if (!_isOpen)
            return;

        // Tracked even while a control has focus, so the next viewport click sees them.
        if (key is Key.LControlKey or Key.RControlKey)
            _isCtrlPressed = true;
        else if (key is Key.LShiftKey or Key.RShiftKey)
            _isShiftPressed = true;

        // A focused button or slider only needs plain keys; a text field needs the Ctrl shortcuts too.
        if (imguiWantsKeyboard
            || EditorModalOpen()
            || FocusManager.IsEditingText
            || UiWantsKeyboard() && !_isCtrlPressed)
            return;

        if (_routeOrder is not null && key is Key.Enter or Key.Back)
        {
            if (key == Key.Enter)
                ApplyRouteOrder();
            else
                UndoRoutePick();

            return;
        }

        if (!keys.ControlKey)
        {
            switch (key)
            {
                case Key.H:
                    ToggleGizmo();

                    return;
                case Key.F:
                    FrameSelection();

                    return;
                case Key.Home:
                    GoToStartLine();

                    return;
                case Key.End:
                    GoToLastCheckpoint();

                    return;
            }
        }

        // In placement mode

        if (IsPlacingPieces)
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

        if (key == Key.C && keys is { ControlKey: true, ShiftKey: true })
            CopySelectionAsCode();
        else if (key == Key.C && keys.ControlKey && ActiveTab is { } sourceTab && sourceTab.SelectedPieceIds.Count > 0)
        {
            _clipboardPieces = [.. sourceTab.ScenePieces
                .Where(piece => sourceTab.SelectedPieceIds.Contains(piece.Id))
                .Select(piece => (piece.Id, piece.PiecePlacement, (WeakReference<StagePieceInstance>?)new(piece)))];
            var copiedIds = _clipboardPieces.Select(piece => piece.Id).ToHashSet();
            _clipboardGroups = [.. sourceTab.HierarchyGroups
                .Where(group => group.PieceIds.Count > 0 && group.PieceIds.All(copiedIds.Contains))
                .Select(group => new GroupSnapshot(group))];
        }

        if (key == Key.V && keys.ControlKey)
        {
            if (keys.ShiftKey)
                InsertPieces(
                    new CarriedGroup(_clipboardPieces, _clipboardGroups, f64Vector3.Zero, null),
                    [_clipboardPieces.Select(piece => (PiecePlacement?)piece.Placement).ToArray()]
                );
            else
                BeginCarry(_clipboardPieces, _clipboardGroups, null);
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
            if (IsPlacingPieces
                || _pickingMirrorPoint
                || _routeOrder is not null
                || _pendingSpecialPlacement != SpecialPlacementKind.None
                || _pickingBorderModel
                || _isSwapMode
                || _isRectSelecting)
            {
                CancelPlacement();
                _isSwapMode = false;
                _isRectSelecting = false;

                return;
            }

            if (_showHotkeys.Value)
            {
                _showHotkeys.Value = false;

                return;
            }

            if (!GameSparker.MessageWindow.IsOpen
                && !_isLeftButtonDown
                && !_isRightDragging
                && _gizmoDragging == GizmoAxis.None
                && _paintingTab is null && _middlePan is null)
                RequestExit();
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
