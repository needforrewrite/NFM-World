namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The model a provider is asked about, as it was at the time of the request.</summary>
public sealed record ProviderContext(string? Uri, string? LanguageId, Rope Rope);

public interface ICompletionProvider
{
    /// <summary>Characters that open the suggest widget when typed.</summary>
    IReadOnlyList<char> TriggerCharacters => [];
    CompletionList ProvideCompletions(ProviderContext context, TextPosition position, CompletionTrigger trigger);
}

public sealed record Hover(IReadOnlyList<MarkdownString> Contents, TextRange? Range = null);

public interface IHoverProvider
{
    Hover? ProvideHover(ProviderContext context, TextPosition position);
}

/// <summary>A target range; a null <see cref="Uri"/> means the queried model.</summary>
public sealed record Location(string? Uri, TextRange Range);

public interface IDefinitionProvider
{
    IReadOnlyList<Location> ProvideDefinition(ProviderContext context, TextPosition position);
}

/// <summary>A parameter, located in its signature label by text or by range.</summary>
public sealed record ParameterInformation(string? Text, OffsetRange? Range = null, MarkdownString? Documentation = null);

public sealed record SignatureInformation(
    string Label,
    IReadOnlyList<ParameterInformation> Parameters,
    MarkdownString? Documentation = null,
    int? ActiveParameter = null);

public sealed record SignatureHelp(
    IReadOnlyList<SignatureInformation> Signatures,
    int ActiveSignature = 0,
    int ActiveParameter = 0);

public enum SignatureHelpTriggerKind
{
    Invoke,
    TriggerCharacter,
    ContentChange,
}

public readonly record struct SignatureHelpTrigger(SignatureHelpTriggerKind Kind, char Character = '\0');

public interface ISignatureHelpProvider
{
    IReadOnlyList<char> TriggerCharacters => ['(', ','];
    IReadOnlyList<char> RetriggerCharacters => [];
    SignatureHelp? ProvideSignatureHelp(ProviderContext context, TextPosition position, SignatureHelpTrigger trigger);
}

/// <summary>Providers by language id, in registration order.</summary>
public static class LanguageFeatures
{
    // A null language matches every model.
    private static readonly List<(string? Language, object Provider)> _providers = [];

    /// <summary>Registers a provider of any of the four kinds; dispose to remove it.</summary>
    public static IDisposable Register(string? languageId, object provider)
    {
        var entry = (languageId, provider);
        _providers.Add(entry);

        return new Registration(entry);
    }

    public static IEnumerable<T> Providers<T>(string? languageId)
    {
        foreach (var (language, provider) in _providers)
        {
            if (provider is T match && (language is null || language == languageId))
                yield return match;
        }
    }

    private sealed class Registration((string?, object) entry) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _providers.Remove(entry);
        }
    }
}
