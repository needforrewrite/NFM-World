using NFMWorld.DriverInterface;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>
/// Monaco's default keybindings: the shared bindings plus the non-macOS and Windows blocks,
/// used on every platform. <c>secondary</c> is Ctrl.
/// </summary>
public sealed class Keymap
{
    private readonly Dictionary<(Key Key, bool Ctrl, bool Shift, bool Alt), EditorCommand> _bindings = new();
    private readonly Dictionary<Key, EditorCommand> _ctrlKChords = new();
    private bool _pendingCtrlK;

    public Keymap()
    {
        Add(Key.Left, EditorCommand.CursorLeft);
        Add(Key.Left, EditorCommand.CursorLeftSelect, shift: true);
        Add(Key.Right, EditorCommand.CursorRight);
        Add(Key.Right, EditorCommand.CursorRightSelect, shift: true);
        Add(Key.Up, EditorCommand.CursorUp);
        Add(Key.Up, EditorCommand.CursorUpSelect, shift: true);
        Add(Key.Down, EditorCommand.CursorDown);
        Add(Key.Down, EditorCommand.CursorDownSelect, shift: true);
        Add(Key.Home, EditorCommand.CursorHome);
        Add(Key.Home, EditorCommand.CursorHomeSelect, shift: true);
        Add(Key.End, EditorCommand.CursorEnd);
        Add(Key.End, EditorCommand.CursorEndSelect, shift: true);
        Add(Key.PageUp, EditorCommand.CursorPageUp);
        Add(Key.PageUp, EditorCommand.CursorPageUpSelect, shift: true);
        Add(Key.PageDown, EditorCommand.CursorPageDown);
        Add(Key.PageDown, EditorCommand.CursorPageDownSelect, shift: true);
        Add(Key.A, EditorCommand.SelectAll, ctrl: true);
        Add(Key.L, EditorCommand.ExpandLineSelection, ctrl: true);
        Add(Key.Escape, EditorCommand.RemoveSecondaryCursors);
        Add(Key.Back, EditorCommand.DeleteLeft);
        Add(Key.Back, EditorCommand.DeleteLeft, shift: true);
        Add(Key.Delete, EditorCommand.DeleteRight);
        Add(Key.Tab, EditorCommand.Tab);
        Add(Key.Tab, EditorCommand.Outdent, shift: true);
        Add(Key.Enter, EditorCommand.Newline);
        Add(Key.Enter, EditorCommand.Newline, shift: true);
        Add(Key.OemCloseBrackets, EditorCommand.IndentLines, ctrl: true);
        Add(Key.OemOpenBrackets, EditorCommand.OutdentLines, ctrl: true);
        Add(Key.Up, EditorCommand.MoveLinesUp, alt: true);
        Add(Key.Down, EditorCommand.MoveLinesDown, alt: true);
        Add(Key.K, EditorCommand.DeleteLines, ctrl: true, shift: true);
        Add(Key.Enter, EditorCommand.InsertLineAfter, ctrl: true);
        Add(Key.Enter, EditorCommand.InsertLineBefore, ctrl: true, shift: true);
        Add(Key.Z, EditorCommand.Undo, ctrl: true);
        Add(Key.C, EditorCommand.Copy, ctrl: true);
        Add(Key.X, EditorCommand.Cut, ctrl: true);
        Add(Key.V, EditorCommand.Paste, ctrl: true);
        Add(Key.F, EditorCommand.StartFind, ctrl: true);
        Add(Key.D, EditorCommand.AddSelectionToNextFindMatch, ctrl: true);
        Add(Key.L, EditorCommand.SelectAllOccurrences, ctrl: true, shift: true);
        Add(Key.F2, EditorCommand.SelectAllOccurrences, ctrl: true);
        Add(Key.OemPipe, EditorCommand.JumpToBracket, ctrl: true, shift: true);
        Add(Key.F3, EditorCommand.NextMatch);
        Add(Key.F8, EditorCommand.GoToNextMarker);
        Add(Key.F12, EditorCommand.GoToDefinition);
        Add(Key.Space, EditorCommand.TriggerParameterHints, ctrl: true, shift: true);
        Add(Key.Space, EditorCommand.TriggerSuggest, ctrl: true);
        Add(Key.F8, EditorCommand.GoToPreviousMarker, shift: true);
        Add(Key.F3, EditorCommand.PreviousMatch, shift: true);

        // Non-macOS block.
        Add(Key.Left, EditorCommand.CursorWordLeft, ctrl: true);
        Add(Key.Left, EditorCommand.CursorWordLeftSelect, ctrl: true, shift: true);
        Add(Key.Right, EditorCommand.CursorWordRight, ctrl: true);
        Add(Key.Right, EditorCommand.CursorWordRightSelect, ctrl: true, shift: true);
        Add(Key.Left, EditorCommand.CursorWordPartLeftSelect, shift: true, alt: true);
        Add(Key.Right, EditorCommand.CursorWordPartRightSelect, shift: true, alt: true);
        Add(Key.Home, EditorCommand.CursorTop, ctrl: true);
        Add(Key.Home, EditorCommand.CursorTopSelect, ctrl: true, shift: true);
        Add(Key.End, EditorCommand.CursorBottom, ctrl: true);
        Add(Key.End, EditorCommand.CursorBottomSelect, ctrl: true, shift: true);
        Add(Key.Back, EditorCommand.DeleteWordLeft, ctrl: true);
        Add(Key.Delete, EditorCommand.DeleteWordRight, ctrl: true);
        Add(Key.Y, EditorCommand.Redo, ctrl: true);
        Add(Key.Z, EditorCommand.Redo, ctrl: true, shift: true);
        Add(Key.Delete, EditorCommand.Cut, shift: true);
        Add(Key.Insert, EditorCommand.Copy, ctrl: true);
        Add(Key.Insert, EditorCommand.Paste, shift: true);
        Add(Key.OemOpenBrackets, EditorCommand.Fold, ctrl: true, shift: true);
        Add(Key.OemCloseBrackets, EditorCommand.Unfold, ctrl: true, shift: true);
        Add(Key.H, EditorCommand.StartFindReplace, ctrl: true);
        Add(Key.Enter, EditorCommand.ReplaceAll, ctrl: true, alt: true);
        Add(Key.D1, EditorCommand.ReplaceOne, ctrl: true, shift: true);
        Add(Key.C, EditorCommand.ToggleCaseSensitive, alt: true);
        Add(Key.R, EditorCommand.ToggleRegex, alt: true);
        Add(Key.W, EditorCommand.ToggleWholeWord, alt: true);
        Add(Key.L, EditorCommand.ToggleFindInSelection, alt: true);

        // Windows block.
        Add(Key.Up, EditorCommand.AddCursorAbove, ctrl: true, alt: true);
        Add(Key.Down, EditorCommand.AddCursorBelow, ctrl: true, alt: true);
        Add(Key.Up, EditorCommand.CopyLinesUp, shift: true, alt: true);
        Add(Key.Down, EditorCommand.CopyLinesDown, shift: true, alt: true);

        // Ctrl+K chords.
        _ctrlKChords[Key.D0] = EditorCommand.FoldAll;
        _ctrlKChords[Key.J] = EditorCommand.UnfoldAll;
        _ctrlKChords[Key.L] = EditorCommand.ToggleFold;
        _ctrlKChords[Key.D] = EditorCommand.MoveSelectionToNextFindMatch;
        _ctrlKChords[Key.I] = EditorCommand.ShowHover;
    }

    private void Add(Key key, EditorCommand command, bool ctrl = false, bool shift = false, bool alt = false) =>
        _bindings[(key, ctrl, shift, alt)] = command;

    /// <summary>Forgets a pending Ctrl+K chord.</summary>
    public void Reset() => _pendingCtrlK = false;

    /// <summary>Whether a Ctrl+K chord is waiting for its second key.</summary>
    public bool HasPendingChord => _pendingCtrlK;

    /// <summary>Whether the key press is only a modifier.</summary>
    public static bool IsModifierKey(Key key) => key is
        Key.ShiftKey or Key.LShiftKey or Key.RShiftKey or
        Key.ControlKey or Key.LControlKey or Key.RControlKey or
        Key.Menu or Key.LMenu or Key.RMenu or
        Key.LWin or Key.RWin;

    /// <summary>Resolves a key press to a command, consuming the pending Ctrl+K chord if any.</summary>
    public EditorCommand? Resolve(Key key, bool ctrl, bool shift, bool alt)
    {
        if (IsModifierKey(key))
        {
            _pendingCtrlK = false;

            return null;
        }

        if (_pendingCtrlK)
        {
            _pendingCtrlK = false;

            if (ctrl && !shift && !alt && _ctrlKChords.TryGetValue(key, out var chord))
                return chord;
        }

        if (_bindings.TryGetValue((key, ctrl, shift, alt), out var command))
            return command;

        if (key == Key.K && ctrl && !shift && !alt)
            _pendingCtrlK = true;

        return null;
    }
}
