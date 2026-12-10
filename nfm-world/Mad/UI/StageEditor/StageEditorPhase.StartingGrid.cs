using System.Globalization;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Multiplayer;
using SignalsDotnet;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static readonly string[] StartingGridSizes = Enumerable.Range(1, MatchGameplayInfo.MaxPlayers)
        .Select(count => count.ToString(CultureInfo.InvariantCulture)).ToArray();

    private static readonly (StartAxis Axis, string Label)[] StartingGridColumns =
    [
        (StartAxis.X, "X"), (StartAxis.Y, "Y"), (StartAxis.Z, "Z"),
        (StartAxis.Yaw, "Yaw"), (StartAxis.Pitch, "Pitch"), (StartAxis.Roll, "Roll")
    ];

    private object?[] StartingGridSections(StageEditorTab tab)
    {
        var copyFrom = new Signal<int>(GetStartingGridSize(tab));

        return
        [
            PropertySection(
                "STARTING GRID",
                200,
                PropertyRow(
                    "Cars in race",
                    Controls.Dropdown(
                        () => StartingGridSizes,
                        () => GetStartingGridSize(tab) - 1,
                        index =>
                        {
                            CancelStartingGridDrag();
                            tab.StartingGridSize.Value = index + 1;
                            if (tab.SelectedStartSlot.Value > index)
                                tab.SelectedStartSlot.Value = -1;
                        },
                        width: 90,
                        compact: true,
                        name: "Starting grid race size",
                        compactOptions: true
                    ),
                    76
                ),
                PropertyRow(
                    "Copy from",
                    Controls.Dropdown(
                        () => StartingGridSizes,
                        () => copyFrom.Value - 1,
                        index => copyFrom.Value = index + 1,
                        width: 90,
                        compact: true,
                        name: "Starting grid copy source",
                        compactOptions: true
                    ),
                    76
                ),
                Sx.Show(
                    () => GetStartingGridSize(tab) != copyFrom.Value,
                    () => EditorControls.ActionButton(
                        "COPY POSITIONS",
                        () =>
                        {
                            CancelStartingGridDrag();
                            CopyStartingGrid(tab, copyFrom.Value, GetStartingGridSize(tab));
                        }
                    )
                ),
                PropertyCheckbox(
                    "Move whole grid",
                    () => tab.MoveWholeStartingGrid,
                    () =>
                    {
                        CancelStartingGridDrag();
                        tab.MoveWholeStartingGrid = !tab.MoveWholeStartingGrid;
                        Touch();
                    }
                ),
                EditorControls.ActionButton("FRAME GRID", () => FrameStartingGrid(tab)),
                Sx.Text(
                    style: () => Sx.WrappingText(fontSize: 10),
                    text: () => "Each race size has its own layout. Copying keeps any extra slots in place."
                ),
                Sx.Text(
                    style: () => Sx.WrappingText(fontSize: 10),
                    text: () => "Drag a car or use the gizmo in the viewport."
                )
            ),
            Sx.For(
                each: () => new[] { (Count: GetStartingGridSize(tab), Revision: tab.StartingGridRevision.Value) },
                row: (grid, _) => StartingGridTable(tab, grid.Count)
            )
        ];
    }

    private static int GetStartingGridSize(StageEditorTab tab)
    {
        var count = tab.StartingGridSize.Value;

        if (count > 0)
            return count;

        return tab.Starts.Select(start => start.PlayerCount)
            .Where(size => size is > 0 and <= MatchGameplayInfo.MaxPlayers)
            .DefaultIfEmpty(MatchGameplayInfo.MaxPlayers).Max();
    }

    private Node StartingGridTable(StageEditorTab tab, int count)
    {
        const float fieldWidth = 68;
        const float labelWidth = 40;
        const float gap = 6;
        var heading = Sx.View(
            style: () => Sx.Styles(alignItems: Align.Center, gapColumn: gap, flexShrink: 0),
            children: [
                StartingGridHeading("Car", labelWidth),
                ..StartingGridColumns.Select(column => StartingGridHeading(column.Label, fieldWidth))
            ]
        );

        return PropertySection(
            "POSITIONS",
            labelWidth + (fieldWidth + gap) * StartingGridColumns.Length,
            heading,
            Sx.For(
                each: () => Enumerable.Range(0, count).ToArray(),
                row: (index, _) =>
                {
                    var start = BackendStage.ResolveStartTransform(tab.Starts, index, count);

                    return Sx.View(
                        style: () => Sx.Styles(alignItems: Align.Center, gapColumn: gap, flexShrink: 0),
                        children:
                        [
                            EditorControls.CompactButton(
                                () => (index + 1).ToString(CultureInfo.InvariantCulture),
                                () =>
                                {
                                    CancelStartingGridDrag();
                                    tab.MoveWholeStartingGrid = false;
                                    tab.SelectedStartSlot.Value = index;
                                    Touch();
                                },
                                active: Observe(() => tab.SelectedStartSlot.Value == index && !tab.MoveWholeStartingGrid),
                                style: () => Sx.Styles(width: labelWidth, height: 20, flexShrink: 0),
                                name: () => $"Select starting grid car {index + 1}"
                            ),
                            ..StartingGridColumns.Select(column => PropertyNumberField(
                                    () => StartingGridValue(start, column.Axis),
                                    value => SetStartingGridValue(tab, count, index, column.Axis, value),
                                    fieldWidth
                                )
                            )
                        ]
                    );
                }
            )
        );
    }

    private static Node StartingGridHeading(string label, float width) => Sx.Text(
        style: () => Sx.TextStyles(fontSize: 10),
        layout: () => Sx.Styles(width: width, flexShrink: 0),
        text: () => label
    );

    private void SetStartingGridValue(StageEditorTab tab, int count, int index, StartAxis axis, float value)
    {
        var grid = ReadStartingGrid(tab, count);
        var values = ReadStartingGridAxis(grid, axis);

        if ((uint)index >= (uint)values.Length || values[index] == value)
            return;

        PushUndoSnapshot(startingGrid: true);
        values[index] = value;

        // Write every axis, not just the edited one: the values shown may have come from a
        // fallback layout, and an exact layout with one axis missing would drop the other five.
        foreach (var (columnAxis, _) in StartingGridColumns)
            SetStartingGridAxis(tab, count, columnAxis, columnAxis == axis
                ? values
                : ReadStartingGridAxis(grid, columnAxis));

        tab.HasUnsavedChanges = true;
        Touch();
    }

    private void CopyStartingGrid(StageEditorTab tab, int sourceCount, int targetCount)
    {
        var source = ReadStartingGrid(tab, sourceCount);
        var target = ReadStartingGrid(tab, targetCount);
        var copied = (StartTransform[])target.Clone();
        Array.Copy(source, copied, Math.Min(source.Length, copied.Length));

        ApplyStartingGrid(tab, target, copied);
    }

    private void ApplyStartingGrid(StageEditorTab tab, StartTransform[] before, StartTransform[] after)
    {
        var changed = false;

        foreach (var (axis, _) in StartingGridColumns)
        {
            if (ReadStartingGridAxis(after, axis).AsSpan().SequenceEqual(ReadStartingGridAxis(before, axis)))
                continue;

            changed = true;

            break;
        }

        if (!changed)
            return;

        PushUndoSnapshot(startingGrid: true);

        // Materialize every axis so the exact layout keeps the values that were on screen,
        // including any inherited from a larger fallback layout.
        foreach (var (axis, _) in StartingGridColumns)
            SetStartingGridAxis(tab, after.Length, axis, ReadStartingGridAxis(after, axis));

        tab.HasUnsavedChanges = true;
        tab.StartingGridRevision.Value++;
        Touch();
    }

    private static StartTransform[] ReadStartingGrid(StageEditorTab tab, int count)
        => Enumerable.Range(0, count).Select(index => BackendStage.ResolveStartTransform(tab.Starts, index, count)).ToArray();

    private static float[] ReadStartingGridAxis(StartTransform[] grid, StartAxis axis)
        => grid.Select(start => StartingGridValue(start, axis)).ToArray();

    private static float StartingGridValue(StartTransform start, StartAxis axis) => axis switch
    {
        StartAxis.X => (float)start.Position.X,
        StartAxis.Y => (float)start.Position.Y,
        StartAxis.Z => (float)start.Position.Z,
        StartAxis.Yaw => (float)start.Rotation.Yaw.Degrees,
        StartAxis.Pitch => (float)start.Rotation.Pitch.Degrees,
        StartAxis.Roll => (float)start.Rotation.Roll.Degrees,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, null)
    };

    private static void SetStartingGridAxis(StageEditorTab tab, int count, StartAxis axis, float[] values)
    {
        tab.Starts.RemoveAll(start => start.PlayerCount == count && start.Axis == axis);
        tab.Starts.Add(new StageStart(axis, count, values));
    }
}
