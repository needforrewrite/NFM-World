using NFMWorld.Accounts;
using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;
using static NFMWorld.UI.Components.CampaignControls;

namespace NFMWorld.Gameplay;

/// <summary>WORKSHOP → CAMPAIGN EDITOR.</summary>
public sealed partial class CampaignEditorPhase : BasePhase
{
    private enum Tab
    {
        Campaign,
        Stages,
        Ai
    }

    private readonly ContentPicker _picker = new();
    private readonly ArchivePublishDialog _publishDialog = new();

    // Bumped when the form has to be rebuilt; typing does not rebuild it.
    private readonly Signal<int> _revision = new(0);
    private readonly Signal<Tab> _tab = new(Tab.Campaign);
    private readonly Signal<int> _stage = new(0);
    private readonly Signal<bool> _dirty = new(false);
    private readonly Signal<string> _status = new("");
    private readonly Signal<bool> _showOpen = new(false);
    private View? _form;
    private CampaignDefinition _draft = NewCampaign();
    private bool _disposed;

    public override UiTheme UiTheme => UiThemes.Editor;

    public override DiscordPresence? Presence
        => DiscordPresenceBuilder.Simple(
            "campaign-editor",
            "Campaign Editor",
            string.IsNullOrWhiteSpace(_draft.Name) ? null : _draft.Name
        );

    public override Node BuildUi() => Sx.View(
        name: () => "Campaign editor",
        style: () => Sx.Styles(
            width: 100.Percent(),
            height: 100.Percent(),
            flexDirection: FlexDirection.Column,
            backgroundColor: new Color(5, 11, 25)
        ),
        children:
        [
            Toolbar(),
            Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    minHeight: 0,
                    gapColumn: 14,
                    paddingTop: 14,
                    paddingBottom: 14,
                    paddingLeft: 16,
                    paddingRight: 16
                ),
                children:
                [
                    Sx.Show(() => _tab.Value != Tab.Campaign, StageList),
                    FormScroller()
                ]
            ),
            _picker.Build(),
            OpenDialog(),
            PublishList(),
            _publishDialog.Build()
        ]
    );

    public override void Enter()
    {
        CarThumbnails.BeginUse(this);
        base.Enter();
    }

    public override void Exit()
    {
        base.Exit();
        CarThumbnails.EndUse(this);
    }

    public override void Render(NFMWorld.Graphics.ICommandBuffer cb, float alpha)
    {
        base.Render(cb, alpha);
        CarThumbnails.RenderPending(cb, id => _draft.Roster.Contains(id) || _picker.ShowsCar(id));
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (imguiWantsKeyboard || key != Key.Escape || GameSparker.MessageWindow.IsOpen)
            return;

        if (_publishDialog.IsOpen)
            _publishDialog.Close();
        else if (_picker.IsOpen)
            _picker.Close();
        else if (_showOpen.Value)
            _showOpen.Value = false;
        else if (_showPublish.Value)
            _showPublish.Value = false;
        else
            Discard(GameSparker.ReturnToMainMenu);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _disposed = true;
    }

    private static CampaignDefinition NewCampaign()
        => new(CampaignDefinition.CustomPrefix + Guid.NewGuid().ToString("N"), "New campaign", [], [], [], [], [])
        {
            Bundled = false
        };

    private Node Toolbar() => Sx.View(
        style: () => Sx.Styles(
            flexShrink: 0,
            alignItems: Align.Center,
            gapColumn: 8,
            paddingLeft: 16,
            paddingRight: 16,
            backgroundColor: EditorPalette.Bar,
            borderBottom: 1,
            borderColor: CardBorder
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 24,
                    fontFamily: FontFamily.Adventure,
                    fontStyle: FontStyle.Bold,
                    foregroundColor: EditorPalette.Blue
                ),
                layout: () => Sx.Styles(flexShrink: 0, marginRight: 12),
                text: () => "CAMPAIGN EDITOR"
            ),
            TabButton(Tab.Campaign, "CAMPAIGN"),
            TabButton(Tab.Stages, "STAGES"),
            TabButton(Tab.Ai, "AI"),
            Sx.Text(
                layout: () => Sx.Styles(flexGrow: 1, width: 0, minWidth: 0, marginLeft: 8),
                style: () => Sx.WrappingText(
                    fontSize: 11,
                    foregroundColor: _status.Value.Length > 0 ? Theme.Warning : Dim,
                    horizontalAlignment: TextHorizontalAlignment.Right
                ),
                text: () => _status.Value.Length > 0 ? _status.Value : _dirty.Value ? "Unsaved changes" : ""
            ),
            Command("NEW", () => Discard(() => Replace(NewCampaign())), "Campaign new"),
            Command("OPEN", () => Discard(() => _showOpen.Value = true), "Campaign open"),
            Command("SAVE", Save, "Campaign save"),
            Separator(),
            Command("TEST", TestDrive, "Campaign test"),
            Command("PUBLISH", Publish, "Campaign publish", primary: true),
            Separator(),
            Command("BACK", () => Discard(GameSparker.ReturnToMainMenu), "Campaign back")
        ]
    );

    private static Node Separator() => Sx.View(
        style: () => Sx.Styles(width: 1, height: 24, flexShrink: 0, backgroundColor: CardBorder)
    );

    private Node TabButton(Tab tab, string label) => MenuTab.Create(
        () => label,
        () => _tab.Value == tab,
        () =>
        {
            _tab.Value = tab;
            if (_form is not null)
                _form.ScrollTop = 0;
        },
        name: () => "Campaign tab " + label,
        style: () => Sx.Styles(minWidth: 0, paddingLeft: 18, paddingRight: 18, flexShrink: 0)
    );

    private Node FormScroller()
    {
        _form = Sx.View(
            name: () => "Campaign form",
            style: () => Sx.Styles(
                flexGrow: 1,
                minWidth: 0,
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingRight: 8
            ),
            children: (Func<object?>)(() =>
            {
                var (_, tab, _) = (_revision.Value, _tab.Value, _stage.Value);

                // The form reads the draft once; only the three signals above rebuild it.
                using var untracked = Signal.UntrackedScope();

                return Cards(
                    tab switch
                    {
                        Tab.Campaign => CampaignForm(),
                        Tab.Stages => StageForm(),
                        _ => AiForm()
                    }
                );
            })
        );

        return _form;
    }

    private void Change(CampaignDefinition draft, bool rebuild = true)
    {
        _draft = draft;
        _dirty.Value = true;
        _status.Value = "";

        if (rebuild)
            _revision.Value++;
    }

    private void Replace(CampaignDefinition draft, bool dirty = false)
    {
        _draft = draft;
        _stage.Value = 0;
        _tab.Value = Tab.Campaign;
        _dirty.Value = dirty;
        _status.Value = "";
        _revision.Value++;
        _ = PrepareReferencesAsync(draft);
    }

    /// <summary>Downloads what the draft references so names and AI settings can be shown.</summary>
    private async Task PrepareReferencesAsync(CampaignDefinition draft)
    {
        var assets = CampaignValidator.References(draft).Where(CampaignValidator.IsPublishableReference).ToArray();

        if (assets.Length == 0)
            return;

        using var client = new ArchiveContentClient(ArchiveEndpoint.Url);
        string? error = null;

        foreach (var reference in assets)
        {
            var result = await ContentCache.PrepareAsync(client, reference.Id, reference.Kind, CancellationToken.None);
            error ??= result.Error;
        }

        await LoadingWork.NextFrame;

        if (_disposed || _draft.Id != draft.Id)
            return;

        _revision.Value++;
        _status.Value = error ?? "";
    }

    private void Discard(Action then)
    {
        if (!_dirty.Value)
        {
            then();

            return;
        }

        GameSparker.MessageWindow.ShowYesNo(
            "Unsaved changes",
            "Discard the unsaved changes to this campaign?",
            result =>
            {
                if (result != MessageWindow.MessageResult.Yes || _disposed)
                    return;

                _dirty.Value = false;
                then();
            }
        );
    }

    private static string FileNameFor(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(
            name.Trim().ToLowerInvariant().Replace(' ', '_').Where(c => !invalid.Contains(c)).ToArray()
        ).Trim('.');

        return clean.Length > 0 ? clean : "campaign";
    }

    private void Save()
    {
        var file = FileNameFor(_draft.Name);
        var path = $"{CampaignDefinition.UserDirectory}/{file}.txt";

        if (VFS.FileExists(path) && ExistingId(file) != _draft.Id)
        {
            GameSparker.MessageWindow.ShowYesNo(
                "Overwrite",
                $"{file}.txt holds another campaign. Overwrite it?",
                result =>
                {
                    if (result == MessageWindow.MessageResult.Yes && !_disposed)
                        Write(path);
                }
            );

            return;
        }

        Write(path);
    }

    private static string? ExistingId(string file)
    {
        try
        {
            return CampaignDefinition.LoadLocal(file).Id;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return null;
        }
    }

    private void Write(string path)
    {
        try
        {
            VFS.WriteAllBytesAtomic(path, System.Text.Encoding.UTF8.GetBytes(_draft.Serialize()));
            _dirty.Value = false;
            _status.Value = $"Saved {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Value = "Could not save: " + ex.Message;
        }
    }

    private bool CheckValid()
    {
        var errors = CampaignValidator.Validate(_draft);

        if (errors.Count == 0)
            return true;

        GameSparker.MessageWindow.ShowMessage("Not ready yet", string.Join("\n", errors.Take(8)));

        return false;
    }

    private void TestDrive()
    {
        if (!CheckValid())
            return;

        try
        {
            GameSparker.PushPhase(new CampaignPhase(_draft, new CampaignProgress(), testDrive: true));
        }
        catch (Exception ex)
        {
            Logging.Error($"Could not test the campaign: {ex}");
            _status.Value = "Could not test the campaign: " + ex.Message;
        }
    }

    private Node OpenDialog() => EditorControls.Modal(
        () => _showOpen.Value,
        () => EditorControls.DialogPanel(
            () =>
            [
                EditorControls.DialogTitle("OPEN CAMPAIGN", "Your files, or a copy of an original."),
                Sx.View(
                    style: () => Sx.Styles(
                        maxHeight: 300,
                        minHeight: 0,
                        flexDirection: FlexDirection.Column,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: Column(
                        [
                            Label("START FROM AN ORIGINAL", 11, UiThemes.EditorBlue, bold: true),
                            ListButton("Copy NFM 1", () => OpenCopy("nfm1")),
                            ListButton("Copy NFM 2", () => OpenCopy("nfm2")),
                            Label("YOUR CAMPAIGNS", 11, UiThemes.EditorBlue, bold: true),
                            .. CampaignDefinition.LocalFiles().Select(file => ListButton(file, () => OpenLocal(file))),
                            CampaignDefinition.LocalFiles().Any() ? null : Paragraph("Nothing saved yet.")
                        ]
                    )
                ),
                Command("CANCEL", () => _showOpen.Value = false, "Campaign open cancel")
            ]
        )
    );

    private void OpenLocal(string file)
    {
        _showOpen.Value = false;

        try
        {
            var campaign = CampaignDefinition.LoadLocal(file);

            // A hand-written file without id() becomes a custom campaign on open.
            Replace(campaign.Bundled ? campaign with { Id = NewCampaign().Id, Bundled = false } : campaign);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            _status.Value = ex.Message;
        }
    }

    private void OpenCopy(string id)
    {
        _showOpen.Value = false;
        var original = CampaignDefinition.Load(id);
        Replace(original with { Id = NewCampaign().Id, Name = original.Name + " copy", Bundled = false }, dirty: true);
    }

    // ── Shared form pieces ────────────────────────────────────────────

    private static View Column(IEnumerable<Node?> children) => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 6),
        children: [.. children.OfType<Node>()]
    );

    /// <summary>Cards side by side where they fit, stacked where they do not.</summary>
    private static View Cards(IEnumerable<Node?> cards) => Sx.View(
        style: () => Sx.Styles(
            width: 100.Percent(),
            flexShrink: 0,
            flexWrap: NFMWorld.Reactor.Wrap.Wrap,
            gapColumn: 12,
            gapRow: 12
        ),
        children: [.. cards.OfType<Node>()]
    );

    private static Node Flow(IEnumerable<Node> children, float gap = 6) => Sx.View(
        style: () => Sx.Styles(
            width: 100.Percent(),
            flexShrink: 0,
            flexWrap: NFMWorld.Reactor.Wrap.Wrap,
            alignItems: Align.Center,
            gapColumn: gap,
            gapRow: gap
        ),
        children: [.. children]
    );

    /// <summary>A label column and a field that takes the rest of the card.</summary>
    private static Node Line(string label, Node field, params Node[] after) => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, alignItems: Align.Center, gapColumn: 8, minHeight: 34),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: EditorPalette.TextBlue),
                layout: () => Sx.Styles(width: 120, flexShrink: 0),
                text: () => label
            ),
            Sx.View(
                style: () => Sx.Styles(flexGrow: 1, width: 0, minWidth: 0, flexDirection: FlexDirection.Column),
                children: field
            ),
            .. after
        ]
    );

    private static Node Value(string text) => Paragraph(text, 13, Theme.TextPrimary);

    private static string Shorten(string id) => id.Length > 32 ? id[..32] + "…" : id;

    private static Node ListButton(string label, Action action) => Pressable(
        action,
        hot => Toggled(false, hot, 6).Over(
            Sx.Styles(width: 100.Percent(), height: 32, flexShrink: 0, alignItems: Align.Center, paddingLeft: 12)
        ),
        "Campaign item " + label,
        Label(label, 13)
    );

    /// <summary>A car picture with its name; lit while <paramref name="on"/>.</summary>
    private static Node CarTile(string car, bool on, Action<bool> set, string name) => Pressable(
        () => set(!on),
        hot => Toggled(on, hot, 8).Over(
            Sx.Styles(
                width: 109,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                alignItems: Align.Center,
                gapRow: 2,
                paddingTop: 4,
                paddingBottom: 5,
                paddingLeft: 4,
                paddingRight: 4,
                opacity: on || hot ? 1 : 0.6f
            )
        ),
        name,
        GarageView.CarThumbnail(car),
        Paragraph(CarName(car), 11, on ? Theme.TextPrimary : Bright, center: true)
    );

    /// <summary>A text field that keeps what was typed even while it does not parse.</summary>
    private static Node Input(string initial, Action<string> apply, string placeholder = "")
    {
        var value = new Signal<string>(initial);

        return EditorControls.Field(
            () => value.Value,
            text =>
            {
                value.Value = text;
                apply(text);
            },
            placeholder: () => placeholder,
            style: () => Sx.Styles(width: 100.Percent(), minWidth: 0, height: 34, flexShrink: 0, paddingTop: 7, paddingLeft: 12),
            textStyle: () => Sx.TextStyles(fontSize: 13)
        );
    }

    /// <summary>A dropdown over ids; the current one is listed even when it is not an option.</summary>
    private static Node Select(
        string current,
        IReadOnlyList<(string Value, string Label)> options,
        Action<string> set,
        string? name = null
    )
    {
        var all = options.Any(option => option.Value == current) ? options : [.. options, (current, current)];
        var index = 0;

        while (all[index].Value != current)
            index++;

        return Controls.Dropdown(
            () => all.Select(option => option.Label).ToArray(),
            () => index,
            picked => set(all[picked].Value),
            // Limited to the parent's width, so it fills its column.
            width: 4000,
            name: name
        );
    }
}
