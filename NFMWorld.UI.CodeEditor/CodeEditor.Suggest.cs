using System.Text;

namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private sealed class SuggestSession
    {
        public required TextPosition Position { get; init; }
        public required int WordStart { get; init; }
        public required CompletionModel Model { get; init; }
        public required bool Incomplete { get; init; }
        public int Selected { get; set; }
    }

    private sealed class SuggestState
    {
        public SuggestSession? Session { get; set; }
        public SuggestWidget? Widget { get; set; }
        public WidgetId WidgetId { get; set; }
    }

    private readonly SuggestState _suggest = new();

    /// <summary>Whether the suggest widget is showing.</summary>
    public bool IsSuggestVisible => _suggest.Widget is not null;

    internal List<string>? SuggestLabelsForTests()
    {
        if (_suggest.Widget is null)
            return null;
        var session = _suggest.Session;

        if (session is null)
            return null;

        return session.Model.Filtered
            .Select(scored => session.Model.Items[scored.Index].Label)
            .ToList();
    }

    private static bool IsCompletionWordChar(Rune rune) =>
        Rune.IsLetterOrDigit(rune) || rune.Value == '_' || rune.Value == '$';

    private int WordStartAt(TextPosition position)
    {
        var line = _snapshot.Rope.Line(position.Row);
        var column = 0;
        var start = 0;

        foreach (var rune in line.EnumerateRunes())
        {
            if (column >= position.Column)
                break;
            column += rune.Utf16SequenceLength;
            if (!IsCompletionWordChar(rune))
                start = column;
        }

        return start;
    }

    private LineContext LineContextAt(TextPosition position, int sessionColumn)
    {
        var line = _snapshot.Rope.Line(position.Row);
        var leading = line[..Math.Clamp(position.Column, 0, line.Length)];

        return new LineContext(leading, Math.Max(position.Column - sessionColumn, 0));
    }

    private MarkdownStyle BuildMarkdownStyle()
    {
        var colors = _theme.Colors;

        return new MarkdownStyle(
            colors.WidgetForeground,
            colors.InputOptionActiveBorder,
            colors.InputBackground,
            _options.FontFamily,
            _options.FontSize
        );
    }

    /// <summary>Closes the suggest widget (Escape, cursor moved away).</summary>
    private bool HideSuggest()
    {
        var wasVisible = _suggest.Widget is not null;
        _suggest.Session = null;

        if (_suggest.Widget is not null)
        {
            _suggest.Widget = null;
            RemoveWidget(_suggest.WidgetId);
        }

        return wasVisible;
    }

    /// <summary>Asks the completion providers for suggestions at the cursor (Ctrl+Space or a trigger).</summary>
    internal void TriggerSuggest(CompletionTrigger trigger)
    {
        var position = _cursors.Primary.Position;
        var providers = LanguageFeatures.Providers<ICompletionProvider>(_model.LanguageId).ToList();

        if (providers.Count == 0)
            return;
        var context = _model.ProviderContext();
        var list = new CompletionList();

        foreach (var provider in providers)
        {
            var result = provider.ProvideCompletions(context, position, trigger);

            if (result is null)
                continue;
            list.Incomplete |= result.Incomplete;
            list.Items.AddRange(result.Items);
        }

        var wordStart = WordStartAt(position);
        StartSession(list, position, wordStart);
    }

    private void StartSession(CompletionList list, TextPosition position, int wordStart)
    {
        var head = _cursors.Primary.Position;

        if (list.Items.Count == 0 || head.Row != position.Row || head.Column < wordStart)
        {
            HideSuggest();

            return;
        }

        var lineContext = LineContextAt(head, position.Column);
        var model = new CompletionModel(list.Items, position, wordStart, lineContext);
        _suggest.Session = new SuggestSession
        {
            Position = position,
            WordStart = wordStart,
            Model = model,
            Incomplete = list.Incomplete,
            Selected = model.PreselectedIndex(),
        };
        RefreshSuggestWidget();
    }

    private void RefreshSuggestWidget()
    {
        var session = _suggest.Session;

        if (session is null)
            return;

        if (session.Model.Filtered.Count == 0)
        {
            HideSuggest();

            return;
        }

        var anchor = new TextPosition(session.Position.Row, session.WordStart);
        var rows = session.Model.Filtered
            .Select(scored => new SuggestRow(session.Model.Items[scored.Index], scored.Highlights))
            .ToList();
        var state = new SuggestWidgetState(rows, session.Selected);

        if (_suggest.Widget is { } widget)
        {
            widget.SetState(state);
            SetContentWidgetPosition(_suggest.WidgetId, anchor);

            return;
        }

        var newWidget = new SuggestWidget(this, state, BuildMarkdownStyle(), _theme, _options.ResolvedLineHeight());
        _suggest.Widget = newWidget;
        _suggest.WidgetId = AddContentWidget(new ContentWidget
        {
            Position = anchor,
            Preference = [ContentWidgetPreference.Below, ContentWidgetPreference.Above],
            View = newWidget,
        });
    }

    private void SuggestAfterTyping(string text)
    {
        if (text.Length == 0)
            return;
        var ch = text[^1];
        var providers = LanguageFeatures.Providers<ICompletionProvider>(_model.LanguageId).ToList();

        if (providers.Count == 0)
            return;

        if (providers.Any(provider => provider.TriggerCharacters.Contains(ch)))
        {
            TriggerSuggest(CompletionTrigger.TriggerCharacter(ch));

            return;
        }

        if (_suggest.Session is not null)
        {
            if (IsCompletionWordChar(new Rune(ch)))
                RefilterSuggest();
            else
                HideSuggest();

            return;
        }

        if (IsCompletionWordChar(new Rune(ch)) && _options.QuickSuggestions)
        {
            var head = _cursors.Primary.Position;
            var offset = Math.Max(0, _snapshot.Rope.PositionToOffset(head) - 1);
            var token = _model.TokenTypeAt(offset);
            if (token is not (StandardTokenType.String or StandardTokenType.Comment))
                TriggerSuggest(CompletionTrigger.Invoke);
        }
    }

    private void RefilterSuggest()
    {
        var head = _cursors.Primary.Position;

        if (_suggest.Session is not { } session)
            return;

        if (head.Row != session.Position.Row || head.Column < session.WordStart)
        {
            HideSuggest();

            return;
        }

        if (session.Incomplete)
        {
            TriggerSuggest(CompletionTrigger.Incomplete);

            return;
        }

        var lineContext = LineContextAt(head, session.Position.Column);
        session.Model.SetLineContext(lineContext);
        session.Selected = session.Model.PreselectedIndex();
        RefreshSuggestWidget();
    }

    private bool SuggestNavigate(int delta)
    {
        if (_suggest.Session is not { } session)
            return false;
        var count = session.Model.Filtered.Count;

        if (count == 0 || _suggest.Widget is null)
            return false;
        var selected = session.Selected + delta;
        session.Selected = Math.Abs(delta) == 1
            ? ((selected % count) + count) % count
            : Math.Clamp(selected, 0, count - 1);
        RefreshSuggestWidget();

        return true;
    }

    internal void SelectSuggestion(int index)
    {
        if (_suggest.Session is { } session)
            session.Selected = index;
        RefreshSuggestWidget();
    }

    /// <summary>Accepts the selected suggestion (Enter/Tab). Returns whether one was accepted.</summary>
    internal bool AcceptSuggestion()
    {
        if (_suggest.Session is not { } session)
            return false;

        if (session.Selected < 0 || session.Selected >= session.Model.Filtered.Count)
        {
            HideSuggest();

            return false;
        }

        var scored = session.Model.Filtered[session.Selected];
        var item = session.Model.Items[scored.Index];
        HideSuggest();
        InsertCompletion(item, session.WordStart);

        return true;
    }

    private void InsertCompletion(CompletionItem item, int wordStart)
    {
        var head = _cursors.Primary.Position;
        int overwriteBefore;
        int overwriteAfter;

        if (item.Range is { } range && range.Start.Row == head.Row)
        {
            overwriteBefore = Math.Max(head.Column - range.Start.Column, 0);
            overwriteAfter = Math.Max(range.End.Column - head.Column, 0);
        }
        else
        {
            overwriteBefore = Math.Max(head.Column - wordStart, 0);
            overwriteAfter = 0;
        }

        var text = item.InsertText ?? item.Label;
        var insertedUtf16 = text.Length;
        var edits = new List<(TextRange Range, string Text)>();
        var selectionsAfter = new List<Selection>();
        long shift = 0;
        int? lastRow = null;

        foreach (var selection in _cursors.Selections.OrderBy(selection => selection.Head))
        {
            var at = selection.Head;
            var startColumn = Math.Max(at.Column - overwriteBefore, 0);
            var endColumn = Math.Min(at.Column + overwriteAfter, _snapshot.Rope.LineLength(at.Row));

            if (lastRow != at.Row)
            {
                shift = 0;
                lastRow = at.Row;
            }

            edits.Add((
                new TextRange(new TextPosition(at.Row, startColumn), new TextPosition(at.Row, endColumn)),
                text));
            var column = (int)(startColumn + shift + insertedUtf16);
            selectionsAfter.Add(Selection.Collapsed(new TextPosition(at.Row, column)));
            shift += insertedUtf16 - (endColumn - startColumn);
        }

        if (text.Contains('\n'))
        {
            selectionsAfter = edits.Select(edit =>
                {
                    var lines = edit.Text.Split('\n');
                    var last = lines[^1];

                    return Selection.Collapsed(new TextPosition(edit.Range.Start.Row + lines.Length - 1, last.Length));
                }
            ).ToList();
        }

        edits.AddRange(item.AdditionalTextEdits.Select(edit => (edit.Range, edit.NewText)));
        edits.Sort((a, b) => a.Range.Start.CompareTo(b.Range.Start));
        Apply(new EditOperation
        {
            Edits = edits,
            SelectionsAfter = selectionsAfter,
            Kind = EditOperationType.Other,
            PushStackElementBefore = true,
            PushStackElementAfter = true,
        });
    }

    private bool CommitSuggestionOn(char ch)
    {
        if (_suggest.Session is not { } session)
            return false;
        if (session.Selected < 0 || session.Selected >= session.Model.Filtered.Count)
            return false;
        var scored = session.Model.Filtered[session.Selected];
        var item = session.Model.Items[scored.Index];

        return item.CommitCharacters.Contains(ch) && AcceptSuggestion();
    }
}
