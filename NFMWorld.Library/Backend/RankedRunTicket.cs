using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Backend;

/// <summary>
/// A ranked run the host asked the Archive for. The answer arrives on another thread, so a gamemode
/// polls <see cref="IsCompleted"/> from its tick.
/// </summary>
[PluginVisible]
public sealed class RankedRunTicket
{
    private volatile bool _completed;

    [PluginVisible] public bool IsCompleted => _completed;

    /// <summary>Null when the run cannot be ranked; <see cref="Error"/> then says why.</summary>
    [PluginVisible]
    public string? RunId { get; private set; }

    [PluginVisible] public int Seed { get; private set; }

    [PluginVisible] public string? Error { get; private set; }

    public void Complete(string runId, int seed)
    {
        RunId = runId;
        Seed = seed;
        _completed = true;
    }

    public void Fail(string error)
    {
        Error = error;
        _completed = true;
    }

    public static RankedRunTicket Failed(string error)
    {
        var ticket = new RankedRunTicket();
        ticket.Fail(error);

        return ticket;
    }
}
