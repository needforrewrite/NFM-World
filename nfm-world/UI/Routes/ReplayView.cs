using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

/// <summary>One line of the list of racers, in race order.</summary>
public readonly record struct ReplayRacer(int Index, string Name, string Lap, int Damage, bool Wasted, bool Watched);

/// <summary>Playback state the replay viewer renders.</summary>
public sealed class ReplayViewState
{
    public Signal<bool> Playing { get; } = new(false);
    public Signal<int> Frame { get; } = new(0);
    public Signal<int> TotalFrames { get; } = new(0);
    public Signal<double> Speed { get; } = new(1);
    public Signal<string> TimeText { get; } = new("0:00.000");
    public Signal<string> Info { get; } = new("");
    public Signal<bool> MissingContent { get; } = new(false);

    /// <summary>Everybody in a race replay; empty for a single-car recording.</summary>
    public Signal<ReplayRacer[]> Racers { get; } = new([]);

    /// <summary>Recorded under older physics, so the playback may not match the original run.</summary>
    public Signal<bool> Outdated { get; } = new(false);
}

/// <summary>
/// The replay viewer's chrome: playback controls, scrubber and content warning. Input is the
/// viewer's (keyboard shortcuts live in the phase); this only calls back.
/// </summary>
/// <remarks>
/// Everything sits in a slim top-centre band so the recording stays visible: the viewer exists to
/// watch the car, and a bar across the bottom hides the road ahead of it.
/// </remarks>
public static class ReplayView
{
    public sealed record Actions(
        Action TogglePlay,
        Action Restart,
        Action<int> Step,
        Action<double> Seek,
        Action<double> SetSpeed,
        Action CycleCamera,
        Action Back,
        Action<int>? Watch = null
    );

    public static Node Build(ReplayViewState state, Actions actions)
        => Sx.View(
            name: () => "Replay viewer",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                right: 0,
                top: 0,
                flexDirection: FlexDirection.Column,
                alignItems: Align.Center,
                paddingTop: 12
            ),
            children:
            [
                Band(state, actions),
                Sx.Show(when: () => state.Racers.Value.Length > 0, then: () => Racers(state, actions))
            ]
        );

    private static Node Racers(ReplayViewState state, Actions actions)
        => Sx.View(
            name: () => "Replay racers",
            style: () => Sx.Styles(
                alignSelf: Align.FlexStart,
                width: 250,
                marginTop: 12,
                marginLeft: 12,
                flexDirection: FlexDirection.Column,
                gapRow: 3
            ),
            // Keyed by racer, so a row outlives the changes to its numbers.
            children: Sx.For(
                each: () => state.Racers.Value.Select(static racer => racer.Index).ToArray(),
                row: (index, _) => RacerRow(index, state, actions)
            )
        );

    private static Node RacerRow(int index, ReplayViewState state, Actions actions)
    {
        ReplayRacer Racer() => state.Racers.Value.FirstOrDefault(racer => racer.Index == index);
        Color Text() => Racer().Watched ? SignPalette.Ink : Racer().Wasted ? Theme.TextFaint : Theme.MenuTextBlue;

        return Sx.Pressable(
            onPress: () => actions.Watch?.Invoke(index),
            name: () => "Replay racer " + index,
            style: control => SignUi.RowBoard(Racer().Watched, control.Hovered).Over(
                Sx.Styles(flexShrink: 0, alignItems: Align.Center, gapColumn: 8, padding: (4, 10))
            ),
            content: _ => new Node[]
            {
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: Text()),
                    text: () => $"{Array.FindIndex(state.Racers.Value, racer => racer.Index == index) + 1}"
                ),
                Sx.Text(
                    layout: () => Sx.Styles(flexGrow: 1, flexShrink: 1, minWidth: 0),
                    style: () => Sx.TextStyles(fontSize: 13, fontStyle: FontStyle.Bold, foregroundColor: Text()),
                    text: () => Racer().Name ?? ""
                ),
                Sx.Text(
                    layout: () => Sx.Styles(flexShrink: 0),
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Text()),
                    text: () => Racer().Wasted ? "WASTED" : $"{Racer().Lap}  {Racer().Damage}% DMG"
                )
            }
        );
    }

    private static Node Band(ReplayViewState state, Actions actions)
        => Sx.View(
            name: () => "Replay viewer band",
            style: () => Sx.Styles(
                width: 760,
                maxWidth: 96.Percent(),
                flexDirection: FlexDirection.Column,
                gapRow: 6,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 12,
                paddingRight: 12,
                border: 2,
                cutTopRight: 12,
                borderColor: Theme.MenuBorder,
                backgroundColor: SignPalette.Panel with { A = 235 }
            ),
            children:
            [
                Sx.Show(
                    when: () => state.MissingContent.Value,
                    then: () => Sx.Text(
                        layout: () => Sx.Styles(maxWidth: 720),
                        style: () => Sx.WrappingText(fontSize: 12, foregroundColor: Theme.Warning),
                        text: () => state.Info.Value
                    )
                ),
                Sx.Show(
                    when: () => state.Outdated.Value && !state.MissingContent.Value,
                    then: () => Sx.Text(
                        layout: () => Sx.Styles(maxWidth: 720),
                        style: () => Sx.WrappingText(fontSize: 12, foregroundColor: Theme.Warning),
                        text: () => "Outdated replay: recorded before a physics update, so it may not play back correctly."
                    )
                ),
                ControlRow(state, actions),
                Scrubber(state, actions),
                Hint(state)
            ]
        );

    private static Node ControlRow(ReplayViewState state, Actions actions)
        => Sx.View(
            name: () => "Replay viewer controls",
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                flexShrink: 0,
                gapColumn: 6
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 16, fontStyle: FontStyle.Bold),
                    text: () => state.TimeText.Value
                ),
                Sx.View(style: () => Sx.Styles(width: 10, flexShrink: 0)),
                Button.Create(
                    label: () => state.Playing.Value ? "PAUSE" : "PLAY",
                    onPress: actions.TogglePlay,
                    size: ButtonSize.Sm,
                    name: () => "Replay play"
                ),
                Button.Create(label: () => "RESTART", onPress: actions.Restart, size: ButtonSize.Sm),
                Button.Create(label: () => "−1", onPress: () => actions.Step(-1), size: ButtonSize.Sm),
                Button.Create(label: () => "+1", onPress: () => actions.Step(1), size: ButtonSize.Sm),
                Button.Create(label: () => "CAM", onPress: actions.CycleCamera, size: ButtonSize.Sm),
                Button.Create(
                    label: () => $"{state.Speed.Value:0.##}x",
                    onPress: () => actions.SetSpeed(NextSpeed(state.Speed.Value)),
                    size: ButtonSize.Sm
                ),
                Button.Create(
                    label: () => "BACK",
                    onPress: actions.Back,
                    variant: ButtonVariant.Ghost,
                    size: ButtonSize.Sm,
                    name: () => "Replay back"
                )
            ]
        );

    private static Node Scrubber(ReplayViewState state, Actions actions)
        => Sx.View(
            name: () => "Replay viewer scrubber",
            style: () => Sx.Styles(
                width: 720,
                maxWidth: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center
            ),
            children:
            [
                Controls.Slider(
                    () => (double)state.Frame.Value,
                    value => actions.Seek(value),
                    0,
                    Math.Max(1, state.TotalFrames.Value - 1),
                    1
                )
            ]
        );

    private static Node Hint(ReplayViewState state)
        => Sx.Text(
            layout: () => Sx.Styles(maxWidth: 720),
            style: () => Sx.WrappingText(fontSize: 10, foregroundColor: Theme.TextFaint),
            text: () => $"Frame {state.Frame.Value + 1} / {state.TotalFrames.Value}   ·   "
                        + "Space play/pause · ←/→ scrub · ,/. frame · 1-4 speed · C camera"
                        + (state.Racers.Value.Length > 1 ? " · ↑/↓ racer" : "")
        );

    private static double NextSpeed(double current)
        => current switch
        {
            < 0.5 => 0.5,
            < 1 => 1,
            < 2 => 2,
            < 4 => 4,
            _ => 0.25
        };
}
