namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// A create-race request was refused because the selected match content or roster is invalid
/// online. The game master itself is healthy.
/// </summary>
public sealed class RaceRequestRefusedException(string message) : InvalidOperationException(message);
