using System.Numerics;
using Maxine.Extensions.Mathematics;
using NFMWorld.ClayDom.Events;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The find widget's inputs and toggles (Monaco's find state).</summary>
public sealed record FindOptions
{
    /// <summary>The search string.</summary>
    public string Query { get; init; } = "";

    /// <summary>The replacement; in regex mode <c>$1</c>, <c>$&amp;</c> and <c>$$</c> expand as in Monaco.</summary>
    public string Replace { get; init; } = "";

    /// <summary>Treat <see cref="Query"/> as a regular expression.</summary>
    public bool IsRegex { get; init; }

    /// <summary>Match case exactly.</summary>
    public bool MatchCase { get; init; }

    /// <summary>Only match whole words, as delimited by the editor's word separators.</summary>
    public bool WholeWord { get; init; }

    /// <summary>Search only within the selection captured when this was turned on.</summary>
    public bool InSelection { get; init; }
}

internal sealed class FindState
{
    public const int MatchesLimit = 19_999;

    public FindOptions Options { get; set; } = new();
    public bool Visible { get; set; }
    public bool ReplaceVisible { get; set; }
    public AnchorRange? Scope { get; set; }
    public List<OffsetRange> Matches { get; set; } = [];
    public int? MatchesVersion { get; set; }
    public int? Current { get; set; }
    public Anchor? SearchStart { get; set; }
    public List<DecorationId> Decorations { get; set; } = [];
    public List<DecorationId> CurrentDecoration { get; set; } = [];
    public FindWidget? Widget { get; set; }
    public WidgetId WidgetId { get; set; }
}

public sealed partial class CodeEditor
{
    private readonly FindState _find = new();

    private TextModel? _extensionModel;
    private Func<Rope, IReadOnlyList<Marker>>? _analyzer;
    private bool _analyzerDirty;
    private bool _analyzerInitial;
    private float _analyzerElapsed;

    /// <summary>The find widget's current query and toggles.</summary>
    public FindOptions FindOptions => _find.Options;

    /// <summary>Whether the find widget is open.</summary>
    public bool IsFindVisible => _find.Visible;

    /// <summary>The find widget's match counter, e.g. "3 of 15" or "No results"; null with no query.</summary>
    public string? FindStatus
    {
        get
        {
            if (_find.Options.Query.Length == 0)
                return null;
            if (_find.Matches.Count == 0)
                return "No results";
            var total = _find.Matches.Count >= FindState.MatchesLimit
                ? $"{FindState.MatchesLimit}+"
                : _find.Matches.Count.ToString();

            return _find.Current is { } current
                ? $"{current + 1} of {total}"
                : $"? of {total}";
        }
    }

    /// <summary>Matches found for the current query, in UTF-16 offsets.</summary>
    public IReadOnlyList<OffsetRange> FindMatches => _find.Matches;

    /// <summary>Updates the query and toggles; the selection moves to the first match after the search start.</summary>
    public void SetFindOptions(FindOptions options)
    {
        if (options.InSelection && !_find.Options.InSelection)
        {
            var selection = _cursors.Primary.Selection;
            var rope = _snapshot.Rope;
            var start = rope.PositionToOffset(selection.Start);
            var end = rope.PositionToOffset(selection.End);
            var buffer = _model.Buffer;
            _find.Scope = start < end
                ? new AnchorRange(buffer.AnchorBefore(start), buffer.AnchorAfter(end))
                : null;
        }
        else if (!options.InSelection)
        {
            _find.Scope = null;
        }

        var queryChanged = options.Query != _find.Options.Query
                           || options.IsRegex != _find.Options.IsRegex
                           || options.MatchCase != _find.Options.MatchCase
                           || options.WholeWord != _find.Options.WholeWord
                           || options.InSelection != _find.Options.InSelection;
        _find.Options = options;

        if (queryChanged)
        {
            _find.MatchesVersion = null;
            if (_find.Visible)
                MoveToMatchFromSearchStart();
            RefreshFindMatches();
        }
    }

    private SearchParams SearchParamsForFind() => new(
        _find.Options.Query,
        _find.Options.IsRegex,
        _find.Options.MatchCase,
        _find.Options.WholeWord ? _options.WordSeparators : null
    );

    private SearchData? SearchDataForFind() => SearchParamsForFind().Parse();

    private OffsetRange? ScopeRange()
    {
        if (_find.Scope is not { } scope)
            return null;

        return _model.Buffer.ResolveRange(scope);
    }

    private void MoveToMatchFromSearchStart()
    {
        if (SearchDataForFind() is not { } data)
            return;
        var start = _find.SearchStart is { } anchor ? _model.Buffer.Resolve(anchor) : 0;
        if (NextMatchInScope(data, start) is { } found)
            SelectMatch(found);
    }

    private OffsetRange? NextMatchInScope(SearchData data, int from)
    {
        var rope = _snapshot.Rope;

        if (ScopeRange() is { } scope)
        {
            var matches = Search.FindMatches(rope, data, scope, FindState.MatchesLimit);

            foreach (var match in matches)
            {
                if (match.Start >= from)
                    return match;
            }

            return matches.Count > 0 ? matches[0] : null;
        }

        return Search.FindNext(rope, data, from);
    }

    private OffsetRange? PreviousMatchInScope(SearchData data, int before)
    {
        var rope = _snapshot.Rope;

        if (ScopeRange() is { } scope)
        {
            var matches = Search.FindMatches(rope, data, scope, FindState.MatchesLimit);

            for (var i = matches.Count - 1; i >= 0; i--)
            {
                if (matches[i].End <= before)
                    return matches[i];
            }

            return matches.Count > 0 ? matches[^1] : null;
        }

        return Search.FindPrevious(rope, data, before);
    }

    private void SelectMatch(OffsetRange range)
    {
        var rope = _snapshot.Rope;
        var selection = new Selection(rope.OffsetToPosition(range.Start), rope.OffsetToPosition(range.End));
        var index = _find.Matches.IndexOf(range);
        _find.Current = index >= 0 ? index : null;
        SetSelections([selection]);
        UpdateCurrentMatchDecoration(range);
    }

    private OffsetRange SelectionOffsets()
    {
        var selection = _cursors.Primary.Selection;
        var rope = _snapshot.Rope;

        return new OffsetRange(rope.PositionToOffset(selection.Start), rope.PositionToOffset(selection.End));
    }

    /// <summary>Selects the next match after the selection.</summary>
    public void FindNext()
    {
        if (SearchDataForFind() is not { } data)
            return;
        var selection = SelectionOffsets();
        var from = selection.IsEmpty ? selection.Start : selection.End;
        var found = NextMatchInScope(data, from);
        if (found is { } match && match.IsEmpty && match.Start == from && !selection.IsEmpty)
            found = null;

        if (found is { } empty
            && empty.IsEmpty
            && empty.Start == from
            && selection.IsEmpty
            && from < _snapshot.Rope.Length)
        {
            var next = _snapshot.Rope.ClipOffset(from + 1, Bias.Right);
            found = NextMatchInScope(data, next);
        }

        if (found is { } result)
            SelectMatch(result);
    }

    /// <summary>Selects the match before the selection.</summary>
    public void FindPrevious()
    {
        if (SearchDataForFind() is not { } data)
            return;
        var selection = SelectionOffsets();
        if (PreviousMatchInScope(data, selection.Start) is { } found)
            SelectMatch(found);
    }

    /// <summary>Replaces the selected match and moves to the next one.</summary>
    public void ReplaceOne()
    {
        if (SearchDataForFind() is not { } data)
            return;
        var selection = SelectionOffsets();
        var rope = _snapshot.Rope;
        var matches = Search.FindMatches(rope, data, selection, 1);
        var isMatch = matches.Count > 0 && matches[0] == selection;

        if (isMatch && !_options.ReadOnly)
        {
            var (haystack, start) = Search.MatchContext(rope, data, selection);
            var replacement = Search.ExpandReplacement(
                data,
                _find.Options.IsRegex,
                haystack,
                new OffsetRange(selection.Start - start, selection.End - start),
                _find.Options.Replace
            );
            var before = rope.OffsetToPosition(selection.Start);
            var afterEnd = before;

            foreach (var ch in replacement)
            {
                if (ch == '\n')
                    afterEnd = new TextPosition(afterEnd.Row + 1, 0);
                else
                    afterEnd = afterEnd with { Column = afterEnd.Column + 1 };
            }

            var startPoint = rope.OffsetToPosition(selection.Start);
            var endPoint = rope.OffsetToPosition(selection.End);
            Apply(new EditOperation
            {
                Edits = [(new TextRange(startPoint, endPoint), replacement)],
                SelectionsAfter = [Selection.Collapsed(afterEnd)],
                Kind = EditOperationType.Other,
                PushStackElementBefore = true,
                PushStackElementAfter = true,
            });
        }

        FindNext();
    }

    /// <summary>Replaces every match in one undo step.</summary>
    public void ReplaceAll()
    {
        if (SearchDataForFind() is not { } data)
            return;
        if (_options.ReadOnly)
            return;
        var rope = _snapshot.Rope;
        var range = ScopeRange() ?? new OffsetRange(0, rope.Length);
        var matches = Search.FindMatches(rope, data, range, int.MaxValue);

        if (matches.Count == 0)
            return;

        var whole = data.IsMultiline ? rope.TextForRange(new OffsetRange(0, rope.Length)) : null;
        var edits = new List<(OffsetRange Range, string Text)>(matches.Count);

        foreach (var match in matches)
        {
            string haystack;
            int start;

            if (whole is not null)
            {
                haystack = whole;
                start = 0;
            }
            else
            {
                (haystack, start) = Search.MatchContext(rope, data, match);
            }

            var replacement = Search.ExpandReplacement(
                data,
                _find.Options.IsRegex,
                haystack,
                new OffsetRange(match.Start - start, match.End - start),
                _find.Options.Replace
            );
            edits.Add((match, replacement));
        }

        var before = _cursors.Selections.ToArray();
        _deferTextChanged++;
        _model.PushStackElement();
        var patch = _model.EditFrom(edits, null, this);
        if (patch is not null)
            _model.SetUndoMetadata(before, null);
        _model.PushStackElement();
        _deferTextChanged--;

        if (patch is not null)
        {
            TextChanged?.Invoke(Value);
            CursorsChanged(false);
        }
    }

    /// <summary>Selects every match (Alt+Enter).</summary>
    public void SelectAllMatches()
    {
        if (SearchDataForFind() is not { } data)
            return;
        var rope = _snapshot.Rope;
        var range = ScopeRange() ?? new OffsetRange(0, rope.Length);
        var matches = Search.FindMatches(rope, data, range, FindState.MatchesLimit);

        if (matches.Count == 0)
            return;
        SetSelections(
            matches
                .Select(match => new Selection(rope.OffsetToPosition(match.Start), rope.OffsetToPosition(match.End)))
                .ToList()
        );
    }

    private void RefreshFindMatches()
    {
        var version = _model.Version;

        if (!_find.Visible || _find.Options.Query.Length == 0)
        {
            _find.Matches.Clear();
            _find.MatchesVersion = null;
            _find.Current = null;
            SetFindDecorations([]);
            UpdateCurrentMatchDecoration(null);

            return;
        }

        if (_find.MatchesVersion == version)
            return;

        if (SearchDataForFind() is not { } data)
        {
            _find.Matches.Clear();
            SetFindDecorations([]);
            _find.MatchesVersion = null;

            return;
        }

        var rope = _snapshot.Rope;
        var range = ScopeRange() ?? new OffsetRange(0, rope.Length);
        var matches = Search.FindMatches(rope, data, range, FindState.MatchesLimit);
        _find.MatchesVersion = version;
        _find.Matches = matches;
        var selection = SelectionOffsets();
        var selected = matches.IndexOf(selection);
        _find.Current = selected >= 0 ? selected : null;
        SetFindDecorations(matches);
    }

    private void SetFindDecorations(List<OffsetRange> matches)
    {
        var colors = _theme.Colors;
        var old = _find.Decorations;
        _find.Decorations = [];

        if (old.Count == 0 && matches.Count == 0)
            return;
        var additions = matches.Select(range => (range, new DecorationOptions
        {
            Background = colors.FindMatchHighlightBackground,
            OverviewRuler = (colors.FindMatchOverview, OverviewRulerLane.Center),
            Stickiness = Stickiness.NeverGrowsWhenTypingAtEdges,
        }));
        _find.Decorations = _model.DeltaDecorations(this, old, additions);
    }

    private void UpdateCurrentMatchDecoration(OffsetRange? range)
    {
        var colors = _theme.Colors;
        var old = _find.CurrentDecoration;
        _find.CurrentDecoration = [];
        var additions = new List<(OffsetRange, DecorationOptions)>();

        if (range is { } found && _find.Visible)
        {
            additions.Add((found, new DecorationOptions
            {
                Background = colors.FindMatchBackground,
                Stickiness = Stickiness.NeverGrowsWhenTypingAtEdges,
                ZIndex = 1,
            }));
        }

        if (old.Count == 0 && additions.Count == 0)
            return;
        _find.CurrentDecoration = _model.DeltaDecorations(this, old, additions);
    }

    private void DetachFindFromModel()
    {
        SetFindDecorations([]);
        UpdateCurrentMatchDecoration(null);
        _find.Matches.Clear();
        _find.MatchesVersion = null;
        _find.Current = null;
        _find.Scope = null;
        _find.SearchStart = null;
    }

    private void ClearFindDecorations()
    {
        var old = _find.Decorations.Concat(_find.CurrentDecoration).ToList();
        _find.Decorations = [];
        _find.CurrentDecoration = [];
        if (old.Count > 0)
            _model.DeltaDecorations(this, old, []);
    }

    /// <summary>Opens the find widget, seeding the query from the selection or word at the cursor.</summary>
    public void OpenFind(bool replace)
    {
        var selection = _cursors.Primary.Selection;
        var rope = _snapshot.Rope;
        string? seed = null;

        if (!selection.IsEmpty && selection.Start.Row == selection.End.Row)
        {
            seed = rope.TextForRange(
                new OffsetRange(
                    rope.PositionToOffset(selection.Start),
                    rope.PositionToOffset(selection.End)
                )
            );
        }
        else if (selection.IsEmpty)
        {
            var config = BuildCursorConfig();

            if (Word.WordAt(config, rope, selection.Head) is { } word)
            {
                var text = rope.TextForRange(
                    new OffsetRange(
                        rope.PositionToOffset(word.Start),
                        rope.PositionToOffset(word.End)
                    )
                );
                if (text.Any(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                    seed = text;
            }
        }

        var start = rope.PositionToOffset(selection.Start);
        _find.SearchStart = _model.Buffer.AnchorBefore(start);
        _find.Visible = true;
        _find.ReplaceVisible = replace;
        _find.MatchesVersion = null;
        var options = _find.Options with { Query = seed ?? _find.Options.Query };

        if (_find.Widget is null)
        {
            var widget = new FindWidget(this, _theme);
            _find.Widget = widget;
            _find.WidgetId = AddOverlayWidget(new OverlayWidget
            {
                Position = OverlayPosition.TopRight,
                View = widget,
            });
        }

        _find.Options = _find.Options with { Query = "" };
        SetFindOptions(options);
        _find.Widget.SyncFromEditor(options, replace);
        _find.Widget.FocusFind();
    }

    /// <summary>Closes the find widget and returns focus to the editor.</summary>
    public void CloseFind()
    {
        if (!_find.Visible)
            return;
        _find.Visible = false;

        if (_find.Widget is { } widget)
        {
            _find.Widget = null;
            RemoveWidget(_find.WidgetId);
            _ = widget;
        }

        RefreshFindMatches();
        Focus();
    }

    // ----- Integration hooks ---------------------------------------------------

    partial void OnCreated()
    {
        _extensionModel = _model;
        _analyzerDirty = true;
        _analyzerInitial = true;
        _analyzerElapsed = 0f;
    }

    partial void OnDisposingExtension()
    {
        ClearDefinitionDecorations();
        ClearFindDecorations();
        _find.Widget = null;
        _suggest.Widget = null;
        _hover.Widget = null;
        _signature.Widget = null;
        _markerZone = null;
    }

    partial void OnGameTickExtension(float deltaMs)
    {
        TickHover(deltaMs);
        TickDefinition(deltaMs);
        TickAnalyzer(deltaMs);
    }

    private void TickAnalyzer(float deltaMs)
    {
        if (_analyzer is null || !_analyzerDirty)
            return;

        if (_model.Rope.LineCount > 50_000)
        {
            _analyzerElapsed = 0f;

            return;
        }

        if (!_analyzerInitial)
        {
            _analyzerElapsed += deltaMs;

            if (_analyzerElapsed < 250f)
                return;
        }

        _analyzerDirty = false;
        _analyzerInitial = false;
        _analyzerElapsed = 0f;
        SetMarkers("analyzer", _analyzer(_model.Rope));
    }

    partial void OnFocusChangedExtension(bool focused)
    {
        if (focused)
            return;
        HideHover();
        ClearDefinitionLink();
    }

    partial void OnLayoutExtension(EditorLayout layout)
    {
        if (_find.Widget is not null && _find.Widget.Refresh())
            _hookLayoutChanged = true;
    }

    partial void OnModelEditedExtension(bool own, EditKind kind, Patch patch)
    {
        RefreshFindMatches();
        _analyzerDirty = true;
        _analyzerElapsed = 0f;
    }

    partial void OnTextExternalSetExtension()
    {
        HideSuggest();
        HideSignatureHelp();
        HideHover();
        ClearDefinitionLink();
        RefreshFindMatches();
        _analyzerDirty = true;
        _analyzerElapsed = 0f;
    }

    partial void OnLanguageChangedExtension()
    {
        HideSuggest();
        HideSignatureHelp();
        HideHover();
        ClearDefinitionLink();
    }

    partial void OnOptionsChangedExtension()
    {
    }

    partial void OnCursorMovedExtension(bool autoscroll)
    {
    }

    partial void OnModelSetExtension()
    {
        if (ReferenceEquals(_extensionModel, _model))
        {
            HideSuggest();
            CloseMarkerZone();
            HideSignatureHelp();
            HideHover();
            ClearDefinitionLink();
            DetachFindFromModel();

            return;
        }

        _extensionModel = _model;
        _analyzerDirty = true;
        _analyzerElapsed = 0f;
        RefreshFindMatches();
    }

    partial void OnBeforeApplyEdit() => HideHover();

    partial void OnTextTypedExtension(string text)
    {
        SuggestAfterTyping(text);
        SignatureHelpAfterTyping(text);
    }

    partial void OnDeleteLeftExtension()
    {
        if (_suggest.Session is not null)
            RefilterSuggest();
        if (IsSignatureHelpVisible)
            TriggerSignatureHelp(new SignatureHelpTrigger(SignatureHelpTriggerKind.ContentChange));
    }

    partial void CommitSuggestionOnCharacter(char character) => CommitSuggestionOn(character);

    partial void AcceptSuggestionIfOpen() => _hookSuggestionAccepted = AcceptSuggestion();

    partial void HandleExtensionCommand(EditorCommand command)
    {
        _hookCommandHandled = true;

        switch (command)
        {
            case EditorCommand.StartFind:
                OpenFind(false);

                break;
            case EditorCommand.StartFindReplace:
                OpenFind(true);

                break;
            case EditorCommand.NextMatch:
                FindNext();

                break;
            case EditorCommand.PreviousMatch:
                FindPrevious();

                break;
            case EditorCommand.ReplaceOne:
                ReplaceOne();

                break;
            case EditorCommand.ReplaceAll:
                ReplaceAll();

                break;
            case EditorCommand.SelectAllMatches:
                SelectAllMatches();
                CloseFind();

                break;
            case EditorCommand.ToggleCaseSensitive:
                SetFindOptions(_find.Options with { MatchCase = !_find.Options.MatchCase });

                break;
            case EditorCommand.ToggleRegex:
                SetFindOptions(_find.Options with { IsRegex = !_find.Options.IsRegex });

                break;
            case EditorCommand.ToggleWholeWord:
                SetFindOptions(_find.Options with { WholeWord = !_find.Options.WholeWord });

                break;
            case EditorCommand.ToggleFindInSelection:
                SetFindOptions(_find.Options with { InSelection = !_find.Options.InSelection });

                break;
            case EditorCommand.GoToNextMarker:
                GoToMarker(true);

                break;
            case EditorCommand.GoToPreviousMarker:
                GoToMarker(false);

                break;
            case EditorCommand.GoToDefinition:
                GoToDefinition();

                break;
            case EditorCommand.TriggerParameterHints:
                TriggerSignatureHelp(new SignatureHelpTrigger(SignatureHelpTriggerKind.Invoke));

                break;
            case EditorCommand.TriggerSuggest:
                TriggerSuggest(CompletionTrigger.Invoke);

                break;
            case EditorCommand.ShowHover:
                ShowHoverAtCursor();

                break;
            default:
                _hookCommandHandled = false;

                break;
        }
    }

    partial void CloseExtensionPopups()
    {
        if (HideSuggest())
        {
            _hookPopupClosed = true;

            return;
        }

        if (CloseMarkerZone())
        {
            _hookPopupClosed = true;

            return;
        }

        if (HideSignatureHelp())
        {
            _hookPopupClosed = true;

            return;
        }

        if (HideHover())
        {
            _hookPopupClosed = true;

            return;
        }

        if (_find.Visible)
        {
            CloseFind();
            _hookPopupClosed = true;

            return;
        }

        _hookPopupClosed = false;
    }

    partial void OnEditorMouseMoveExtension(TextPosition? textPosition, Vector2 windowPosition, bool alt, bool ctrl, bool shift)
    {
        if (ctrl)
            DefinitionMouseMove(textPosition);
        else if (HasDefinitionLink)
            ClearDefinitionLink();
        HoverMouseMove(textPosition);
    }

    partial void OnWheelScrollExtension() => HideHover();

    partial void OnEditorMouseDownExtension(Vector2 windowPosition, bool secondary, bool ctrl, bool shift, bool alt)
    {
        HideSuggest();
        HideHover();
    }

    partial void HandleMoveCommandInExtension(MoveCommand command, bool select)
    {
        if (!select && IsSuggestVisible)
        {
            int? delta = command switch
            {
                MoveCommand.Up => -1,
                MoveCommand.Down => 1,
                MoveCommand.PageUp => -SuggestWidget.PageSize,
                MoveCommand.PageDown => SuggestWidget.PageSize,
                _ => null,
            };

            if (delta is { } by)
            {
                if (SuggestNavigate(by))
                {
                    _hookMoveHandled = true;

                    return;
                }
            }
            else
            {
                HideSuggest();
            }
        }

        if (!select
            && command is MoveCommand.Up or MoveCommand.Down
            && CycleSignature(command == MoveCommand.Up ? -1 : 1))
        {
            _hookMoveHandled = true;
        }
    }

    partial void QueryFindStateForMultiCursor()
    {
        _findVisibleForMultiCursor = _find.Visible;
        _findWholeWordForMultiCursor = _find.Options.WholeWord;
        _findMatchCaseForMultiCursor = _find.Options.MatchCase;
        _findRegexForMultiCursor = _find.Options.IsRegex;
        _findQueryForMultiCursor = _find.Options.Query;
    }

    partial void HandleDefinitionClickAt(TextPosition position, Vector2 windowPosition) =>
        _hookDefinitionHandled = FollowDefinitionLink(position);
}
