using System.Globalization;
using Maxine.Extensions;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary.StageGeneration;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static readonly string[] GenerationSizes = ["Small", "Medium", "Large"];
    private static readonly string[] GenerationPalettes = [.. StageGenerator.Palettes.Select(
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase
    )];

    private bool _showStageGeneration;
    private CancellationTokenSource? _stageGeneration;
    private string _stageGenerationError = "";

    private void OpenStageGeneration()
    {
        _stageGenerationError = "";
        _showStageGeneration = true;
        Touch();
    }

    private void CloseStageGeneration()
    {
        _showStageGeneration = false;
        _stageGeneration?.Cancel();
        _stageGeneration = null;
        Touch();
    }

    private async Task GenerateStageAsync(StageGenerationOptions options)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_editorLoading.Token);
        _stageGeneration = request;
        _stageGenerationError = "";
        Touch();
        bool IsCurrent() => !_editorDisposed && ReferenceEquals(_stageGeneration, request) && !request.IsCancellationRequested;

        try
        {
            await LoadingWork.NextFrame;

            if (!IsCurrent())
                return;

            var source = await Task.Run(() => StageGenerator.Generate(options, request.Token), request.Token);
            await LoadingWork.NextFrame;

            if (!IsCurrent())
                return;

            var stem = $"generated_{options.Seed.ToString(CultureInfo.InvariantCulture)}";
            var file = stem;
            for (var suffix = 2; _openingStages.Contains(file)
                 || FindOpenStageTab(file) >= 0
                 || VFS.FileExists($"data/stages/user/{file}.txt"); suffix++)
                file = $"{stem}_{suffix}";

            await LoadStageAsync(file, importIsCurrent: IsCurrent, importedSource: source, unsavedDraft: true);

            if (IsCurrent())
            {
                _stageGeneration = null;
                CloseStageGeneration();
                GoToStartLine();
            }
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (IsCurrent())
                _stageGenerationError = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_stageGeneration, request))
            {
                _stageGeneration = null;
                Touch();
            }
        }
    }

    private Node StageGenerationDialog() => Modal(
        Observe(() => _showStageGeneration),
        BuildStageGenerationDialog,
        style: () => Sx.Styles(zIndex: 60),
        name: () => "Stage dialog GENERATE STAGE"
    );

    private Node BuildStageGenerationDialog()
    {
        var defaults = new StageGenerationOptions(Random.Shared.Next());
        var size = new Signal<int>((int)defaults.Size);
        var palette = new Signal<int>(0);
        var walls = new Signal<bool>(defaults.Walls);
        var seed = Number("Seed", defaults.Seed, int.MinValue, int.MaxValue);
        var laps = Number("Laps", defaults.Laps, 1, 99);
        var checkpoints = Number("Checkpoints", defaults.Checkpoints, 2, 20);
        var ramps = Number("Small ramps", defaults.Ramps, 0, 24);
        var bigRamps = Number("Big ramps", defaults.BigRamps, 0, 8);
        var gaps = Number("Road gaps", defaults.RoadGaps, 0, 8);
        var raised = Number("Raised pairs", defaults.RaisedPairs, 0, 8);
        var twisters = Number("Twister pairs", defaults.TwisterPairs, 0, 8);
        var coasters = Number("Rollercoasters", defaults.Rollercoasters, 0, 8);
        var fix = Number("Fix sections", defaults.FixSections, 0, 8);
        var scenery = Number("Scenery pieces", defaults.Scenery, 0, 100);

        void Submit()
        {
            if (_stageGeneration is not null)
                return;

            try
            {
                var options = new StageGenerationOptions(
                    seed.Read()!.Value,
                    (StageGenerationSize)size.Value,
                    StageGenerator.Palettes[palette.Value],
                    laps.Read()!.Value,
                    checkpoints.Read()!.Value,
                    ramps.Read(),
                    bigRamps.Read()!.Value,
                    gaps.Read()!.Value,
                    raised.Read()!.Value,
                    twisters.Read()!.Value,
                    coasters.Read()!.Value,
                    fix.Read()!.Value,
                    walls.Value,
                    scenery.Read()!.Value
                );
                DismissPropertyDropdowns();
                _ = GenerateStageAsync(options);
            }
            catch (FormatException ex)
            {
                _stageGenerationError = ex.Message;
                Touch();
            }
        }

        return DialogPanel(
            () => [
                DialogTitle("GENERATE STAGE", "Create a seeded circuit in a new unsaved tab."),
                Sx.View(
                    name: () => "Stage generation settings",
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        gap: 7,
                        minHeight: 0,
                        flexShrink: 1,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: [
                        Row(
                            seed.Field,
                            Labeled(
                                "Size",
                                Controls.Dropdown(
                                    () => GenerationSizes,
                                    () => size.Value,
                                    selected => size.Value = selected,
                                    width: 218,
                                    compact: true,
                                    name: "Generation size"
                                )
                            )
                        ),
                        Row(
                            Labeled(
                                "Palette",
                                Controls.Dropdown(
                                    () => GenerationPalettes,
                                    () => palette.Value,
                                    selected => palette.Value = selected,
                                    width: 218,
                                    compact: true,
                                    name: "Generation palette"
                                )
                            ),
                            laps.Field
                        ),
                        Row(checkpoints.Field, ramps.Field),
                        Row(bigRamps.Field, gaps.Field),
                        Row(raised.Field, twisters.Field),
                        Row(coasters.Field, fix.Field),
                        Row(
                            scenery.Field,
                            Sx.View(
                                style: ColumnStyle,
                                children: Controls.Checkbox(
                                    () => walls.Value,
                                    () => walls.Value = !walls.Value,
                                    () => "Perimeter walls"
                                )
                            )
                        ),
                    ]
                ),
                EditorShow(
                    () => _stageGenerationError.Length != 0,
                    () => Sx.Text(
                        style: () => Sx.WrappingText(fontSize: 12, foregroundColor: new(255, 160, 160)),
                        text: Observe(() => _stageGenerationError),
                        layout: () => Sx.Styles(flexShrink: 0)
                    )
                ),
                Sx.View(
                    style: () => Sx.Styles(gap: 8, flexShrink: 0),
                    children: [
                        EditorShow(
                            () => _stageGeneration is null,
                            () => CompactButton(
                                () => "GENERATE",
                                Submit,
                                style: CompactStyle(minHeight: 30),
                                variant: ButtonVariant.Primary,
                                name: () => "Generate stage submit"
                            ),
                            () => Sx.Text(style: () => Sx.TextStyles(fontSize: 12), text: () => "Generating…")
                        ),
                        Button.Create(
                            () => "CANCEL",
                            CloseStageGeneration,
                            size: ButtonSize.Sm,
                            style: CompactStyle(minHeight: 30),
                            consumeGesture: true,
                            name: () => "Cancel stage generation"
                        ),
                    ]
                ),
            ],
            style: () => Sx.Styles(
                width: 94.Percent(),
                maxWidth: 488,
                maxHeight: 92.Percent(),
                minHeight: 0,
                gap: 10,
                padding: 18
            )
        );

        static Node Row(Node first, Node second) => Sx.View(
            style: () => Sx.Styles(alignItems: Align.Center, gap: 10, flexShrink: 0),
            children: [first, second]
        );

        static Styles ColumnStyle() => Sx.Styles(
            flexDirection: FlexDirection.Column,
            flexGrow: 1,
            flexBasis: 0,
            minWidth: 0,
            gap: 3
        );

        static Node Labeled(string label, Node control) => Sx.View(
            style: ColumnStyle,
            children: [Sx.Text(style: () => Sx.TextStyles(fontSize: 12), text: () => label), control]
        );

        static (Node Field, Func<int?> Read) Number(string label, int? initial, int min, int max)
        {
            var draft = new Signal<string>(initial?.ToString(CultureInfo.InvariantCulture) ?? "");
            var input = Field(
                () => draft.Value,
                value => draft.Value = value,
                placeholder: initial is null ? () => "Auto" : null,
                minWidth: 0,
                style: () => Sx.Styles(minHeight: 24)
            );
            input.Name = $"Generation {label}";

            return (Labeled(label, input), () =>
            {
                if (initial is null && string.IsNullOrWhiteSpace(draft.Value))
                    return null;
                if (int.TryParse(draft.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    && value >= min
                    && value <= max)
                    return value;

                throw new FormatException(
                    min == int.MinValue
                        ? "Enter an integer seed." : $"{label}: enter a number from {min} to {max}."
                );
            });
        }
    }
}
