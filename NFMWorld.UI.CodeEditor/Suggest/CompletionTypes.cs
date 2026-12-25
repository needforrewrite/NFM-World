namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Markdown text.</summary>
public readonly record struct MarkdownString(string Text)
{
    public static implicit operator MarkdownString(string value) => new(value);
    public override string ToString() => Text;
}

/// <summary>Completion item kinds, in Monaco's order (the order breaks sorting ties).</summary>
public enum CompletionItemKind
{
    Method = 0,
    Function = 1,
    Constructor = 2,
    Field = 3,
    Variable = 4,
    Class = 5,
    Struct = 6,
    Interface = 7,
    Module = 8,
    Property = 9,
    Event = 10,
    Operator = 11,
    Unit = 12,
    Value = 13,
    Constant = 14,
    Enum = 15,
    EnumMember = 16,
    Keyword = 17,
    Text = 18,
    Color = 19,
    File = 20,
    Reference = 21,
    Folder = 22,
    TypeParameter = 23,
    Snippet = 24,
}

/// <summary>A completion item.</summary>
public sealed class CompletionItem
{
    /// <summary>The text shown in the suggest widget.</summary>
    public string Label { get; set; } = "";

    /// <summary>Picks the icon shown next to the label; also used to order snippets.</summary>
    public CompletionItemKind Kind { get; set; } = CompletionItemKind.Text;

    /// <summary>Shown next to the label (e.g. a type signature).</summary>
    public string? Detail { get; set; }

    /// <summary>Shown in the details pane while the item is selected.</summary>
    public MarkdownString? Documentation { get; set; }

    /// <summary>Sorts items with equal filter scores; defaults to the label.</summary>
    public string? SortText { get; set; }

    /// <summary>Text matched against what was typed; defaults to the label.</summary>
    public string? FilterText { get; set; }

    /// <summary>Inserted on accept; defaults to the label.</summary>
    public string? InsertText { get; set; }

    /// <summary>The single-line range to replace; defaults to the word before the cursor.</summary>
    public TextRange? Range { get; set; }

    /// <summary>Prefer selecting this item when it ties for the best filter score.</summary>
    public bool Preselect { get; set; }

    /// <summary>Typing one of these accepts the item, then inserts the character.</summary>
    public List<char> CommitCharacters { get; set; } = [];

    /// <summary>Edits applied elsewhere (e.g. imports) when accepted.</summary>
    public List<(TextRange Range, string NewText)> AdditionalTextEdits { get; set; } = [];

    public CompletionItem()
    {
    }

    public CompletionItem(string label, CompletionItemKind kind)
    {
        Label = label;
        Kind = kind;
    }
}

/// <summary>A completion list.</summary>
public sealed class CompletionList
{
    /// <summary>The suggestions. Lists from several providers are concatenated.</summary>
    public List<CompletionItem> Items { get; set; } = [];

    /// <summary>More typing should re-query instead of filtering.</summary>
    public bool Incomplete { get; set; }
}

/// <summary>Why completion was requested.</summary>
public enum CompletionTriggerKind
{
    /// <summary>Typing a word character or Ctrl+Space.</summary>
    Invoke,
    /// <summary>Typing one of the provider's trigger characters.</summary>
    TriggerCharacter,
    /// <summary>Re-query of an incomplete list.</summary>
    Incomplete,
}

/// <summary>Why completion was requested, plus the trigger character when there is one.</summary>
public readonly record struct CompletionTrigger(CompletionTriggerKind Kind, char Character = '\0')
{
    public static CompletionTrigger Invoke => new(CompletionTriggerKind.Invoke);
    public static CompletionTrigger TriggerCharacter(char character) => new(CompletionTriggerKind.TriggerCharacter, character);
    public static CompletionTrigger Incomplete => new(CompletionTriggerKind.Incomplete);
}
