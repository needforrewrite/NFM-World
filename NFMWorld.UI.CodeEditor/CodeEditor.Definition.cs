namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private const float DefinitionDelayMs = 50f;

    private sealed class DefinitionState
    {
        public TextPosition? Pending { get; set; }
        public bool PendingActive { get; set; }
        public TextRange PendingWord { get; set; }
        public float PendingElapsed { get; set; }
        public (TextRange Range, List<Location> Locations)? Link { get; set; }
        public List<DecorationId> Decorations { get; set; } = [];
    }

    private readonly DefinitionState _definition = new();

    private bool HasDefinitionLink => _definition.Link is not null;

    private List<Location> RequestDefinitions(TextPosition position)
    {
        var locations = new List<Location>();
        var providers = LanguageFeatures.Providers<IDefinitionProvider>(_model.LanguageId).ToList();

        if (providers.Count == 0)
            return locations;
        var context = _model.ProviderContext();

        foreach (var provider in providers)
        {
            var found = provider.ProvideDefinition(context, position);
            if (found is not null)
                locations.AddRange(found);
        }

        return locations;
    }

    private void DefinitionMouseMove(TextPosition? position)
    {
        if (position is not { } at)
        {
            ClearDefinitionLink();

            return;
        }

        if (_definition.Link is { } link && link.Range.Start <= at && at < link.Range.End)
            return;
        if (_definition.Pending == at)
            return;
        ClearDefinitionLink();
        _definition.Pending = at;
        var config = BuildCursorConfig();

        if (Word.WordAt(config, _snapshot.Rope, at) is not { } word)
            return;
        _definition.PendingWord = word;
        _definition.PendingActive = true;
        _definition.PendingElapsed = 0f;
    }

    private void TickDefinition(float deltaMs)
    {
        if (!_definition.PendingActive)
            return;
        _definition.PendingElapsed += deltaMs;

        if (_definition.PendingElapsed < DefinitionDelayMs)
            return;
        _definition.PendingActive = false;

        if (_definition.Pending is not { } position)
            return;
        var word = _definition.PendingWord;
        var locations = RequestDefinitions(position);

        if (locations.Count == 0 || _definition.Pending != position)
            return;
        SetDefinitionLink(word, locations);
    }

    private void SetDefinitionLink(TextRange range, List<Location> locations)
    {
        var rope = _snapshot.Rope;
        var offsets = new OffsetRange(rope.PositionToOffset(range.Start), rope.PositionToOffset(range.End));
        var link = _theme.Colors.InputOptionActiveBorder;
        var old = _definition.Decorations;
        _definition.Decorations = _model.DeltaDecorations(this, old, [(offsets, new DecorationOptions
        {
            Underline = new DecorationUnderline(link, false),
            Text = new TokenStyle { Foreground = link },
        })]);
        _definition.Link = (range, locations);
    }

    private void ClearDefinitionLink()
    {
        _definition.Pending = null;
        _definition.PendingActive = false;
        _definition.PendingWord = default;
        _definition.Link = null;
        ClearDefinitionDecorations();
    }

    private void ClearDefinitionDecorations()
    {
        var old = _definition.Decorations;

        if (old.Count == 0)
            return;
        _definition.Decorations = [];
        _model.DeltaDecorations(this, old, []);
    }

    /// <summary>Follows the definition link under the mouse (Ctrl+click). Returns whether there was one.</summary>
    private bool FollowDefinitionLink(TextPosition position)
    {
        if (_definition.Link is not { } link)
            return false;
        if (!(link.Range.Start <= position && position <= link.Range.End))
            return false;
        var first = link.Locations.Count > 0 ? link.Locations[0] : null;
        ClearDefinitionLink();
        if (first is not null)
            GoToLocation(first);

        return true;
    }

    private void GoToLocation(Location location)
    {
        var sameModel = location.Uri is null || location.Uri == _model.Uri;
        if (sameModel)
            SetSelections([Selection.Collapsed(location.Range.Start)]);
        else
            OpenLocation?.Invoke(location);
    }

    /// <summary>F12: go to the definition of the symbol at the cursor.</summary>
    private void GoToDefinition()
    {
        var position = _cursors.Primary.Position;
        var locations = RequestDefinitions(position);
        if (locations.Count > 0)
            GoToLocation(locations[0]);
    }
}
