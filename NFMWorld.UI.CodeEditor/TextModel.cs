namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Per-model editing options (Monaco <c>ITextModelUpdateOptions</c>).</summary>
public sealed record ModelOptions
{
    /// <summary>Columns per tab character (default 4).</summary>
    public int TabSize { get; init; } = 4;

    /// <summary>Columns per indentation level (default 4).</summary>
    public int IndentSize { get; init; } = 4;

    /// <summary>Indent with spaces instead of tabs (default true).</summary>
    public bool InsertSpaces { get; init; } = true;
}

/// <summary>Why the text changed.</summary>
public enum EditKind
{
    /// <summary>An edit through <see cref="TextModel.Edit"/> or an editing command.</summary>
    Edit,
    /// <summary>An undo.</summary>
    Undo,
    /// <summary>A redo.</summary>
    Redo,
    /// <summary><see cref="TextModel.SetValue"/>; undo history was cleared.</summary>
    SetValue,
}

/// <summary>Arguments of <see cref="TextModel.Edited"/>.</summary>
public sealed class TextModelEditedEventArgs(Patch patch, int version, EditKind kind, object? source, object? restore)
    : EventArgs
{
    /// <summary>The changes, in offsets of the previous text.</summary>
    public Patch Patch { get; } = patch;

    /// <summary>The model's version after the change.</summary>
    public int Version { get; } = version;

    /// <summary>What caused the change.</summary>
    public EditKind Kind { get; } = kind;

    /// <summary>The editor that made the edit, compared by reference.</summary>
    public object? Source { get; } = source;

    /// <summary>Cursor state to restore for undo/redo.</summary>
    public object? Restore { get; } = restore;
}

/// <summary>
/// A text document: buffer, undo history, language, decorations and markers, shared by any
/// number of editors.
/// </summary>
public sealed class TextModel
{
    private readonly DecorationSet _decorations = new();
    private readonly MarkerSet _markers = new();
    private ModelOptions _options = new();
    private string? _languageId;
    private string? _uri;
    private Language? _language;
    private TokenizationStore? _tokenization;
    private bool _languagePending;

    /// <summary>
    /// Creates a model holding <paramref name="text"/>. Line breaks are normalized to <c>\n</c>,
    /// the original ending is detected and a leading BOM is stripped.
    /// </summary>
    public TextModel(string text = "")
    {
        Buffer = new TextBuffer(text);
    }

    /// <summary>Raised after every text change, undo and redo.</summary>
    public event Action<TextModelEditedEventArgs>? Edited;

    /// <summary>Raised when <see cref="UpdateOptions"/> changes the options.</summary>
    public event Action? OptionsChanged;

    /// <summary>Raised when <see cref="SetLanguage"/> changes the language id.</summary>
    public event Action? LanguageChanged;

    /// <summary>Raised when decorations are added, removed or changed.</summary>
    public event Action? DecorationsChanged;

    /// <summary>The underlying text buffer.</summary>
    public TextBuffer Buffer { get; }

    /// <summary>The current text, with <c>\n</c> line breaks.</summary>
    public Rope Rope => Buffer.Rope;

    /// <summary>The current version; it changes with every edit, undo and redo.</summary>
    public int Version => Buffer.Version;

    /// <summary>The length in UTF-16 code units.</summary>
    public int Length => Buffer.Length;

    /// <summary>The model options.</summary>
    public ModelOptions Options => _options;

    /// <summary>The uri set with <see cref="WithUri"/>.</summary>
    public string? Uri => _uri;

    /// <summary>The language id set with <see cref="WithLanguage"/> or <see cref="SetLanguage"/>.</summary>
    public string? LanguageId => _languageId;

    /// <summary>The resolved language, if it has a registered definition.</summary>
    public Language? Language => _language;

    /// <summary>The line tokenizer, if the resolved language has a Monarch grammar.</summary>
    public TokenizationStore? Tokenization => _tokenization;

    /// <summary>Sets the language id, resolved lazily when the model is first shown.</summary>
    public TextModel WithLanguage(string languageId)
    {
        _languageId = languageId;
        _languagePending = true;

        return this;
    }

    /// <summary>Identifies the document for providers (Monaco model uris).</summary>
    public TextModel WithUri(string uri)
    {
        _uri = uri;

        return this;
    }

    public BufferSnapshot Snapshot() => Buffer.Snapshot();

    /// <summary>The text with the model's line ending (Monaco <c>getValue()</c>).</summary>
    public string Text() => Buffer.Text();

    public LineEnding LineEnding => Buffer.LineEnding;

    /// <summary>Sets the line ending <see cref="Text"/> joins lines with; not an edit.</summary>
    public void SetLineEnding(LineEnding lineEnding) => Buffer.LineEnding = lineEnding;

    /// <summary>Replaces the options, raising <see cref="OptionsChanged"/> if they differ.</summary>
    public void UpdateOptions(ModelOptions options)
    {
        if (_options == options)
            return;
        _options = options;
        OptionsChanged?.Invoke();
    }

    /// <summary>Resolves a pending language id and starts tokenizing.</summary>
    public void EnsureSyntax()
    {
        if (!_languagePending)
            return;
        _languagePending = false;
        _language = _languageId is null
            ? null
            : LanguageRegistry.ForId(_languageId) ?? LanguageRegistry.ForName(_languageId);
        _tokenization = _language?.Tokenizer is { } tokenizer ? new TokenizationStore(tokenizer) : null;
        _tokenization?.Reset(Buffer.Rope, Buffer.Version);
    }

    /// <summary>Changes the language id, resolving it immediately (Monaco <c>setModelLanguage</c>).</summary>
    public void SetLanguage(string? languageId)
    {
        if (_languageId == languageId)
            return;
        _languageId = languageId;
        _languagePending = true;
        EnsureSyntax();
        LanguageChanged?.Invoke();
    }

    /// <summary>What language feature providers see about this model.</summary>
    public ProviderContext ProviderContext() => new(_uri, _languageId, Buffer.Rope);

    /// <summary>Replaces the whole text and clears undo history (Monaco <c>setValue</c>).</summary>
    public void SetValue(string text)
    {
        if (text.StartsWith('\uFEFF'))
            text = text[1..];
        var len = Buffer.Length;
        var patch = Buffer.Edit([(new OffsetRange(0, len), text)]);
        Buffer.ClearHistory();
        _decorations.ApplyPatch(patch);
        _tokenization?.Reset(Buffer.Rope, Buffer.Version);

        Edited?.Invoke(new TextModelEditedEventArgs(patch, Buffer.Version, EditKind.SetValue, null, null));
    }

    /// <summary>Applies edits as one undo step; null when the ranges overlap.</summary>
    public Patch? Edit(IEnumerable<(OffsetRange Range, string Text)> edits) => EditFrom(edits, null, null);

    /// <summary>
    /// Applies edits on behalf of <paramref name="source"/>. With a <paramref name="group"/>,
    /// consecutive edits with the same group merge until <see cref="PushStackElement"/>.
    /// </summary>
    public Patch? EditFrom(
        IEnumerable<(OffsetRange Range, string Text)> edits,
        long? group = null,
        object? source = null
    )
    {
        var oldRope = Buffer.Rope;
        var oldVersion = Buffer.Version;
        Patch patch;

        try
        {
            patch = group is { } g ? Buffer.EditGrouped(edits, g) : Buffer.Edit(edits);
        }
        catch (OverlappingRangesException)
        {
            return null;
        }

        if (!patch.IsEmpty)
        {
            _decorations.ApplyPatch(patch);
            _tokenization?.ApplyEdits(Buffer.Rope, patch, oldRope, oldVersion, Buffer.Version);
            Edited?.Invoke(new TextModelEditedEventArgs(patch, Buffer.Version, EditKind.Edit, source, null));
        }

        return patch;
    }

    /// <summary>
    /// Replaces decorations <paramref name="old"/> with <paramref name="added"/> (UTF-16 ranges),
    /// returning the new ids (Monaco <c>deltaDecorations</c>). <paramref name="owner"/> restricts
    /// them to one editor.
    /// </summary>
    public List<DecorationId> DeltaDecorations(
        object? owner,
        IReadOnlyList<DecorationId> old,
        IEnumerable<(OffsetRange Range, DecorationOptions Options)> added
    )
    {
        var rope = Buffer.Rope;
        var clipped = added.Select(item =>
            {
                var start = rope.ClipOffset(Math.Clamp(item.Range.Start, 0, rope.Length), Bias.Left);
                var end = rope.ClipOffset(Math.Clamp(item.Range.End, 0, rope.Length), Bias.Right);

                return (new OffsetRange(start, Math.Max(start, end)), item.Options);
            }
        );
        var ids = _decorations.Delta(owner, old, clipped);
        DecorationsChanged?.Invoke();

        return ids;
    }

    /// <summary>Decorations intersecting <paramref name="range"/>, as seen by <paramref name="editor"/>.</summary>
    public List<Decoration> DecorationsInRange(OffsetRange range, object? editor) =>
        _decorations.InRange(range, editor);

    /// <summary>All decorations visible to <paramref name="editor"/>.</summary>
    public List<Decoration> AllDecorations(object? editor) => _decorations.All(editor);

    /// <summary>The decoration with <paramref name="id"/>, if it still exists.</summary>
    public Decoration? Decoration(DecorationId id) => _decorations.Get(id);

    /// <summary>Replaces the markers of <paramref name="owner"/>.</summary>
    public void SetMarkers(string owner, IReadOnlyList<Marker> markers)
    {
        _markers.SetMarkers(Buffer.Rope, _decorations, owner, markers);
        DecorationsChanged?.Invoke();
    }

    /// <summary>All markers with their current ranges, sorted by position.</summary>
    public IReadOnlyList<Marker> Markers() => _markers.Markers(Buffer.Rope, _decorations);

    /// <summary>Records cursor state with the most recent undo step.</summary>
    public void SetUndoMetadata(object? before, object? after) =>
        Buffer.SetLastTransactionMetadata(before, after);

    /// <summary>Ends the current undo step (Monaco <c>pushStackElement</c>).</summary>
    public void PushStackElement() => Buffer.PushStackElement();

    public bool CanUndo => Buffer.CanUndo;

    public bool CanRedo => Buffer.CanRedo;

    /// <summary>Undoes the last undo step on behalf of <paramref name="source"/>.</summary>
    public bool Undo(object? source = null)
    {
        var oldRope = Buffer.Rope;
        var oldVersion = Buffer.Version;
        var outcome = Buffer.Undo();

        return EmitUndo(outcome, EditKind.Undo, source, oldRope, oldVersion);
    }

    /// <summary>Redoes the last undone step on behalf of <paramref name="source"/>.</summary>
    public bool Redo(object? source = null)
    {
        var oldRope = Buffer.Rope;
        var oldVersion = Buffer.Version;
        var outcome = Buffer.Redo();

        return EmitUndo(outcome, EditKind.Redo, source, oldRope, oldVersion);
    }

    private bool EmitUndo(UndoOutcome? outcome, EditKind kind, object? source, Rope oldRope, int oldVersion)
    {
        if (outcome is null)
            return false;
        _decorations.ApplyPatch(outcome.Patch);
        _tokenization?.ApplyEdits(Buffer.Rope, outcome.Patch, oldRope, oldVersion, Buffer.Version);
        Edited?.Invoke(new TextModelEditedEventArgs(outcome.Patch, Buffer.Version, kind, source, outcome.Metadata));

        return true;
    }

    /// <summary>Runs <paramref name="budget"/> of background tokenizing; returns whether any row was tokenized.</summary>
    public bool AdvanceTokenization(TimeSpan budget) => _tokenization?.Advance(budget) ?? false;

    /// <summary>Tokenizes rows up to <paramref name="lastVisibleRow"/> before painting.</summary>
    public void EnsureRows(int lastVisibleRow) => _tokenization?.EnsureRows(lastVisibleRow);

    /// <summary>Monaco standard token type of the character at UTF-16 <paramref name="offset"/>.</summary>
    public StandardTokenType TokenTypeAt(int offset) =>
        _tokenization?.TokenTypeAt(Buffer.Rope, offset) ?? StandardTokenType.Other;

    /// <summary>Ranges of strings and comments intersecting <paramref name="range"/>.</summary>
    public List<OffsetRange> StringAndCommentRanges(OffsetRange range) =>
        _tokenization?.StringAndCommentRanges(Buffer.Rope, range) ?? [];
}
