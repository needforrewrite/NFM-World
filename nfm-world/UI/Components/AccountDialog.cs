using NFMWorld.Accounts;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;

namespace NFMWorld.UI.Components;

internal sealed class AccountDialog(Action? onSignedIn = null)
{
    private readonly AccountView _view = new();
    private CancellationTokenSource? _login;

    public bool IsOpen => _view.IsOpen;

    public void Open() => _view.Show();

    public void Close()
    {
        var login = _login;
        _login = null;
        login?.Cancel();
        _view.Hide();
    }

    public void SetStatus(string message) => _view.SetStatus(message, isError: false);

    public Node Build(Action? close = null) => _view.Build(
        new AccountView.Actions(
            SignIn: (username, password) => _ = SignInAsync(token =>
                GameSparker.AccountManager.LogInToLocalAccount(username, password, token)),
            Register: () => ShowResult(GameSparker.AccountManager.OpenRegistration()),
            SignOut: () =>
            {
                GameSparker.AccountManager.LogOut();
                Close();
            },
            Close: close ?? Close,
            ManageAccount: () => ShowResult(GameSparker.AccountManager.OpenAccountSecurity()),
            Discord: () => _ = SignInAsync(
                token => GameSparker.AccountManager.LogInWithDiscordAsync(
                    code => _view.SetBusy($"Finish signing in with Discord in your browser. The page should show {code}."),
                    token
                ),
                "Opening your browser..."
            )
        ),
        () => GameSparker.AccountManager.LoggedIn,
        () => GameSparker.AccountManager.ActiveAccount?.Username ?? "",
        () => GameSparker.AccountManager.ActiveAccount?.DeletionPendingUntil is { } date
            ? date.UtcDateTime.ToString("yyyy-MM-dd")
            : ""
    );

    private async Task SignInAsync(Func<CancellationToken, Task<RequestResult>> signIn, string message = "")
    {
        if (_login is not null)
            return;

        using var login = new CancellationTokenSource();
        _login = login;
        _view.SetBusy(message);
        var result = await signIn(login.Token);

        if (_login != login)
            return;
        _login = null;

        if (result.Success)
        {
            _view.Hide();
            onSignedIn?.Invoke();
        }
        else
        {
            ShowResult(result);
        }
    }

    private void ShowResult(RequestResult result) => _view.SetStatus(result.Message ?? "", isError: !result.Success);
}
