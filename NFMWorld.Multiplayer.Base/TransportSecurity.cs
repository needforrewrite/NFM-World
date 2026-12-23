using NFMWorldLibrary.Anticheat;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>What a client connection demands of its server.</summary>
/// <param name="RequireSecured">
/// Refuse a server that never asks for proof. Set where the server is known to be official, so
/// nothing in between can talk the client into an unprotected connection.
/// </param>
/// <param name="JoinToken">The race token the traffic key is derived from.</param>
/// <param name="Guard">Defaults to this process's guard module.</param>
public sealed record TransportSecurity(bool RequireSecured = false, Guid? JoinToken = null, IAnticheat? Guard = null);
