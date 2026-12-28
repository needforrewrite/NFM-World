using System.Diagnostics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;
using NFMWorldLibrary;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private void SaveStageCode(bool preview) => _ = SaveStageCodeAsync(preview);

    private async Task SaveStageCodeAsync(bool preview)
    {
        if (_savingStageCode.Value
            || _codeDocument is not { StageFileName: { } fileName } tab
            || !ReferenceEquals(ActiveTab, tab))
            return;

        if (tab.CodeDraft is not { } source)
        {
            if (SaveVisualStage(tab) && preview)
                HideStageCode();

            return;
        }

        if (tab.CodeDraftBaseline != BuildStageText())
        {
            _stageCodeError.Value =
                "The stage changed in the visual editor after this draft was started. Copy your code changes, then discard the draft to reload the current stage.";
            Touch();

            return;
        }

        _stageCodeError.Value = null;
        _savingStageCode.Value = true;
        if (_stageCodeArea is { } area)
            area.ReadOnly = true;
        Touch();

        try
        {
            await LoadStageAsync(fileName, sourceEdit: new StageSourceEdit(tab, source));

            if (_editorDisposed || ActiveTab is not { } saved)
                return;

            _stageCodeArea?.SetMarkers("load", []);
            saved.CodeDraftBaseline = saved.SourceBaseline;
            _codeDocument = saved;
            _stageCode.Value = source;
            Touch();
        }
        catch (Exception ex)
        {
            if (!_editorDisposed)
            {
                _stageCodeError.Value = ex is StageLoadException parse
                    ? $"Line {parse.LineNumber}: {parse.InnerException?.Message ?? parse.Message}"
                    : ex.Message;
                if (ex is StageLoadException failed)
                    MarkLoadError(failed);
            }

            return;
        }
        finally
        {
            _savingStageCode.Value = false;
            if (_stageCodeArea is { } editor)
                editor.ReadOnly = false;
            Touch();
        }

        if (preview)
            HideStageCode();
    }

    private void MarkLoadError(StageLoadException error)
    {
        if (_stageCodeArea is not { } editor)
            return;

        var rope = editor.Model.Rope;
        var row = Math.Clamp(error.LineNumber - 1, 0, rope.LineCount - 1);
        SelectRow(editor, row);
        editor.SetMarkers(
            "load",
            [
                new Marker
                {
                    Severity = MarkerSeverity.Error,
                    Message = error.InnerException?.Message ?? error.Message,
                    Range = new TextRange(new TextPosition(row, 0), new TextPosition(row, rope.LineLength(row)))
            }
            ]
        );
    }

    private int? _pendingCodeRow;

    private static void SelectRow(CodeEditor editor, int row)
        => editor.SetSelections(
            [new Selection(new TextPosition(row, 0), new TextPosition(row, editor.Model.Rope.LineLength(row)))]
        );

    /// <summary>Opens the code at the line of a piece. The editor exists only once the dialog is mounted.</summary>
    private void FindInCode(StagePieceInstance piece)
    {
        if (ActiveTab is not { } tab)
            return;

        OpenStageCode();

        if (_stageCode.Value is not { } text)
            return;

        var pieces = PieceGroupsInSaveOrder(tab).SelectMany(group => group.Pieces).ToList();
        var row = StagePieceSource.FindLine(text, pieces.ConvertAll(other => other.PiecePlacement), pieces.IndexOf(piece));

        if (row >= 0)
            _pendingCodeRow = row;
        else
            GameSparker.MessageWindow.ShowMessage("Find in code", "This piece is not in the current code draft.");
    }

    private void SelectPendingCodeRow()
    {
        if (_pendingCodeRow is not { } row)
            return;

        if (_stageCode.Value is not { } text)
            _pendingCodeRow = null;
        else if (_stageCodeArea is { } editor && editor.Value == text)
        {
            _pendingCodeRow = null;
            SelectRow(editor, Math.Min(row, editor.Model.Rope.LineCount - 1));
        }
    }

    private void CopySelectionAsCode()
    {
        if (ActiveTab is not { Stage.StageLoader: { } loader, SelectedPieceIds.Count: > 0 } tab)
            return;

        using var text = new StringWriter();
        var writer = new StagePlacementWriter(text, loader.SwapYAndRotation, loader.ReverseCheckpointY);
        foreach (var piece in PieceGroupsInSaveOrder(tab).SelectMany(group => group.Pieces))
            if (tab.SelectedPieceIds.Contains(piece.Id))
                writer.Write(piece.PiecePlacement);
        writer.SetModelOffset(10);
        TextInput.DefaultSetClipboardText?.Invoke(text.ToString());
    }

    private void RequestDiscardStageCode()
    {
        if (_savingStageCode.Value || _codeDocument is not { } tab)
            return;

        GameSparker.MessageWindow.ShowYesNo(
            "Discard code draft?",
            "Discard the unsaved code edits and reload the current stage in the code editor?",
            result =>
            {
                if (result != MessageWindow.MessageResult.Yes
                    || !ReferenceEquals(ActiveTab, tab)
                    || BuildStageText() is not { } serialized)
                    return;

                tab.CodeDraft = null;
                tab.CodeDraftBaseline = serialized;
                var text = GetStageSource(tab, serialized);
                _stageCode.Value = text;
                _stageCodeArea?.SetTextExternal(text);
                _stageCodeError.Value = null;
                Touch();
            }
        );
    }

    private void OpenStageCodeExternally()
    {
        if (_savingStageCode.Value || GetLocalStageFile(_codeDocument) is not { } path)
            return;

        try
        {
            string filePath;
            using (var stream = VFS.OpenReadFromWriteRoot(path))
                filePath = ((FileStream)stream).Name;
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                WorkingDirectory = Path.GetDirectoryName(filePath),
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _stageCodeError.Value = ex.Message;
            Touch();
        }
    }
}
