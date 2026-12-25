namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A language: identity, editing configuration and an optional tokenizer.</summary>
public sealed class Language(
    string id,
    string name,
    LanguageConfiguration configuration,
    MonarchTokenizer? tokenizer = null)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public LanguageConfiguration Configuration { get; } = configuration;
    public MonarchTokenizer? Tokenizer { get; } = tokenizer;
}

public static class LanguageRegistry
{
    private static readonly List<Language> Registered = [];

    /// <summary>Every registered language, in registration order.</summary>
    public static IReadOnlyList<Language> Languages => Registered;

    /// <summary>Resolves the names <c>nextEmbedded</c> uses against the registry.</summary>
    public static IEmbeddedLanguages Embedded { get; } = new RegisteredLanguages();

    /// <summary>Registers <paramref name="language"/>, replacing any language with the same id.</summary>
    public static Language Register(Language language)
    {
        Registered.RemoveAll(existing => existing.Id == language.Id);
        Registered.Add(language);

        return language;
    }

    /// <summary>The language with exactly this id.</summary>
    public static Language? ForId(string id)
    {
        foreach (var language in Registered)
        {
            if (language.Id == id)
                return language;
        }

        return null;
    }

    /// <summary>Finds a language by exact id, else by id or name ignoring case.</summary>
    public static Language? ForName(string name)
    {
        name = name.Trim();

        if (ForId(name) is { } exact)
            return exact;

        foreach (var language in Registered)
        {
            if (language.Id.Equals(name, StringComparison.OrdinalIgnoreCase)
                || language.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return language;
        }

        return null;
    }

    private sealed class RegisteredLanguages : IEmbeddedLanguages
    {
        public string? LanguageId(string name) => ForName(name)?.Id;

        public MonarchTokenizer? Tokenizer(string languageId) => ForId(languageId)?.Tokenizer;
    }
}
