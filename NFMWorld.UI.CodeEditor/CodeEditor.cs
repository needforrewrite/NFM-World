using System.Numerics;
using System.Runtime.InteropServices;
using Maxine.Extensions.Mathematics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor.Sx;
using SxApi = NFMWorld.Reactor.Sx.Sx;
using static NFMWorld.DriverInterface.DriverInterface.TheGraphics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Saved per-model view state (Monaco <c>saveViewState</c>/<c>restoreViewState</c>).</summary>
public sealed record ViewState
{
    public IReadOnlyList<Selection> Selections { get; init; } = [];
    public float ScrollTop { get; init; }
    public float ScrollLeft { get; init; }
}

/// <summary>
/// A Monaco-like code editor view over a <see cref="TextModel"/>.
/// </summary>
public sealed partial class CodeEditor : View, ITextEditingNode
{
    private TextModel _model;
    private BufferSnapshot _snapshot;
    private ViewLines _viewLines;
    private readonly CursorCollection _cursors = new();
    private EditorOptions _options = new();
    private EditorTheme _theme = EditorTheme.VsDark();
    private float _scrollTop;
    private float _scrollLeft;
    private EditorLayout? _layout;
    private readonly FoldState _folds = new();
    private readonly Keymap _keymap = new();
    private readonly TextEditContextMenu _contextMenu;
    private readonly Surface _textSurface;
    private readonly View _zoneLayer;
    private readonly Surface _chromeSurface;
    private bool _autoscrollRequested;
    private bool _cursorVisible = true;
    private float _blinkTimer;
    private bool _gutterHovered;
    private bool _minimapHovered;
    private float? _minimapDrag;
    private MouseSelection? _mouseSelection;
    private ScrollbarDrag? _scrollbarDrag;
    private EditOperationType? _prevEditKind;
    private bool _foldDirty = true;
    private float _msSinceEdit = 100f;
    private List<DecorationId> _bracketDecorations = [];
    private MultiCursorSession? _multiCursor;
    private Key? _handledKey;
    private long _lastClickTimeMs;
    private Vector2 _lastClickPosition;
    private int _clickCount;
    private int _cachedValueVersion = -1;
    private string _cachedValue = "";
    private bool _suppressTextChanged;
    private int _deferTextChanged;
    private bool _verticalScrollbarHovered;
    private bool _horizontalScrollbarHovered;

    // Find state exposed to the multi-cursor commands (set by the find feature).
    private bool _findVisibleForMultiCursor;
    private bool _findWholeWordForMultiCursor;
    private bool _findMatchCaseForMultiCursor;
    private bool _findRegexForMultiCursor;
    private string _findQueryForMultiCursor = "";

    // Results set by extension hooks (looked at right after the call).
    private bool _hookLayoutChanged;
    private bool _hookCommandHandled;
    private bool _hookPopupClosed;
    private bool _hookSuggestionAccepted;
    private bool _hookDefinitionHandled;
    private bool _hookMoveHandled;

    private readonly List<Vector2> _batchPositions = [];
    private readonly List<Color> _batchColors = [];

    /// <summary>Creates an editor over an empty model.</summary>
    public CodeEditor() : this(new TextModel(""))
    {
    }

    /// <summary>Creates an editor showing <paramref name="model"/>.</summary>
    public CodeEditor(TextModel model)
    {
        _model = model;
        _model.EnsureSyntax();
        _snapshot = _model.Snapshot();
        _viewLines = new ViewLines(_snapshot.Rope, _snapshot.Version);

        Styles = SxApi.Styles(
            position: Position.Relative,
            flexDirection: FlexDirection.Column,
            overflow: Overflow.Visible,
            flexGrow: 1,
            minHeight: 0f,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: new Color(128, 170, 255, 80),
            borderRadius: 6
        );
        IsFocusable = true;

        _textSurface = new Surface(this, chrome: false)
        {
            IsFocusable = false,
            Styles = SxApi.Styles(
                position: Position.Absolute,
                left: 0f,
                top: 0f,
                right: 0f,
                bottom: 0f,
                overflow: Overflow.Hidden,
                pointerEvents: false
            ),
        };
        _zoneLayer = new View
        {
            IsFocusable = false,
            Styles = SxApi.Styles(
                position: Position.Absolute,
                left: 0f,
                top: 0f,
                overflow: Overflow.Hidden
            ),
        };
        _chromeSurface = new Surface(this, chrome: true)
        {
            IsFocusable = false,
            Styles = SxApi.Styles(
                position: Position.Absolute,
                left: 0f,
                top: 0f,
                right: 0f,
                bottom: 0f,
                overflow: Overflow.Hidden,
                pointerEvents: false
            ),
        };
        AddChild(_textSurface);
        AddChild(_zoneLayer);
        AddChild(_chromeSurface);

        _contextMenu = new TextEditContextMenu(
            hasSelection: () => HasSelection,
            hasText: () => Value.Length > 0,
            canPaste: () => !ReadOnly && TextInput.DefaultGetClipboardText is not null,
            cut: () => TryExecuteCommand(EditorCommand.Cut),
            copy: () => TryExecuteCommand(EditorCommand.Copy),
            paste: () => TryExecuteCommand(EditorCommand.Paste),
            selectAll: () => TryExecuteCommand(EditorCommand.SelectAll),
            canCut: () => !ReadOnly
        );
        AddChild(_contextMenu);

        SubscribeModelEvents();
        Disposing += OnDisposed;
        Focused += OnEditorFocused;
        Unfocused += OnEditorUnfocused;
        OnCreated();
    }

    // ----- Extension points ---------------------------------------------------
    // Implemented by the find/suggest/hover/signature/definition/markers partials.

    partial void OnCreated();
    partial void OnDisposingExtension();
    partial void OnGameTickExtension(float deltaMs);
    partial void OnFocusChangedExtension(bool focused);
    partial void OnLayoutExtension(EditorLayout layout);
    partial void OnModelEditedExtension(bool own, EditKind kind, Patch patch);
    partial void OnTextExternalSetExtension();
    partial void OnModelSetExtension();
    partial void OnLanguageChangedExtension();
    partial void OnOptionsChangedExtension();
    partial void OnCursorMovedExtension(bool autoscroll);
    partial void OnBeforeApplyEdit();
    partial void OnTextTypedExtension(string text);
    partial void OnDeleteLeftExtension();
    partial void HandleExtensionCommand(EditorCommand command);
    partial void CloseExtensionPopups();
    partial void AcceptSuggestionIfOpen();
    partial void CommitSuggestionOnCharacter(char character);
    partial void HandleDefinitionClickAt(TextPosition position, Vector2 windowPosition);
    partial void OnEditorMouseMoveExtension(TextPosition? textPosition, Vector2 windowPosition, bool alt, bool ctrl, bool shift);
    partial void OnWheelScrollExtension();
    partial void OnEditorMouseDownExtension(Vector2 windowPosition, bool secondary, bool ctrl, bool shift, bool alt);
    partial void HandleMoveCommandInExtension(MoveCommand command, bool select);
    partial void QueryFindStateForMultiCursor();

    // ----- Host API -----------------------------------------------------------

    public TextModel Model => _model;

    public string Value
    {
        get
        {
            if (_cachedValueVersion != _model.Version)
            {
                _cachedValue = _model.Text();
                _cachedValueVersion = _model.Version;
            }

            return _cachedValue;
        }
    }

    /// <summary>Raised after user edits, undo and redo; not for <see cref="SetTextExternal"/>.</summary>
    public Action<string>? TextChanged { get; set; }

    /// <summary>Raised just before a user edit changes the text.</summary>
    public Action? EditStarted { get; set; }

    public bool ReadOnly
    {
        get => _options.ReadOnly;
        set => _options.ReadOnly = value;
    }

    /// <summary>When false, Undo/Redo are not handled; the host owns document history.</summary>
    public bool UseLocalHistory { get; set; } = true;

    /// <summary>
    /// Analyzes the model's text into markers, run 250 ms after the last model change (and
    /// once for the initial text). Only documents up to 50 000 lines are analyzed.
    /// </summary>
    public Func<Rope, IReadOnlyList<Marker>>? Analyzer
    {
        get => _analyzer;
        set
        {
            _analyzer = value;
            _analyzerDirty = true;
            _analyzerElapsed = 0f;
            if (value is null)
                _model.SetMarkers("analyzer", []);
        }
    }

    public event Action? SelectionsChanged;

    public event Action? ScrollChanged;

    /// <summary>Go-to-definition led to another model: the host should open it.</summary>
    public Action<Location>? OpenLocation { get; set; }

    public IReadOnlyList<Selection> Selections => _cursors.Selections;

    public EditorOptions Options => _options;

    public EditorTheme Theme => _theme;

    public void UpdateOptions(EditorOptions options)
    {
        _options = options;

        if (!options.CursorBlinking)
        {
            _cursorVisible = true;
            _blinkTimer = 0f;
        }

        OnOptionsChangedExtension();
    }

    public void SetTheme(EditorTheme theme)
    {
        _theme = theme;
        _minimapCache = new MinimapCache();
    }

    public void SetSelections(IReadOnlyList<Selection> selections, bool reveal = true)
    {
        if (selections.Count == 0)
            return;
        var latest = _model.Snapshot();

        if (latest.Version != _snapshot.Version)
        {
            _snapshot = latest;
            SyncViewLines(_lastWrap);
        }

        _cursors.SetSelections(selections);
        _cursors.Validate(_snapshot.Rope);
        _autoscrollRequested |= reveal;
        CursorsChanged(reveal);
    }

    /// <summary>
    /// Loads text from outside. No-op when equal; otherwise clears undo history. With
    /// <paramref name="preserveScroll"/> the scroll offset is kept.
    /// </summary>
    public void SetTextExternal(string text, bool preserveScroll = false)
    {
        if (Value == text)
            return;
        _suppressTextChanged = true;

        try
        {
            _model.SetValue(text);
            _snapshot = _model.Snapshot();
            _viewLines = new ViewLines(_snapshot.Rope, _snapshot.Version);
            _folds.SetRanges([], -1);
            _folds.ExpandAll();
            _foldDirty = true;
            _msSinceEdit = 100f;

            if (!preserveScroll)
            {
                _scrollTop = 0f;
                _scrollLeft = 0f;
                _autoscrollRequested = false;
            }

            _cursors.SetSelections([Selection.Collapsed(TextPosition.Zero)]);
            _cursors.Validate(_snapshot.Rope);
            _prevEditKind = null;
            _minimapCache = new MinimapCache();
            UpdateBracketHighlights();
            OnTextExternalSetExtension();
            if (!preserveScroll)
                ScrollChanged?.Invoke();
            SelectionsChanged?.Invoke();
        }
        finally
        {
            _suppressTextChanged = false;
        }
    }

    public void SetMarkers(string owner, IReadOnlyList<Marker> markers) => _model.SetMarkers(owner, markers);

    public void ExecuteCommand(EditorCommand command) => TryExecuteCommand(command);

    public Vector2 ScrollPosition => new(_scrollLeft, _scrollTop);

    public void SetScrollPosition(Vector2 position)
    {
        _scrollLeft = MathF.Max(position.X, 0f);
        _scrollTop = MathF.Max(position.Y, 0f);
        ScrollChanged?.Invoke();
    }

    public ViewState SaveViewState() => new()
    {
        Selections = _cursors.Selections,
        ScrollTop = _scrollTop,
        ScrollLeft = _scrollLeft,
    };

    public void RestoreViewState(ViewState state)
    {
        _cursors.SetSelections(state.Selections);
        _cursors.Validate(_snapshot.Rope);
        _scrollTop = state.ScrollTop;
        _scrollLeft = state.ScrollLeft;
        _autoscrollRequested = false;
        SelectionsChanged?.Invoke();
        ScrollChanged?.Invoke();
    }

    /// <summary>Shows a different model, resetting cursors and scroll (Monaco <c>setModel</c>).</summary>
    public void SetModel(TextModel model)
    {
        if (ReferenceEquals(model, _model))
            return;
        OnModelSetExtension();

        if (_bracketDecorations.Count > 0)
        {
            _model.DeltaDecorations(null, _bracketDecorations, []);
            _bracketDecorations = [];
        }

        _minimapCache = new MinimapCache();
        UnsubscribeModelEvents();
        _model = model;
        _model.EnsureSyntax();
        _snapshot = _model.Snapshot();
        _viewLines = new ViewLines(_snapshot.Rope, _snapshot.Version);
        _folds.SetRanges([], -1);
        _folds.ExpandAll();
        _foldDirty = true;
        _msSinceEdit = 100f;
        _cursors.SetSelections([Selection.Collapsed(TextPosition.Zero)]);
        _cursors.Validate(_snapshot.Rope);
        _scrollTop = 0f;
        _scrollLeft = 0f;
        _prevEditKind = null;
        _lastWrap = null;
        SubscribeModelEvents();
        OnModelSetExtension();
        SelectionsChanged?.Invoke();
        ScrollChanged?.Invoke();
    }

    /// <summary>
    /// True once if the last key press was <paramref name="key"/> and a command (or the find
    /// widget) used it. Lets hosts tell whether Escape was consumed by the editor.
    /// </summary>
    public bool ConsumeHandledKey(Key key)
    {
        if (_handledKey == key)
        {
            _handledKey = null;

            return true;
        }

        return false;
    }

    internal void MarkKeyHandled(Key key) => _handledKey = key;

    internal ViewLines ViewLinesForTests => _viewLines;
    internal EditorLayout? LayoutForTests => _layout;

    internal (float ContentY, float LineHeight) LayoutGeometryForTests()
    {
        var layout = _layout!;
        var last = Math.Max(0, _viewLines.LineCount - 1);

        return (layout.Zones.LineY(last, layout.Metrics.LineHeight), layout.Metrics.LineHeight);
    }

    internal (List<int> StickyRows, bool HasMinimap) StickyRowsForTests() =>
        _layout is null
            ? ([], false)
            : (_layout.StickyBounds.Select(sticky => sticky.Row).ToList(), _layout.Minimap is not null);

    // ----- Model synchronisation ---------------------------------------------

    private void SubscribeModelEvents()
    {
        _model.Edited += HandleModelEdited;
        _model.OptionsChanged += HandleModelOptionsChanged;
        _model.LanguageChanged += HandleModelLanguageChanged;
        _model.DecorationsChanged += HandleModelDecorationsChanged;
    }

    private void UnsubscribeModelEvents()
    {
        _model.Edited -= HandleModelEdited;
        _model.OptionsChanged -= HandleModelOptionsChanged;
        _model.LanguageChanged -= HandleModelLanguageChanged;
        _model.DecorationsChanged -= HandleModelDecorationsChanged;
    }

    private void OnDisposed()
    {
        OnDisposingExtension();
        UnsubscribeModelEvents();

        if (_bracketDecorations.Count > 0)
        {
            _model.DeltaDecorations(null, _bracketDecorations, []);
            _bracketDecorations = [];
        }

        Focused -= OnEditorFocused;
        Unfocused -= OnEditorUnfocused;
    }

    private void OnEditorFocused()
    {
        RestartBlink();
        OnFocusChangedExtension(true);
    }

    private void OnEditorUnfocused()
    {
        _mouseSelection = null;
        _minimapDrag = null;
        _scrollbarDrag = null;
        CloseContextMenu();
        OnFocusChangedExtension(false);
    }

    private void HandleModelEdited(TextModelEditedEventArgs args)
    {
        if (args.Version == _snapshot.Version)
            return;
        var latest = _model.Snapshot();
        var own = ReferenceEquals(args.Source, this);
        var restored = false;

        if (own && args.Kind is EditKind.Undo or EditKind.Redo && args.Restore is IReadOnlyList<Selection> restoredSelections)
        {
            _cursors.SetSelections(restoredSelections);
            restored = true;
        }

        if (!restored)
        {
            var patch = _model.Buffer.EditsSince(_snapshot.Version);
            var oldRope = _snapshot.Rope;
            var newRope = latest.Rope;
            var transformed = new List<Selection>(_cursors.Selections.Count);

            foreach (var selection in _cursors.Selections)
            {
                var anchor = patch.TransformOffset(oldRope.PositionToOffset(selection.Anchor), Bias.Left);
                var head = patch.TransformOffset(oldRope.PositionToOffset(selection.Head), Bias.Left);
                transformed.Add(
                    new Selection(
                        newRope.OffsetToPosition(anchor),
                        newRope.OffsetToPosition(head)
                    )
                );
            }

            _cursors.SetSelections(transformed);
        }

        if (!own || args.Kind is EditKind.Undo or EditKind.Redo or EditKind.SetValue)
            _cursors.AutoClosedRanges.Clear();
        _snapshot = latest;
        _cursors.Validate(_snapshot.Rope);
        if (args.Kind == EditKind.SetValue)
            _prevEditKind = null;
        if (!own)
            _prevEditKind = null;
        _foldDirty = true;
        _msSinceEdit = 0f;
        if (!own || args.Kind is EditKind.Undo or EditKind.Redo)
            CursorsChanged(own);
        if (_deferTextChanged == 0 && !_suppressTextChanged && args.Kind != EditKind.SetValue)
            TextChanged?.Invoke(Value);
        OnModelEditedExtension(own, args.Kind, args.Patch);
    }

    private void HandleModelOptionsChanged()
    {
        // Layout recomputes every frame; the next layout picks the new options up.
    }

    private void HandleModelLanguageChanged()
    {
        _foldDirty = true;
        _msSinceEdit = 100f;
        UpdateBracketHighlights();
        OnLanguageChangedExtension();
    }

    private void HandleModelDecorationsChanged()
    {
    }

    private void CursorsChanged(bool autoscroll)
    {
        if (autoscroll)
            _autoscrollRequested = true;
        UpdateBracketHighlights();
        RestartBlink();
        SelectionsChanged?.Invoke();
        OnCursorMovedExtension(autoscroll);
    }

    private void RestartBlink()
    {
        _cursorVisible = true;
        _blinkTimer = 0f;
    }

    private CursorConfig BuildCursorConfig()
    {
        var modelOptions = _model.Options;

        return new CursorConfig
        {
            TabSize = modelOptions.TabSize,
            IndentSize = modelOptions.IndentSize,
            InsertSpaces = modelOptions.InsertSpaces,
            WordSeparators = _options.WordSeparators,
            StickyTabStops = _options.StickyTabStops,
            EmptySelectionClipboard = _options.EmptySelectionClipboard,
            AutoClosingBrackets = _options.AutoClosingBrackets,
            AutoClosingQuotes = _options.AutoClosingQuotes,
            AutoClosingComments = _options.AutoClosingComments,
            AutoClosingOvertype = _options.AutoClosingOvertype,
            AutoClosingDelete = _options.AutoClosingDelete,
            AutoSurround = _options.AutoSurround,
            AutoIndent = _options.AutoIndent,
        };
    }

    private StandardTokenType TokenTypeBefore(TextPosition position)
    {
        if (position.Column == 0)
            return StandardTokenType.Other;
        var offset = _snapshot.Rope.PositionToOffset(new TextPosition(position.Row, position.Column - 1));

        return _model.TokenTypeAt(offset);
    }

    private T WithLanguage<T>(Func<CursorConfig, Rope, CursorCollection, LanguageContext?, T> f)
    {
        var config = BuildCursorConfig();
        var rope = _snapshot.Rope;
        var language = _model.Language;

        if (language is null)
            return f(config, rope, _cursors, null);
        var context = new LanguageContext(language.Configuration, TokenTypeBefore);

        return f(config, rope, _cursors, context);
    }

    // ----- View lines / folds --------------------------------------------------

    internal void SyncViewLines(WrapSettings? wrap)
    {
        if (_viewLines.Version != _snapshot.Version)
        {
            var buffer = _model.Buffer;
            var patch = buffer.EditsSince(_viewLines.Version);

            foreach (var edit in patch.Edits)
            {
                var startRow = _snapshot.Rope.OffsetToPosition(edit.New.Start).Row;
                var endRow = _snapshot.Rope.OffsetToPosition(edit.New.End).Row;
                _folds.ExpandIntersecting(buffer, new OffsetRange(startRow, endRow + 1));
            }

            _viewLines.ApplyEdits(_snapshot.Rope, _snapshot.Version, patch);
        }

        if (!Equals(_viewLines.Wrap, wrap))
            _viewLines.SetWrap(wrap);
        var hidden = _options.Folding
            ? ViewLines.NormalizeHidden(_folds.HiddenRows(_model.Buffer))
            : [];
        if (!hidden.SequenceEqual(_viewLines.Hidden))
            _viewLines.SetHidden(hidden);
    }

    private void ComputeFoldRanges()
    {
        var folding = _model.Language?.Configuration.Folding;
        var offSide = folding?.OffSide ?? false;
        (Pattern Start, Pattern End)? markers = folding?.Markers is { } m ? (m.Start, m.End) : null;
        var ranges = FoldingRanges.ComputeIndentRanges(
            _snapshot.Rope,
            Math.Max(1, _model.Options.TabSize),
            offSide,
            markers
        );
        _folds.SetRanges(ranges, _snapshot.Version);
        _foldDirty = false;
        _msSinceEdit = 0f;
        SyncViewLines(_lastWrap);
    }

    // ----- Frame ---------------------------------------------------------------

    protected override void GameTick()
    {
        _blinkTimer += FrameDeltaMs;

        if (_options.CursorBlinking)
        {
            if (_blinkTimer >= 500f)
            {
                _blinkTimer -= 500f;
                _cursorVisible = !_cursorVisible;
            }
        }
        else
        {
            _cursorVisible = true;
        }

        _model.AdvanceTokenization(TimeSpan.FromMilliseconds(2));

        _msSinceEdit += FrameDeltaMs;
        if (_foldDirty && _msSinceEdit >= 100f)
            ComputeFoldRanges();

        if (_contextMenu.IsOpen)
        {
            if (!IsFocused)
                CloseContextMenu();
            else
                _contextMenu.Refresh();
        }

        OnGameTickExtension(FrameDeltaMs);
    }

    protected override bool OnPostLayout()
    {
        base.OnPostLayout();

        return BuildLayout();
    }

    protected override void OnScaleChanged()
    {
        base.OnScaleChanged();
        _minimapCache = new MinimapCache();
    }

    // ----- Input entry points --------------------------------------------------

    protected override void OnKeyTyped(KeyboardTypingEvent @event)
    {
        if (char.IsControl(@event.KeyChar))
            return;
        TypeText(@event.KeyChar.ToString());
    }

    public override void OnKeyPressed(KeyboardEvent @event)
    {
        if (Keymap.IsModifierKey(@event.KeyCode))
        {
            _keymap.Reset();

            return;
        }

        if (_contextMenu.IsOpen && @event.KeyCode == Key.Escape)
        {
            CloseContextMenu();
            _keymap.Reset();
            _handledKey = Key.Escape;

            return;
        }

        var command = _keymap.Resolve(@event.KeyCode, @event.Keys.ControlKey, @event.Keys.ShiftKey, @event.Keys.Menu);

        if (command is { } cmd)
        {
            var handled = TryExecuteCommand(cmd);
            _handledKey = handled ? @event.KeyCode : null;
        }
        else
        {
            _handledKey = null;
        }
    }

    // ----- Painting surfaces ---------------------------------------------------

    private sealed class Surface(CodeEditor owner, bool chrome) : Component
    {
        [ClientOnly]
        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            if (chrome)
                owner.PaintChrome();
            else
                owner.PaintTextSurface();
        }
    }

    [ClientOnly]
    private void PaintTextSurface()
    {
        var layout = _layout;

        if (layout is null)
            return;
        var colors = _theme.Colors;
        var bounds = layout.Bounds;
        var metrics = layout.Metrics;
        var lineHeight = metrics.LineHeight;
        var scale = metrics.Scale;

        G.SaveState();
        G.IntersectScissor(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        G.SetColor(colors.Background);
        G.FillRect((int)bounds.X, (int)bounds.Y, (int)bounds.Width + 1, (int)bounds.Height + 1);
        G.SetColor(colors.GutterBackground);
        G.FillRect((int)bounds.X, (int)bounds.Y, (int)layout.GutterWidth, (int)bounds.Height + 1);

        var hasSelection = false;

        foreach (var selection in layout.Selections)
        {
            if (!selection.IsEmpty)
            {
                hasSelection = true;

                break;
            }
        }

        var highlightLine = _options.RenderLineHighlight is RenderLineHighlight.Line or RenderLineHighlight.All;
        var highlightGutter = _options.RenderLineHighlight is RenderLineHighlight.Gutter or RenderLineHighlight.All;

        if (!hasSelection && (highlightLine || highlightGutter) && layout.CursorViewLines.Count > 0)
        {
            var top = layout.LineTop(layout.CursorViewLines[0]);
            var left = highlightGutter ? bounds.X : layout.TextBounds.X;
            var width = layout.TextBounds.Right - left;

            if (colors.LineHighlightBackground is { } background)
            {
                G.SetColor(background);
                G.FillRect((int)left, (int)top, (int)width + 1, (int)lineHeight);
            }

            if (colors.LineHighlightBorder is { } border)
            {
                G.SetColor(border);
                var thickness = Math.Max(1, (int)MathF.Round(2f * scale));
                G.FillRect((int)left, (int)top, (int)width + 1, thickness);
                G.FillRect((int)left, (int)(top + lineHeight) - thickness, (int)width + 1, thickness);
                G.FillRect((int)left, (int)top, thickness, (int)lineHeight);
                G.FillRect((int)(left + width) - thickness, (int)top, thickness, (int)lineHeight);
            }
        }

        // Gutter numbers, bars, glyphs and fold controls.
        G.SetFont(metrics.Font);

        foreach (var number in layout.GutterNumbers)
        {
            G.SetColor(number.Color);
            var y = number.Top + (lineHeight + metrics.FontLineHeight) / 2f;
            G.DrawString(number.Text, (int)MathF.Round(number.X), (int)MathF.Round(y));
        }

        foreach (var bar in layout.GutterBars)
        {
            G.SetColor(bar.Color);
            G.FillRect(
                (int)MathF.Round(bar.Bounds.X),
                (int)MathF.Round(bar.Bounds.Y),
                (int)MathF.Round(bar.Bounds.Width),
                (int)MathF.Round(bar.Bounds.Height)
            );
        }

        foreach (var glyph in layout.Glyphs)
        {
            G.SetFont(metrics.Font);
            G.SetColor(glyph.Color);
            var y = glyph.Y + (lineHeight + metrics.FontLineHeight) / 2f;
            G.DrawString(glyph.Text, (int)MathF.Round(glyph.X), (int)MathF.Round(y));
        }

        foreach (var control in layout.FoldControls)
        {
            if (control.Collapsed || layout.ShowFoldControls)
                PaintChevron(control, colors.LineNumber);
        }

        G.SaveState();
        G.IntersectScissor(layout.TextBounds.X, layout.TextBounds.Y, layout.TextBounds.Width, layout.TextBounds.Height);

        foreach (var quad in layout.DecorationQuads)
        {
            if (quad.Background is { } background)
            {
                G.SetColor(background);
                G.FillRect(
                    (int)MathF.Round(quad.Bounds.X),
                    (int)MathF.Round(quad.Bounds.Y),
                    (int)MathF.Round(quad.Bounds.Width) + 1,
                    (int)MathF.Round(quad.Bounds.Height)
                );
            }

            if (quad.Border is { } border)
            {
                G.SetColor(border);
                var x = (int)MathF.Round(quad.Bounds.X);
                var y = (int)MathF.Round(quad.Bounds.Y);
                var w = (int)MathF.Round(quad.Bounds.Width) + 1;
                var h = (int)MathF.Round(quad.Bounds.Height);
                G.FillRect(x, y, w, 1);
                G.FillRect(x, y + h - 1, w, 1);
                G.FillRect(x, y, 1, h);
                G.FillRect(x + w - 1, y, 1, h);
            }
        }

        var originX = layout.TextOriginX;

        foreach (var line in layout.Lines)
        {
            foreach (var injection in line.Injected)
            {
                if (injection.Background is not { } background)
                    continue;
                var x1 = originX + line.IndentX + line.XForDisplayIndex(injection.Start);
                var x2 = originX + line.IndentX + line.XForDisplayIndex(injection.End);
                var top = layout.LineTop(line.ViewLine);
                G.SetColor(background);
                G.FillRoundedRect(
                    (int)MathF.Round(x1),
                    (int)MathF.Round(top + 1f),
                    Math.Max(1, (int)MathF.Round(x2 - x1)),
                    Math.Max(1, (int)MathF.Round(lineHeight - 2f)),
                    3f,
                    3f,
                    3f,
                    3f
                );
            }
        }

        var selectionColor = IsFocused ? colors.SelectionBackground : colors.InactiveSelectionBackground;

        foreach (var selection in layout.Selections)
        {
            if (selection.IsEmpty)
                continue;
            PaintSelection(layout, selection, originX, selectionColor, scale);
        }

        foreach (var line in layout.Lines)
        {
            var top = layout.LineTop(line.ViewLine);

            foreach (var run in line.Runs)
            {
                if (run.End <= run.Start)
                    continue;
                G.SetFont(metrics.StyledFont(run.Style));
                G.SetColor(run.Style.Foreground ?? colors.Foreground);
                var x = originX + line.IndentX + line.XForDisplayIndex(run.Start);
                var y = top + (lineHeight + metrics.FontLineHeight) / 2f;
                G.DrawString(
                    line.DisplayText.AsSpan(run.Start, run.End - run.Start),
                    (int)MathF.Round(x),
                    (int)MathF.Round(y)
                );

                if (run.Style.Underline || run.Style.Strikethrough)
                {
                    var x2 = originX + line.IndentX + line.XForDisplayIndex(run.End);
                    var thickness = Math.Max(1, (int)MathF.Round(scale));
                    if (run.Style.Underline)
                        G.FillRect(
                            (int)MathF.Round(x),
                            (int)MathF.Round(y) - 1,
                            Math.Max(1, (int)MathF.Round(x2 - x)),
                            thickness
                        );
                    if (run.Style.Strikethrough)
                        G.FillRect(
                            (int)MathF.Round(x),
                            (int)MathF.Round(y - lineHeight / 3f),
                            Math.Max(1, (int)MathF.Round(x2 - x)),
                            thickness
                        );
                }
            }
        }

        // Squiggle underlines in one triangle batch.
        _batchPositions.Clear();
        _batchColors.Clear();
        foreach (var underline in layout.DecorationUnderlines)
            AddSquiggle(
                _batchPositions,
                _batchColors,
                underline.X,
                underline.Y,
                underline.Width,
                underline.Color,
                underline.Wavy,
                scale
            );
        if (_batchPositions.Count > 0)
            G.FillTriangles(CollectionsMarshal.AsSpan(_batchPositions), CollectionsMarshal.AsSpan(_batchColors));

        foreach (var placeholder in layout.FoldPlaceholders)
            PaintFoldPlaceholder(placeholder, lineHeight, metrics.EmWidth, colors);

        if (IsFocused && _cursorVisible)
        {
            G.SetColor(colors.Cursor);

            foreach (var cursor in layout.CursorQuads)
            {
                G.FillRect(
                    (int)MathF.Round(cursor.X),
                    (int)MathF.Round(cursor.Y),
                    Math.Max(1, (int)MathF.Round(cursor.Width)),
                    Math.Max(1, (int)MathF.Round(cursor.Height))
                );
            }
        }

        G.RestoreState();
        G.RestoreState();
    }

    private void PaintSelection(EditorLayout layout, Selection selection, float originX, Color color, float scale)
    {
        var start = selection.Start;
        var end = selection.End;
        var eolWidth = layout.Metrics.EmWidth / 2f;
        G.SetColor(color);

        foreach (var line in layout.Lines)
        {
            var row = line.Row;

            if (row < start.Row || row > end.Row)
                continue;
            var selStart = row == start.Row ? start.Column : 0;
            var selEnd = row == end.Row ? end.Column : int.MaxValue;

            if (selEnd < line.ColumnStart || selStart > line.ColumnEnd)
                continue;
            var from = line.XForColumn(Math.Max(selStart, line.ColumnStart));
            var to = selEnd > line.ColumnEnd
                ? line.Width() + (line.IsLastSegment ? eolWidth : 0f)
                : line.XForColumn(selEnd);

            if (to <= from)
                continue;
            var top = layout.LineTop(line.ViewLine);
            G.FillRect(
                (int)MathF.Round(originX + from),
                (int)MathF.Round(top),
                Math.Max(1, (int)MathF.Round(to - from)),
                Math.Max(1, (int)MathF.Round(layout.Metrics.LineHeight))
            );
        }
    }

    private void PaintFoldPlaceholder((float X, float Top) placeholder, float lineHeight, float emWidth, EditorColors colors)
    {
        var width = emWidth * 2f;
        var x = (int)MathF.Round(placeholder.X);
        var top = (int)MathF.Round(placeholder.Top + lineHeight * 0.15f);
        var height = (int)MathF.Round(lineHeight * 0.7f);
        G.SetColor(WithAlpha(colors.SelectionBackground, 0.4f));
        G.FillRoundedRect(x, top, (int)MathF.Round(width), height, 3f, 3f, 3f, 3f);
        G.SetColor(WithAlpha(colors.Foreground, 0.7f));
        var dot = 2f;

        for (var i = 0; i < 3; i++)
        {
            var dx = placeholder.X + width * (0.25f + 0.25f * i) - dot / 2f;
            var dy = placeholder.Top + lineHeight * 0.5f - dot / 2f;
            G.FillRoundedRect(
                (int)MathF.Round(dx),
                (int)MathF.Round(dy),
                Math.Max(1, (int)MathF.Round(dot)),
                Math.Max(1, (int)MathF.Round(dot)),
                1f,
                1f,
                1f,
                1f
            );
        }
    }

    private void PaintChevron(FoldControl control, Color color)
    {
        var center = control.Bounds.Center;
        var half = Math.Min(control.Bounds.Width, control.Bounds.Height) * 0.18f;
        G.SetColor(color);
        G.BeginPath();

        if (control.Collapsed)
        {
            G.MoveTo(center.X - half / 2f, center.Y - half);
            G.LineTo(center.X + half / 2f, center.Y);
            G.LineTo(center.X - half / 2f, center.Y + half);
        }
        else
        {
            G.MoveTo(center.X - half, center.Y - half / 2f);
            G.LineTo(center.X, center.Y + half / 2f);
            G.LineTo(center.X + half, center.Y - half / 2f);
        }

        G.Stroke();
    }

    private static void AddQuad(
        List<Vector2> positions,
        List<Color> colors,
        float x,
        float y,
        float width,
        float height,
        Color color
    )
    {
        if (width <= 0 || height <= 0)
            return;
        positions.Add(new Vector2(x, y));
        positions.Add(new Vector2(x + width, y));
        positions.Add(new Vector2(x + width, y + height));
        positions.Add(new Vector2(x, y));
        positions.Add(new Vector2(x + width, y + height));
        positions.Add(new Vector2(x, y + height));
        colors.Add(color);
        colors.Add(color);
        colors.Add(color);
        colors.Add(color);
        colors.Add(color);
        colors.Add(color);
    }

    private static void AddSquiggle(
        List<Vector2> positions,
        List<Color> colors,
        float x,
        float y,
        float width,
        Color color,
        bool wavy,
        float scale
    )
    {
        if (width <= 0)
            return;

        if (!wavy)
        {
            AddQuad(positions, colors, x, y, width, Math.Max(1f, scale), color);

            return;
        }

        var period = 4f * scale;
        var amplitude = 1.5f * scale;
        var thickness = Math.Max(1f, 0.9f * scale);
        var step = period / 2f;
        var invert = false;

        for (var cx = x; cx < x + width; cx += step)
        {
            var x0 = cx;
            var x1 = Math.Min(cx + step, x + width);
            var y0 = y + (invert ? amplitude : -amplitude);
            var y1 = y + (invert ? -amplitude : amplitude);
            var t = thickness / 2f;
            positions.Add(new Vector2(x0, y0 - t));
            positions.Add(new Vector2(x1, y1 - t));
            positions.Add(new Vector2(x1, y1 + t));
            positions.Add(new Vector2(x0, y0 - t));
            positions.Add(new Vector2(x1, y1 + t));
            positions.Add(new Vector2(x0, y0 + t));
            for (var i = 0; i < 6; i++)
                colors.Add(color);
            invert = !invert;
        }
    }

    [ClientOnly]
    private void PaintChrome()
    {
        var layout = _layout;

        if (layout is null)
            return;
        var colors = _theme.Colors;
        var bounds = layout.Bounds;
        var lineHeight = layout.Metrics.LineHeight;
        var scale = layout.Metrics.Scale;

        G.SaveState();
        G.IntersectScissor(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        if (layout.StickyLines.Count > 0)
        {
            var background = colors.StickyScrollBackground ?? colors.Background;
            var areaWidth = layout.TextBounds.Right - bounds.X;
            var areaHeight = 0f;
            foreach (var sticky in layout.StickyLines)
                areaHeight = MathF.Max(areaHeight, sticky.Top + lineHeight);
            G.SetColor(background);
            G.FillRect((int)bounds.X, (int)bounds.Y, (int)areaWidth + 1, (int)MathF.Round(areaHeight) + 1);
            G.SaveState();
            G.IntersectScissor(bounds.X, bounds.Y, areaWidth, areaHeight);

            foreach (var sticky in layout.StickyLines)
            {
                var y = bounds.Y + sticky.Top;

                if (sticky.NumberText is { } number)
                {
                    G.SetFont(layout.Metrics.Font);
                    G.SetColor(colors.LineNumber);
                    var ny = y + (lineHeight + layout.Metrics.FontLineHeight) / 2f;
                    G.DrawString(number, (int)MathF.Round(layout.NumbersRight - sticky.NumberWidth), (int)MathF.Round(ny));
                }

                G.SaveState();
                G.IntersectScissor(layout.TextBounds.X, bounds.Y, layout.TextBounds.Width, areaHeight);
                var line = sticky.Line;

                foreach (var run in line.Runs)
                {
                    if (run.End <= run.Start)
                        continue;
                    G.SetFont(layout.Metrics.StyledFont(run.Style));
                    G.SetColor(run.Style.Foreground ?? colors.Foreground);
                    var x = layout.TextBounds.X + line.IndentX + line.XForDisplayIndex(run.Start);
                    var ry = y + (lineHeight + layout.Metrics.FontLineHeight) / 2f;
                    G.DrawString(
                        line.DisplayText.AsSpan(run.Start, run.End - run.Start),
                        (int)MathF.Round(x),
                        (int)MathF.Round(ry)
                    );
                }

                G.RestoreState();
            }

            G.RestoreState();
            G.SetColor(WithAlpha(colors.ScrollbarShadow, 0.6f));
            G.FillRect((int)bounds.X, (int)MathF.Round(bounds.Y + areaHeight) - 1, (int)areaWidth + 1, Math.Max(1, (int)scale));
        }

        foreach (var mark in layout.RulerMarks)
        {
            G.SetColor(mark.Color);
            G.FillRect(
                (int)MathF.Round(mark.Bounds.X),
                (int)MathF.Round(mark.Bounds.Y),
                Math.Max(1, (int)MathF.Round(mark.Bounds.Width)),
                Math.Max(1, (int)MathF.Round(mark.Bounds.Height))
            );
        }

        if (layout.VerticalScrollbar is { } vbar)
        {
            var color = _scrollbarDrag is ScrollbarDrag.Vertical
                ? colors.ScrollbarSliderActive
                : _verticalScrollbarHovered ? colors.ScrollbarSliderHover : colors.ScrollbarSlider;
            G.SetColor(color);
            G.FillRect(
                (int)MathF.Round(vbar.Thumb.X),
                (int)MathF.Round(vbar.Thumb.Y),
                Math.Max(1, (int)MathF.Round(vbar.Thumb.Width)),
                Math.Max(1, (int)MathF.Round(vbar.Thumb.Height))
            );
        }

        if (layout.HorizontalScrollbar is { } hbar)
        {
            var color = _scrollbarDrag is ScrollbarDrag.Horizontal
                ? colors.ScrollbarSliderActive
                : _horizontalScrollbarHovered ? colors.ScrollbarSliderHover : colors.ScrollbarSlider;
            G.SetColor(color);
            G.FillRect(
                (int)MathF.Round(hbar.Thumb.X),
                (int)MathF.Round(hbar.Thumb.Y),
                Math.Max(1, (int)MathF.Round(hbar.Thumb.Width)),
                Math.Max(1, (int)MathF.Round(hbar.Thumb.Height))
            );
        }

        if (layout.Minimap is { } minimap)
        {
            if (colors.MinimapBackground is { } background)
            {
                G.SetColor(background);
                G.FillRect(
                    (int)MathF.Round(minimap.Bounds.X),
                    (int)MathF.Round(minimap.Bounds.Y),
                    (int)MathF.Round(minimap.Bounds.Width),
                    (int)MathF.Round(minimap.Bounds.Height)
                );
            }

            G.SaveState();
            G.IntersectScissor(minimap.Bounds.X, minimap.Bounds.Y, minimap.Bounds.Width, minimap.Bounds.Height);
            _batchPositions.Clear();
            _batchColors.Clear();
            foreach (var block in layout.MinimapBlocks)
                AddQuad(_batchPositions, _batchColors, block.X, block.Y, block.Width, block.Height, block.Color);
            if (_batchPositions.Count > 0)
                G.FillTriangles(CollectionsMarshal.AsSpan(_batchPositions), CollectionsMarshal.AsSpan(_batchColors));

            if (layout.MinimapSliderVisible)
            {
                G.SetColor(_minimapHovered || _minimapDrag is not null ? colors.MinimapSliderHover : colors.MinimapSlider);
                G.FillRect(
                    (int)MathF.Round(minimap.Slider.X),
                    (int)MathF.Round(minimap.Slider.Y),
                    Math.Max(1, (int)MathF.Round(minimap.Slider.Width)),
                    Math.Max(1, (int)MathF.Round(minimap.Slider.Height))
                );
            }

            G.RestoreState();
        }

        if (layout.ScrollTop > 0)
        {
            G.SetColor(WithAlpha(colors.ScrollbarShadow, 0.6f));
            G.FillRect((int)bounds.X, (int)bounds.Y, (int)bounds.Width + 1, Math.Max(1, (int)scale));
        }

        G.RestoreState();
    }
}
