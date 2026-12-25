namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private const float HoverDelayMs = 300f;

    private sealed class HoverState
    {
        public bool PendingActive { get; set; }
        public TextPosition Pending { get; set; }
        public TextRange PendingRange { get; set; }
        public float PendingElapsed { get; set; }
        public TextRange? Range { get; set; }
        public HoverWidget? Widget { get; set; }
        public WidgetId WidgetId { get; set; }
    }

    private readonly HoverState _hover = new();

    /// <summary>Whether a hover card is showing.</summary>
    public bool IsHoverVisible => _hover.Widget is not null;

    private bool HideHover()
    {
        var wasVisible = _hover.Widget is not null;
        _hover.PendingActive = false;
        _hover.Range = null;

        if (_hover.Widget is not null)
        {
            _hover.Widget = null;
            RemoveWidget(_hover.WidgetId);
        }

        return wasVisible;
    }

    private void TickHover(float deltaMs)
    {
        if (!_hover.PendingActive)
            return;
        _hover.PendingElapsed += deltaMs;

        if (_hover.PendingElapsed < HoverDelayMs)
            return;
        _hover.PendingActive = false;
        var position = _hover.Pending;
        var (contents, hoverRange) = HoverRequests(position);

        if (contents.Count == 0)
            return;
        ShowHover(hoverRange ?? _hover.PendingRange, contents);
    }

    /// <summary>Shows the hover for the cursor position right away (Ctrl+K Ctrl+I).</summary>
    private void ShowHoverAtCursor()
    {
        var position = _cursors.Primary.Position;
        HideHover();
        var config = BuildCursorConfig();
        var range = Word.WordAt(config, _snapshot.Rope, position)
                    ?? new TextRange(position, position);
        var (contents, hoverRange) = HoverRequests(position);
        _hover.Range = range;
        if (contents.Count > 0)
            ShowHover(hoverRange ?? range, contents);
    }

    private void HoverMouseMove(TextPosition? position)
    {
        if (position is not { } at)
        {
            if (_hover.Widget is not null || _hover.PendingActive)
                HideHover();

            return;
        }

        if (_hover.Range is { } range && range.Start <= at && at <= range.End)
            return;
        HideHover();
        var config = BuildCursorConfig();
        var wordRange = Word.WordAt(config, _snapshot.Rope, at)
                        ?? new TextRange(at, at);
        _hover.Range = wordRange;
        _hover.Pending = at;
        _hover.PendingRange = wordRange;
        _hover.PendingElapsed = 0f;
        _hover.PendingActive = true;
    }

    private (List<MarkdownString> Contents, TextRange? Range) HoverRequests(TextPosition position)
    {
        var rope = _snapshot.Rope;
        var offset = rope.PositionToOffset(position);
        var contents = new List<MarkdownString>();

        foreach (var decoration in _model.DecorationsInRange(new OffsetRange(offset, offset), this))
        {
            if (decoration.Range.Start <= offset
                && offset <= decoration.Range.End
                && decoration.Options.HoverMessage is { } message)
                contents.Add(new MarkdownString(message));
        }

        TextRange? range = null;
        var providers = LanguageFeatures.Providers<IHoverProvider>(_model.LanguageId).ToList();

        if (providers.Count > 0)
        {
            var context = _model.ProviderContext();

            foreach (var provider in providers)
            {
                var hover = provider.ProvideHover(context, position);

                if (hover is null)
                    continue;
                contents.AddRange(hover.Contents);
                range ??= hover.Range;
            }
        }

        return (contents, range);
    }

    private void ShowHover(TextRange range, List<MarkdownString> contents)
    {
        HideHover();
        var widget = new HoverWidget(contents, BuildMarkdownStyle(), _theme);
        _hover.Range = range;
        _hover.Widget = widget;
        _hover.WidgetId = AddContentWidget(new ContentWidget
        {
            Position = range.Start,
            Preference = [ContentWidgetPreference.Above, ContentWidgetPreference.Below],
            View = widget,
        });
    }
}
