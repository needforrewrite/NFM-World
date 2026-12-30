using Maxine.Extensions.Mathematics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor.Sx;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The find/replace widget shown at the top right of the editor.</summary>
public sealed class FindWidget : View
{
    private readonly CodeEditor _editor;
    private readonly EditorTheme _theme;
    private readonly TextInput _findInput;
    private readonly TextInput _replaceInput;
    private readonly View _findBox;
    private readonly View _replaceRow;
    private readonly View _replaceToggle;
    private readonly Text _replaceToggleLabel;
    private readonly Text _statusLabel;
    private readonly List<(View View, Func<FindOptions, bool> Active)> _toggles = [];
    private string _statusText = "";
    private string _replaceArrow = "▸";
    private bool _replaceVisible;
    private bool _noResults;
    private bool _syncing;
    private readonly Dictionary<View, bool> _toggleState = [];

    public FindWidget(CodeEditor editor, EditorTheme theme)
    {
        _editor = editor;
        _theme = theme;
        var colors = editor.Theme.Colors;
        var lineHeight = editor.Options.ResolvedLineHeight();

        IsFocusable = false;
        Styles = SxApi.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 4f,
            paddingTop: 4f,
            paddingBottom: 4f,
            paddingLeft: 4f,
            paddingRight: 4f,
            marginRight: 14f,
            backgroundColor: colors.WidgetBackground,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: colors.WidgetBorder
        );
        MousePressed = @event => @event.StopPropagation();

        _findInput = CreateInput();
        _replaceInput = CreateInput();
        _findInput.TextChanged = _ => PushOptions();
        _replaceInput.TextChanged = _ => PushOptions();
        _findInput.KeyPressed = OnInputKeyPressed;
        _replaceInput.KeyPressed = OnInputKeyPressed;

        _findBox = InputBox(_findInput, lineHeight);
        var replaceBox = InputBox(_replaceInput, lineHeight);

        _statusLabel = new Text
        {
            TextStyles = new TextStyles
            {
                ForegroundColor = colors.WidgetForeground,
                FontSize = 12f,
            },
            Styles = SxApi.Styles(minWidth: 70f),
        };

        _replaceToggleLabel = new Text
        {
            TextContent = "▸",
            TextStyles = new TextStyles
            {
                ForegroundColor = colors.WidgetForeground,
                FontSize = 12f,
            },
        };
        _replaceToggle = new View();
        _replaceToggle.Styles = SxApi.Styles(
            paddingLeft: 4f,
            paddingRight: 4f,
            borderRadius: 3f
        );
        _replaceToggle.AddChild(_replaceToggleLabel);
        _replaceToggle.MousePressed = @event =>
        {
            @event.StopPropagation();
            _replaceVisible = !_replaceVisible;
            Refresh();
        };

        var findRow = new View();
        findRow.Styles = SxApi.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 4f
        );
        findRow.AddChild(_replaceToggle);
        findRow.AddChild(_findBox);
        findRow.AddChild(Toggle("Aa", options => options.MatchCase, options => options with { MatchCase = !options.MatchCase }));
        findRow.AddChild(Toggle("ab", options => options.WholeWord, options => options with { WholeWord = !options.WholeWord }));
        findRow.AddChild(Toggle(".*", options => options.IsRegex, options => options with { IsRegex = !options.IsRegex }));
        findRow.AddChild(_statusLabel);
        findRow.AddChild(Button("↑", () => _editor.FindPrevious()));
        findRow.AddChild(Button("↓", () => _editor.FindNext()));
        findRow.AddChild(
            Toggle(
                "≡",
                options => options.InSelection,
                options => options with
            {
                InSelection = !options.InSelection
            }
            )
        );
        findRow.AddChild(Button("×", () => _editor.CloseFind()));
        AddChild(findRow);

        _replaceRow = new View();
        _replaceRow.Styles = SxApi.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 4f,
            paddingLeft: 18f,
            display: Display.None
        );
        _replaceRow.AddChild(replaceBox);
        _replaceRow.AddChild(Button("Replace", () => _editor.ReplaceOne()));
        _replaceRow.AddChild(Button("All", () => _editor.ReplaceAll()));
        AddChild(_replaceRow);

        Refresh();
    }

    private TextInput CreateInput()
    {
        var colors = _theme.Colors;
        var input = new TextInput
        {
            TextStyles = SxApi.TextStyles(
                foregroundColor: colors.WidgetForeground,
                fontSize: 12f,
                fontFamily: FontFamily.RobotoMono
            ),
            TextInputStyles = SxApi.TextInputStyles(
                cursorColor: colors.WidgetForeground,
                selectionColor: colors.SelectionBackground,
                placeholderColor: colors.LineNumber
            ),
        };
        input.Styles = SxApi.Styles(
            flexGrow: 1f,
            minWidth: 0f,
            height: MeasurementWidthHeight.Percent(100),
            backgroundColor: colors.InputBackground
        );

        return input;
    }

    private View InputBox(TextInput input, float lineHeight)
    {
        var colors = _theme.Colors;
        var box = new View();
        box.Styles = SxApi.Styles(
            width: 220f,
            height: lineHeight + 4f,
            paddingLeft: 2f,
            paddingRight: 2f,
            paddingTop: 2f,
            paddingBottom: 2f,
            backgroundColor: colors.InputBackground,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: new Color(0, 0, 0, 0)
        );
        box.MousePressed = @event => @event.StopPropagation();
        box.AddChild(input);

        return box;
    }

    private View Button(string label, Action action)
    {
        var colors = _theme.Colors;
        var text = new Text
        {
            TextContent = label,
            TextStyles = new TextStyles
            {
                ForegroundColor = colors.WidgetForeground,
                FontSize = 12f,
            },
        };
        var button = new View();
        button.Styles = SxApi.Styles(
            paddingLeft: 4f,
            paddingRight: 4f,
            borderRadius: 3f
        );
        button.AddChild(text);
        button.MousePressed = @event =>
        {
            @event.StopPropagation();
            action();
        };

        return button;
    }

    private View Toggle(string label, Func<FindOptions, bool> active, Func<FindOptions, FindOptions> update)
    {
        var colors = _theme.Colors;
        var text = new Text
        {
            TextContent = label,
            TextStyles = new TextStyles
            {
                ForegroundColor = colors.WidgetForeground,
                FontSize = 12f,
            },
        };
        var toggle = new View();
        toggle.AddChild(text);
        _toggles.Add((toggle, active));
        toggle.MousePressed = @event =>
        {
            @event.StopPropagation();
            _editor.SetFindOptions(update(_editor.FindOptions));
        };

        return toggle;
    }

    private void OnInputKeyPressed(KeyboardEvent @event)
    {
        var key = @event.KeyCode;
        var ctrl = @event.Keys.ControlKey;
        var shift = @event.Keys.ShiftKey;
        var alt = @event.Keys.Menu;

        if (key == Key.Escape)
        {
            _editor.CloseFind();
            _editor.MarkKeyHandled(Key.Escape);

            return;
        }

        if (key == Key.F3)
        {
            if (shift)
                _editor.FindPrevious();
            else
                _editor.FindNext();
            _editor.MarkKeyHandled(key);

            return;
        }

        if (key == Key.Enter)
        {
            if (ctrl)
                _editor.ReplaceAll();
            else if (alt)
                _editor.SelectAllMatches();
            else if (shift)
                _editor.FindPrevious();
            else if (_replaceInput.IsFocused)
                _editor.ReplaceOne();
            else
                _editor.FindNext();
            _editor.MarkKeyHandled(key);

            return;
        }

        if (key == Key.Tab)
        {
            if (!shift && _replaceVisible && _findInput.IsFocused)
                FocusReplace();
            else
                FocusFind();
            _editor.MarkKeyHandled(key);

            return;
        }

        if (key == Key.H && ctrl)
        {
            _replaceVisible = true;
            Refresh();
            FocusReplace();
            _editor.MarkKeyHandled(key);

            return;
        }

        if (alt)
        {
            if (key == Key.C)
                ToggleFindOption(options => options with { MatchCase = !options.MatchCase });
            else if (key == Key.R)
                ToggleFindOption(options => options with { IsRegex = !options.IsRegex });
            else if (key == Key.W)
                ToggleFindOption(options => options with { WholeWord = !options.WholeWord });
            else if (key == Key.L)
                ToggleFindOption(options => options with { InSelection = !options.InSelection });
            else
                return;
            _editor.MarkKeyHandled(key);
        }
    }

    private void ToggleFindOption(Func<FindOptions, FindOptions> update) =>
        _editor.SetFindOptions(update(_editor.FindOptions));

    private void PushOptions()
    {
        if (_syncing)
            return;
        var query = _findInput.Text ?? "";
        var replace = _replaceInput.Text ?? "";
        var options = _editor.FindOptions;

        if (query == options.Query && replace == options.Replace)
            return;
        _editor.SetFindOptions(options with { Query = query, Replace = replace });
    }

    internal void SyncFromEditor(FindOptions options, bool replaceVisible)
    {
        _replaceVisible = replaceVisible;
        _syncing = true;

        try
        {
            if ((_findInput.Text ?? "") != options.Query)
                _findInput.SetText(options.Query);
            if ((_replaceInput.Text ?? "") != options.Replace)
                _replaceInput.SetText(options.Replace);
        }
        finally
        {
            _syncing = false;
        }

        Refresh();
    }

    internal void FocusFind()
    {
        _findInput.SelectAll();
        _findInput.Focus();
    }

    internal void FocusReplace()
    {
        _replaceInput.SelectAll();
        _replaceInput.Focus();
    }

    /// <summary>Updates the inputs, status and toggles from the editor; returns whether anything changed.</summary>
    internal bool Refresh()
    {
        var changed = false;
        var colors = _theme.Colors;
        var options = _editor.FindOptions;
        _syncing = true;

        try
        {
            if ((_findInput.Text ?? "") != options.Query)
            {
                _findInput.SetText(options.Query);
                changed = true;
            }

            if ((_replaceInput.Text ?? "") != options.Replace)
            {
                _replaceInput.SetText(options.Replace);
                changed = true;
            }
        }
        finally
        {
            _syncing = false;
        }

        var display = _replaceVisible ? Display.Flex : Display.None;

        if (_replaceRow.Styles.Display != display)
        {
            _replaceRow.Styles = _replaceRow.Styles with { Display = display };
            changed = true;
        }

        var arrow = _replaceVisible ? "▾" : "▸";

        if (_replaceArrow != arrow)
        {
            _replaceArrow = arrow;
            _replaceToggleLabel.TextContent = arrow;
            changed = true;
        }

        var status = _editor.FindStatus ?? "";

        if (status != _statusText)
        {
            _statusText = status;
            _statusLabel.TextContent = status;
            changed = true;
        }

        var noResults = status == "No results";

        if (noResults != _noResults)
        {
            _noResults = noResults;
            _findBox.Styles = _findBox.Styles with
            {
                BorderColor = noResults ? new Color(255, 0, 0, 153) : new Color(0, 0, 0, 0),
            };
            changed = true;
        }

        foreach (var (view, active) in _toggles)
        {
            var isActive = active(options);

            if (_toggleState.TryGetValue(view, out var previous) && previous == isActive)
                continue;
            _toggleState[view] = isActive;
            view.Styles = SxApi.Styles(
                paddingLeft: 3f,
                paddingRight: 3f,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderRadius: 3f,
                backgroundColor: isActive ? colors.InputOptionActiveBackground : null,
                borderColor: isActive ? colors.InputOptionActiveBorder : new Color(0, 0, 0, 0)
            );
            changed = true;
        }

        return changed;
    }

    protected override void GameTick() => Refresh();
}
