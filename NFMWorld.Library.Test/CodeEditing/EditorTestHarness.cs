using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

/// <summary>Drives a <see cref="CodeEditor"/> the way the UI runtime does, over <see cref="DummyBackend"/>.</summary>
internal sealed class EditorHost
{
    private readonly float _width;
    private readonly float _height;
    private readonly Func<string>? _previousGet;
    private readonly Action<string>? _previousSet;
    private string _clipboard = "";

    public EditorHost(string text, string? language = null, float width = 640f, float height = 400f, string? uri = null)
    {
        _width = width;
        _height = height;
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        _previousGet = TextInput.DefaultGetClipboardText;
        _previousSet = TextInput.DefaultSetClipboardText;
        TextInput.DefaultGetClipboardText = () => _clipboard;
        TextInput.DefaultSetClipboardText = value => _clipboard = value;

        var model = new TextModel(text);
        if (language is not null)
            model.WithLanguage(language);
        if (uri is not null)
            model.WithUri(uri);
        Editor = new CodeEditor(model);
        Root = new View { Name = "root" };
        Root.Styles = Root.Styles with { Width = width, Height = height };
        Editor.Styles = Editor.Styles with
        {
            Position = Position.Absolute,
            Left = 0f,
            Top = 0f,
            Width = width,
            Height = height,
        };
        Root.AddChild(Editor);
        Root.LayoutAndRender(new Vector2(width, height));
        Editor.Focus();
        Pump(0f);
    }

    public View Root { get; }

    public CodeEditor Editor { get; }

    public string Clipboard
    {
        get => _clipboard;
        set => _clipboard = value;
    }

    public float Width => _width;
    public float Height => _height;

    public void Pump(float ms = 200f)
    {
        Root.Update(ms);
        Root.LayoutAndRender(new Vector2(_width, _height));
    }

    public void Layout() => Root.LayoutAndRender(new Vector2(_width, _height));

    public void Cleanup()
    {
        TextInput.DefaultGetClipboardText = _previousGet;
        TextInput.DefaultSetClipboardText = _previousSet;
        FocusManager.ClearFocus();
    }

    public string Text => Editor.Model.Text();

    public List<(int Row, int Column)> Heads =>
        Editor.Selections.Select(selection => (selection.Head.Row + 1, selection.Head.Column + 1)).ToList();

    public void SetSelections(params (int Line, int Column, int EndLine, int EndColumn)[] selections)
    {
        Editor.SetSelections(
            selections
                .Select(s => new Selection(
                        new TextPosition(s.Line - 1, s.Column - 1),
                        new TextPosition(s.EndLine - 1, s.EndColumn - 1)
                    )
            )
                .ToList()
        );
    }

    public void SelectCollapsed(params (int Line, int Column)[] positions)
    {
        Editor.SetSelections(
            positions
                .Select(p => Selection.Collapsed(new TextPosition(p.Line - 1, p.Column - 1)))
                .ToList()
        );
    }

    public void Type(string text)
    {
        foreach (var ch in text)
            Editor.DispatchKeyTyped(new KeyboardTypingEvent(ch));
    }

    public void Press(Key key, Keys modifiers = default)
        => Editor.DispatchKeyPressed(new KeyboardEvent(key, key, modifiers));

    public void Stroke(string strokes)
    {
        foreach (var token in strokes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, modifiers) = ParseStroke(token);
            Press(key, modifiers);
        }
    }

    private static Keys Mod(Keys keys, Key key) => keys | key;

    public static (Key Key, Keys Keys) ParseStroke(string stroke)
    {
        var parts = stroke.Split('-');
        var keys = default(Keys);

        for (var i = 0; i < parts.Length - 1; i++)
        {
            keys = parts[i] switch
            {
                "secondary" or "ctrl" => Mod(keys, Key.LControlKey),
                "shift" => Mod(keys, Key.LShiftKey),
                "alt" => Mod(keys, Key.LMenu),
                _ => throw new ArgumentException($"unknown modifier {parts[i]}"),
            };
        }

        var name = parts[^1];

        return (ParseKey(name), keys);
    }

    private static Key ParseKey(string name)
    {
        if (name.Length == 1)
        {
            var ch = char.ToUpperInvariant(name[0]);

            if (ch is >= 'A' and <= 'Z')
                return Enum.Parse<Key>(ch.ToString());
            if (ch is >= '0' and <= '9')
                return Enum.Parse<Key>("D" + ch);

            return name switch
            {
                "[" => Key.OemOpenBrackets,
                "]" => Key.OemCloseBrackets,
                "\\" => Key.OemPipe,
                "-" => Key.OemMinus,
                "/" => Key.OemQuestion,
                ";" => Key.OemSemicolon,
                "'" => Key.OemQuotes,
                "," => Key.Oemcomma,
                "." => Key.OemPeriod,
                "=" => Key.Oemplus,
                _ => throw new ArgumentException($"unknown key {name}"),
            };
        }

        return name.ToLowerInvariant() switch
        {
            "left" => Key.Left,
            "right" => Key.Right,
            "up" => Key.Up,
            "down" => Key.Down,
            "home" => Key.Home,
            "end" => Key.End,
            "pageup" => Key.PageUp,
            "pagedown" => Key.PageDown,
            "escape" => Key.Escape,
            "backspace" => Key.Back,
            "delete" => Key.Delete,
            "tab" => Key.Tab,
            "enter" => Key.Enter,
            "space" => Key.Space,
            "insert" => Key.Insert,
            "f2" => Key.F2,
            "f3" => Key.F3,
            "f8" => Key.F8,
            "f12" => Key.F12,
            _ => throw new ArgumentException($"unknown key {name}"),
        };
    }

    public static readonly string RustConfigJson = """
                                                   {
                                                       "comments": { "lineComment": "//", "blockComment": ["/*", "*/"] },
                                                       "brackets": [["{", "}"], ["[", "]"], ["(", ")"]],
                                                       "autoClosingPairs": [
                                                           ["{", "}"],
                                                           ["[", "]"],
                                                           ["(", ")"],
                                                           { "open": "\"", "close": "\"", "notIn": ["string"] }
                                                       ],
                                                       "surroundingPairs": [["{", "}"], ["[", "]"], ["(", ")"], ["\"", "\""], ["<", ">"]],
                                                       "indentationRules": {
                                                           "increaseIndentPattern": "^.*\\{[^}\"'`]*$|^.*\\([^\\)\"'`]*$",
                                                           "decreaseIndentPattern": "^\\s*[})]"
                                                       }
                                                   }
                                                   """;

    public static Language RegisterRustLikeLanguage(string id = "editor-rust") =>
        LanguageRegistry.Register(new Language(id, "Editor Rust", LanguageConfiguration.FromJson(RustConfigJson)));
}
