using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.ViewModels;

namespace NFMWorld.UI.Routes;

public static class MainMenuIntroView
{
    public static Node Build(
        IImage logo,
        Func<Node, Node> menu,
        Func<Node> garage,
        Func<bool> replaysOpen,
        Func<Node> replays,
        Func<bool> myContentOpen,
        Func<Node> myContent
    )
    {
        var state = UiState.MainMenu;

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                backgroundColor: new Color(0, 0, 0) * state.BackgroundFadeOpacity.Value
            ),
            children:
            [
                Sx.Show(
                    () => !state.MenuVisible.Value,
                    () => Sx.View(
                        style: () => Sx.Styles(
                            position: Position.Absolute,
                            width: 100.Percent(),
                            height: 100.Percent(),
                            flexDirection: FlexDirection.Column,
                            justifyContent: Justify.Center,
                            alignItems: Align.Center,
                            pointerEvents: false
                        ),
                        children:
                        [
                            Sx.View(
                                style: () => Sx.Styles(
                                    width: "52%",
                                    maxWidth: 700,
                                    opacity: state.LogoOpacity.Value
                                ),
                                children: [Logo(logo)]
                            ),
                            Sx.View(
                                style: () => Sx.Styles(
                                    marginTop: 28,
                                    opacity: state.PromptOpacity.Value,
                                    paddingLeft: 26,
                                    paddingRight: 26,
                                    paddingTop: 10,
                                    paddingBottom: 10
                                ),
                                children:
                                [
                                    Sx.Text(
                                        style: () => Signs.Title(34, TextHorizontalAlignment.Center),
                                        text: () => "PRESS ANY BUTTON"
                                    )
                                ]
                            )
                        ]
                    )
                ),
                Sx.Show(
                    () => state.MenuVisible.Value,
                    () => Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            height: 100.Percent(),
                            pointerEvents: state.InputEnabled.Value
                        ),
                        children:
                        [
                            Sx.Show(
                                () => !state.GarageOpen.Value && !replaysOpen() && !myContentOpen(),
                                () => menu(Logo(logo))
                            ),
                            Sx.Show(() => state.GarageOpen.Value, () => garage()),
                            Sx.Show(replaysOpen, replays),
                            Sx.Show(myContentOpen, myContent),
                            MainMenuView.SettingsOverlay(),
                            MainMenuView.QuitOverlay()
                        ]
                    )
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        top: 0,
                        left: 0,
                        width: 100.Percent(),
                        height: 100.Percent(),
                        backgroundColor: new Color(0, 0, 0),
                        opacity: state.MenuTransitionOpacity.Value,
                        pointerEvents: false,
                        zIndex: 100
                    )
                )
            ]
        );
    }

    private static Node Logo(IImage logo) => new NFMWorld.DriverInterface.UI.Image
    {
        ImageData = logo,
        Styles = Sx.Styles(width: 100.Percent(), aspectRatio: (float)logo.Width / logo.Height, flexShrink: 0)
    };
}
