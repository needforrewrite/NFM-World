using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.UI;

public class MessageWindow
{
    public enum ButtonType
    {
        OK,
        YesNo,
        OKCancel,
        Custom
    }

    public enum MessageResult
    {
        None,
        OK,
        Yes,
        No,
        Cancel,
        Custom1,
        Custom2,
        Custom3
    }

    private const int CheckboxSelection = -1;

    private sealed record Checkbox(string Label, Signal<bool> Checked);

    private sealed record Message(
        string Title,
        Func<string> Text,
        string[] Labels,
        MessageResult[] Results,
        Action<MessageResult>? Callback,
        Checkbox? Option);

    private readonly Signal<Message?> _message = new(null);
    private readonly Signal<int> _selected = new(0);
    private readonly Signal<bool> _showKeyboardSelection = new(false);
    public bool IsOpen => _message.Value is not null;
    public View? ActiveView { get; private set; }

    public void ShowMessage(string title, string message, Action<MessageResult>? callback = null)
        => Show(title, () => message, ["OK"], [MessageResult.OK], callback);

    public void ShowMessageWithCheckbox(string title, string message, string label, Action<bool> completed)
    {
        var option = new Checkbox(label, new Signal<bool>(false));
        Show(title, () => message, ["OK"], [MessageResult.OK], _ => completed(option.Checked.Value), option: option);
    }

    public void ShowYesNo(string title, string message, Action<MessageResult>? callback = null)
        => Show(title, () => message, ["Yes", "No"], [MessageResult.Yes, MessageResult.No], callback, 1);

    public void ShowConfirmationWithCheckbox(
        string title,
        string message,
        string confirmLabel,
        string checkboxLabel,
        Action<bool> confirmed
    )
    {
        var option = new Checkbox(checkboxLabel, new Signal<bool>(false));
        Show(
            title,
            () => message,
            [confirmLabel, "Cancel"],
            [MessageResult.OK, MessageResult.Cancel],
            result =>
            {
                if (result == MessageResult.OK)
                    confirmed(option.Checked.Value);
            },
            selected: 1,
            option: option
        );
    }

    public void ShowOKCancel(string title, string message, Action<MessageResult>? callback = null)
        => Show(title, () => message, ["OK", "Cancel"], [MessageResult.OK, MessageResult.Cancel], callback, 1);

    public void ShowCustom(string title, string message, string[] buttonLabels, Action<MessageResult>? callback = null)
        => Show(
            title,
            () => message,
            buttonLabels.ToArray(),
            buttonLabels.Select((_, index) => index switch
        {
            0 => MessageResult.Custom1, 1 => MessageResult.Custom2, 2 => MessageResult.Custom3,
            _ => MessageResult.None
        }).ToArray(),
            callback
        );

    public (Func<bool> IsCurrent, Action Close) ShowProgress(string title, Func<string> text, Action cancel)
    {
        Show(title, text, ["Cancel"], [MessageResult.Cancel], _ => cancel());

        return TrackCurrent();
    }

    public (Func<bool> IsCurrent, Action Close) TrackCurrent()
    {
        var message = _message.Value;
        bool IsCurrent() => message is not null && ReferenceEquals(_message.Value, message);

        return (IsCurrent, () => { if (IsCurrent()) Close(); });
    }

    private void Show(
        string title,
        Func<string> text,
        string[] labels,
        MessageResult[] results,
        Action<MessageResult>? callback,
        int selected = 0,
        Checkbox? option = null
    )
    {
        FocusManager.ClearFocus();
        _selected.Value = selected;
        _showKeyboardSelection.Value = false;
        _message.Value = new Message(title, text, labels, results, callback, option);
    }

    public void Close()
    {
        _message.Value = null;
        ActiveView = null;
        FocusManager.ClearFocus();
    }

    private void Complete(MessageResult result)
    {
        var callback = _message.Value?.Callback;
        Close();
        callback?.Invoke(result);
    }

    public bool HandleKey(Key key)
    {
        if (_message.Value is not { } message)
            return false;

        if (key == Key.Escape)
            Complete(message.Results.Length == 1 ? message.Results[0] : MessageResult.Cancel);
        else if (key is (Key.Left or Key.Right or Key.Up or Key.Down or Key.Tab) && message.Labels.Length > 0)
        {
            var first = message.Option is null ? 0 : CheckboxSelection;
            var count = message.Labels.Length - first;
            var direction = key is Key.Left or Key.Up ? -1 : 1;
            _selected.Value = first + (_selected.Value - first + direction + count) % count;
            _showKeyboardSelection.Value = true;
        }
        else if (key is (Key.Enter or Key.Space) && message.Results.Length > 0)
        {
            if (_selected.Value == CheckboxSelection && message.Option is { } option)
                option.Checked.Value = !option.Checked.Value;
            else
                Complete(message.Results[Math.Clamp(_selected.Value, 0, message.Results.Length - 1)]);
        }

        return true;
    }

    public Node BuildUi() => Sx.For(
        each: () => _message.Value is { } message ? new[] { message } : [],
        row: (message, _) => ActiveView = MessageDialog.Build(
            message.Title,
            message.Text,
            message.Labels.Select((label, index) => new MessageDialog.ActionButton(
                    label,
                    () => Complete(message.Results[index])
                )
            ).ToArray(),
            index => _showKeyboardSelection.Value && _selected.Value == index,
            message.Option is { } option
                ? Controls.Checkbox(
                    () => option.Checked.Value,
                    () =>
                    {
                        _selected.Value = CheckboxSelection;
                        _showKeyboardSelection.Value = false;
                        option.Checked.Value = !option.Checked.Value;
                    },
                    () => option.Label,
                    highlighted: () => _showKeyboardSelection.Value && _selected.Value == CheckboxSelection
                )
                : null,
            onPointerEnter: () => _showKeyboardSelection.Value = false
        )
    );
}
