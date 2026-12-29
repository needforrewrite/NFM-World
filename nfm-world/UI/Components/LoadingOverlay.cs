using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

internal static class LoadingOverlay
{
    public static Node Build(Func<bool>? suppressed = null) => Sx.Show(
        () => LoadingWork.Status.Value.Length > 0 && suppressed?.Invoke() != true,
        () => Sx.View(
            style: () => UiTheme.Current.Notice.Over(
                Sx.Styles(
                    position: Position.Absolute,
                    right: 20,
                    bottom: 20,
                    maxWidth: 85.Percent(),
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 10,
                    paddingLeft: 12,
                    paddingRight: 16,
                    paddingTop: 8,
                    paddingBottom: 8,
                    pointerEvents: false,
                    zIndex: 1000
                )
            ),
            children:
            [
                new LoadingSpinner { Styles = Sx.Styles(width: 28, height: 28, flexShrink: 0) },
                Sx.Text(
                    style: () => Sx.WrappingText(fontSize: 13, foregroundColor: UiTheme.Current.Accent),
                    text: () => LoadingWork.Status.Value
                )
            ]
        )
    );
}
