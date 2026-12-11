using NFMWorld.DriverInterface;

namespace NFMWorld.Library.Test;

[TestClass]
public class GamepadStateTests
{
    private static GamepadState WithButton(GamepadInput button) => new()
    {
        IsConnected = true,
        Buttons = 1u << ((int)button - 1),
    };

    [TestMethod]
    public void IsPressed_ButtonBit_RoundTrips()
    {
        foreach (var button in Enum.GetValues<GamepadInput>().Where(i => i.IsButton()))
        {
            Assert.IsTrue(WithButton(button).IsPressed(button), button.ToString());
            Assert.IsFalse(new GamepadState().IsPressed(button), button.ToString());
        }
    }

    [TestMethod]
    public void IsPressed_None_IsNeverPressed()
    {
        var state = new GamepadState { IsConnected = true, Buttons = uint.MaxValue, LeftX = 1, RightTrigger = 1 };

        Assert.IsFalse(state.IsPressed(GamepadInput.None));
    }

    [TestMethod]
    public void IsPressed_StickDirections_UseSignedDeadzone()
    {
        var state = new GamepadState
        {
            IsConnected = true,
            LeftX = -0.9f,
            LeftY = 0.9f,
            RightX = 0.9f,
            RightY = -0.9f,
        };

        Assert.IsTrue(state.IsPressed(GamepadInput.LeftStickLeft));
        Assert.IsFalse(state.IsPressed(GamepadInput.LeftStickRight));
        Assert.IsTrue(state.IsPressed(GamepadInput.LeftStickDown));
        Assert.IsFalse(state.IsPressed(GamepadInput.LeftStickUp));
        Assert.IsTrue(state.IsPressed(GamepadInput.RightStickRight));
        Assert.IsTrue(state.IsPressed(GamepadInput.RightStickUp));

        var centred = new GamepadState { LeftX = GamepadState.StickDeadzone, LeftY = -0.2f };

        Assert.IsFalse(centred.IsPressed(GamepadInput.LeftStickRight));
        Assert.IsFalse(centred.IsPressed(GamepadInput.LeftStickUp));
    }

    [TestMethod]
    public void IsPressed_Triggers_UseTriggerDeadzone()
    {
        var state = new GamepadState { LeftTrigger = 0.9f, RightTrigger = GamepadState.TriggerDeadzone };

        Assert.IsTrue(state.IsPressed(GamepadInput.LeftTrigger));
        Assert.IsFalse(state.IsPressed(GamepadInput.RightTrigger));
    }

    [TestMethod]
    public void All_ExcludesNone_AndCoversAxisDirections()
    {
        Assert.IsFalse(GamepadInputExtensions.All.Contains(GamepadInput.None));
        Assert.AreEqual(26, GamepadInputExtensions.All.Length);
        Assert.IsTrue(GamepadInputExtensions.All.Contains(GamepadInput.RightTrigger));
        Assert.IsTrue(GamepadInputExtensions.All.Contains(GamepadInput.LeftStickUp));
    }

    [TestMethod]
    public void DisplayName_EveryInputIsNamed()
    {
        foreach (var input in Enum.GetValues<GamepadInput>())
            Assert.IsFalse(string.IsNullOrWhiteSpace(input.DisplayName()), input.ToString());
    }
}
