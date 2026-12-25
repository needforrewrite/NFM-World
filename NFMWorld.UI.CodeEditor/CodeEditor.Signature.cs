namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private sealed class SignatureState
    {
        public SignatureHelp? Help { get; set; }
        public SignatureHelpWidget? Widget { get; set; }
        public WidgetId WidgetId { get; set; }
    }

    private readonly SignatureState _signature = new();

    /// <summary>Whether parameter hints are showing.</summary>
    public bool IsSignatureHelpVisible => _signature.Widget is not null;

    private bool HideSignatureHelp()
    {
        var wasVisible = _signature.Widget is not null;
        _signature.Help = null;

        if (_signature.Widget is not null)
        {
            _signature.Widget = null;
            RemoveWidget(_signature.WidgetId);
        }

        return wasVisible;
    }

    private void SignatureHelpAfterTyping(string text)
    {
        if (text.Length == 0)
            return;
        var ch = text[^1];
        var providers = LanguageFeatures.Providers<ISignatureHelpProvider>(_model.LanguageId).ToList();

        if (providers.Count == 0)
            return;
        var isTrigger = providers.Any(provider => provider.TriggerCharacters.Contains(ch));
        var isRetrigger = providers.Any(provider => provider.RetriggerCharacters.Contains(ch));

        if (isTrigger)
        {
            TriggerSignatureHelp(new SignatureHelpTrigger(SignatureHelpTriggerKind.TriggerCharacter, ch));
        }
        else if (IsSignatureHelpVisible)
        {
            TriggerSignatureHelp(isRetrigger
                ? new SignatureHelpTrigger(SignatureHelpTriggerKind.TriggerCharacter, ch)
                : new SignatureHelpTrigger(SignatureHelpTriggerKind.ContentChange));
        }
    }

    /// <summary>Requests parameter hints at the cursor (Ctrl+Shift+Space or a trigger character).</summary>
    internal void TriggerSignatureHelp(SignatureHelpTrigger trigger)
    {
        var position = _cursors.Primary.Position;
        var providers = LanguageFeatures.Providers<ISignatureHelpProvider>(_model.LanguageId).ToList();

        if (providers.Count == 0)
        {
            HideSignatureHelp();

            return;
        }

        var context = _model.ProviderContext();
        SignatureHelp? result = null;

        foreach (var provider in providers)
        {
            var help = provider.ProvideSignatureHelp(context, position, trigger);

            if (help is null || help.Signatures.Count == 0)
                continue;
            result = help;

            break;
        }

        if (result is null)
            HideSignatureHelp();
        else
            ShowSignatureHelp(result, position);
    }

    private void ShowSignatureHelp(SignatureHelp help, TextPosition position)
    {
        _signature.Help = help;

        if (_signature.Widget is { } widget)
        {
            widget.SetHelp(help);
            SetContentWidgetPosition(_signature.WidgetId, position);

            return;
        }

        var newWidget = new SignatureHelpWidget(help, BuildMarkdownStyle(), _theme);
        _signature.Widget = newWidget;
        _signature.WidgetId = AddContentWidget(new ContentWidget
        {
            Position = position,
            Preference = [ContentWidgetPreference.Above, ContentWidgetPreference.Below],
            View = newWidget,
        });
    }

    private bool CycleSignature(int delta)
    {
        if (_signature.Widget is not { } widget || _signature.Help is not { } help)
            return false;
        var count = help.Signatures.Count;

        if (count < 2)
            return false;
        var next = ((help.ActiveSignature + delta) % count + count) % count;
        var updated = help with { ActiveSignature = next };
        _signature.Help = updated;
        widget.SetHelp(updated);

        return true;
    }
}
