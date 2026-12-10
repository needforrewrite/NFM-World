using Maxine.Extensions;
using NFMWorld.DriverInterface;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static bool UiWantsKeyboard() => GameSparker.UiRenderer?.WantsKeyboard == true;

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        try
        {
            HandleEditorKey(key, imguiWantsKeyboard, in keys);
        }
        finally
        {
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

        if (_pendingPlacementPartIndex >= 0)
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
            if (ActiveTab.ActiveDeathZoneId >= 0 && ActiveTab.SelectedPieceIds.Count == 0)
            {
                var zone = ActiveTab.DeathZones.FirstOrDefault(z => z.Id == ActiveTab.ActiveDeathZoneId);

                if (zone is not null)
                {
                    PushUndoSnapshot();
                    ActiveTab.DeathZones.Remove(zone);
                    ActiveTab.ActiveDeathZoneId = -1;
                    SyncDeathZones();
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

        if (key == Key.C && _isCtrlPressed && ActiveTab != null)
        {
            // Copy all selected pieces (or primary if no multi-selection)
            var ids = ActiveTab.SelectedPieceIds;

            if (ids.Count > 0)
            {
                var pieces = ActiveTab.ScenePieces.Where(p => ids.Contains(p.Id)).ToList();
                // Compute centroid so paste is relative
                var centroid = new f64Vector3(
                    (fix64)(pieces.Average(p => (double)p.Position.X)),
                    (fix64)(pieces.Average(p => (double)p.Position.Y)),
                    (fix64)(pieces.Average(p => (double)p.Position.Z))
                );
                _clipboard = pieces.Select(p => new ClipboardPiece(
                        p.PiecePlacement,
                        p.Position - centroid
                    )
                ).ToList();
            }
        }

        if (key == Key.V && _isCtrlPressed && ActiveTab?.Stage != null && _clipboard.Count > 0)
        {
            PushUndoSnapshot();
            ActiveTab.SelectedPieceIds.Clear();
            // Clear the copied pieces' own footprint. A small nudge (one grid cell) leaves the
            // copies inside the originals, where the coplanar-surface resolver hides them.
            var clearance = _clipboard.Max(piece => piece.Placement.Object.MaxRadius) * 2f + 100f;
            float pasteOffsetXZ = _gridSnapEnabled && _gridSnapSize > 0f
                ? MathF.Max(_gridSnapSize, clearance)
                : MathF.Max(200f, clearance);
            var primaryPiece = ActiveTab.ScenePieces.GetValueOrDefault(ActiveTab.ActivePieceId);
            f64Vector3 pasteOrigin;

            if (primaryPiece != null)
            {
                float ox = (float)primaryPiece.Position.X + pasteOffsetXZ;
                float oz = (float)primaryPiece.Position.Z + pasteOffsetXZ;

                if (_gridSnapEnabled && _gridSnapSize > 0f)
                {
                    ox = MathF.Round(ox / _gridSnapSize) * _gridSnapSize;
                    oz = MathF.Round(oz / _gridSnapSize) * _gridSnapSize;
                }

                pasteOrigin = new f64Vector3((fix64)ox, primaryPiece.Position.Y, (fix64)oz);
            }
            else
            {
                pasteOrigin = f64Vector3.Zero;
            }

            int lastId = -1;

            foreach (var clip in _clipboard)
            {
                float wx = (float)pasteOrigin.X + (float)clip.RelativePosition.X;
                float wy = (float)pasteOrigin.Y + (float)clip.RelativePosition.Y;
                float wz = (float)pasteOrigin.Z + (float)clip.RelativePosition.Z;

                if (_gridSnapEnabled && _gridSnapSize > 0f)
                {
                    wx = MathF.Round(wx / _gridSnapSize) * _gridSnapSize;
                    wz = MathF.Round(wz / _gridSnapSize) * _gridSnapSize;
                }

                var worldPos = new f64Vector3((fix64)wx, (fix64)wy, (fix64)wz);
                var placement = clip.Placement with { Position = worldPos, IsWall = false, WallSide = null };
                var mesh = new StageObject(placement.Object, worldPos, placement.Rotation, placement);
                ActiveTab.Stage.Pieces[ActiveTab.Stage.StagePartCount] = mesh;
                var instance = new StagePieceInstance(mesh, ActiveTab.GetNextPieceId());
                ActiveTab.ScenePieces.Add(instance);
                ActiveTab.SelectedPieceIds.Add(instance.Id);
                lastId = instance.Id;
            }

            if (lastId >= 0)
                ActiveTab.ActivePieceId = lastId;
            ActiveTab.HasUnsavedChanges = true;
            RebuildClientRenderer();
        }

        if (key == Key.Z && _isCtrlPressed)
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
