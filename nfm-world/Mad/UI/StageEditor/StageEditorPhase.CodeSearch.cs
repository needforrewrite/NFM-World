using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private sealed class StageCodeSearch(TextArea editor, Func<string?> source)
    {
        private readonly Signal<bool> _open = new(false);
        private readonly Signal<bool> _replace = new(false);
        private readonly Signal<string> _query = new("");
        private string _replacement = "";
        private TextInput? _findInput;

        public bool IsOpen => _open.Value;

        public void Open(bool replace)
        {
            if (!IsOpen && editor.SelectionAnchor is { } anchor && anchor != editor.CursorIndex)
            {
                var start = Math.Min(anchor, editor.CursorIndex);
                var end = Math.Max(anchor, editor.CursorIndex);
                var selection = editor.Value[start..end];
                if (!selection.Contains('\n') && !selection.Contains('\r'))
                    _query.Value = selection;
            }

            _open.Value = true;
            _replace.Value = replace;
            Find(includeSelection: true);

            if (_findInput is { } input)
            {
                input.SetText(_query.Value);
                input.Focus();
                input.SelectAll();
            }
        }

        public void Close()
        {
            _open.Value = false;
            editor.Focus();
        }

        public Node Build()
        {
            _findInput = Field(
                () => "",
                query =>
                {
                    _query.Value = query;
                    Find(includeSelection: true);
                },
                () => "Find in stage code",
                minWidth: 140,
                onSubmit: () => Find(),
                style: InputStyle
            );
            _findInput.Name = "Find in stage code";

            var replacementInput = Field(
                () => "",
                replacement => _replacement = replacement,
                () => "Replace with",
                minWidth: 140,
                onSubmit: Replace,
                style: InputStyle
            );
            replacementInput.Name = "Replace with";

            return Sx.View(
                style: () => Sx.Styles(
                    display: IsOpen ? Display.Flex : Display.None,
                    flexDirection: FlexDirection.Column,
                    flexShrink: 0,
                    gapRow: 6
                ),
                children:
                [
                    Sx.View(
                        style: RowStyle,
                        children:
                        [
                            _findInput,
                            ActionButton("PREVIOUS", () => Find(backwards: true)),
                            ActionButton("NEXT", () => Find()),
                            Sx.Text(style: () => Sx.TextStyles(fontSize: 11), text: MatchStatus),
                            ActionButton("CLOSE FIND", Close)
                        ]
                    ),
                    Sx.View(
                        style: () => RowStyle().Over(Sx.Styles(display: _replace.Value ? Display.Flex : Display.None)),
                        children:
                        [
                            replacementInput,
                            ActionButton("REPLACE", Replace),
                            ActionButton("REPLACE ALL", ReplaceAll)
                        ]
                    )
                ]
            );
        }

        private static Styles RowStyle() => Sx.Styles(
            alignItems: Align.Center,
            flexShrink: 0,
            flexWrap: Wrap.Wrap,
            gapColumn: 6,
            gapRow: 6
        );

        private static Styles InputStyle() => Sx.Styles(flexGrow: 1, width: 180, maxWidth: 420, height: 26);

        private string MatchStatus()
        {
            var query = _query.Value;

            if (!IsOpen || query.Length == 0)
                return "";

            return Matches(source() ?? "", query).Count() switch
            {
                0 => "No matches",
                1 => "1 match",
                var count => $"{count} matches"
            };
        }

        private static IEnumerable<int> Matches(string text, string query)
        {
            for (var start = 0;;)
            {
                var index = text.IndexOf(query, start, StringComparison.Ordinal);

                if (index < 0)
                    yield break;

                yield return index;
                start = index + query.Length;
            }
        }

        public void Find(bool backwards = false, bool includeSelection = false)
        {
            var query = _query.Value;

            if (query.Length == 0)
                return;

            var cursor = editor.CursorIndex;
            var anchor = editor.SelectionAnchor ?? cursor;
            var start = Math.Min(cursor, anchor);
            var nextFrom = includeSelection ? start : Math.Max(cursor, anchor);
            var matches = Matches(editor.Value, query);
            var index = backwards
                ? matches.LastOrDefault(match => match < start, -1)
                : matches.FirstOrDefault(match => match >= nextFrom, -1);
            if (index < 0)
                index = backwards ? matches.LastOrDefault(-1) : matches.FirstOrDefault(-1);

            if (index >= 0)
                editor.SetCaret(index + query.Length, index, revealWhenUnfocused: true);
            else if (includeSelection)
                editor.SetCaret(cursor, null);
        }

        private void Replace()
        {
            var query = _query.Value;

            if (editor.ReadOnly || query.Length == 0)
                return;

            var cursor = editor.CursorIndex;
            var anchor = editor.SelectionAnchor ?? cursor;
            var start = Math.Min(cursor, anchor);
            var end = Math.Max(cursor, anchor);
            var text = editor.Value;

            if (text.AsSpan(start, end - start).SequenceEqual(query))
            {
                editor.ApplyEdit(text[..start] + _replacement + text[end..]);
                editor.SetCaret(start + _replacement.Length, null, revealWhenUnfocused: true);
            }

            Find();
        }

        private void ReplaceAll()
        {
            var query = _query.Value;

            if (editor.ReadOnly || query.Length == 0)
                return;

            var text = editor.Value;
            var updated = text.Replace(query, _replacement, StringComparison.Ordinal);

            if (text == updated)
                return;

            editor.ApplyEdit(updated);
            editor.SetCaret(editor.CursorIndex, null);
        }
    }
}
