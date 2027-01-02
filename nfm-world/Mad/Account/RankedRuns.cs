using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Accounts;

/// <summary>Gets each time-trial attempt its own run and seed from the Archive.</summary>
public static class RankedRuns
{
    private static (StageLoader Stage, Rad3d Car, Task<(string Stage, string Car)> Keys)? _keys;

    public static RankedRunTicket Request(StageLoader stage, Rad3d car)
    {
        if (GameSparker.AccountManager.ActiveAccount is null)
            return RankedRunTicket.Failed("sign in to rank your times");

        // Hashing a stage takes a moment, and every restart asks for the same pair.
        if (_keys is not { } known
            || !ReferenceEquals(known.Stage, stage)
            || !ReferenceEquals(known.Car, car)
            || known.Keys.IsFaulted
            || known.Keys.IsCanceled)
            _keys = known = (stage, car, Task.Run(() => (GameplayIdentity.Stage(stage), GameplayIdentity.Model(car))));

        var ticket = new RankedRunTicket();
        _ = CompleteAsync(ticket, known.Keys);

        return ticket;
    }

    private static async Task CompleteAsync(RankedRunTicket ticket, Task<(string Stage, string Car)> keys)
    {
        try
        {
            var (stageKey, carKey) = await keys.ConfigureAwait(false);
            var (run, error) = await GameSparker.AccountManager.StartRankedRunAsync(stageKey, carKey).ConfigureAwait(false);

            if (run is not null)
                ticket.Complete(run.RunId, run.Seed);
            else
                ticket.Fail(error ?? "the Archive refused it");
        }
        catch (Exception ex)
        {
            Logging.Warning($"[TT] Could not start a ranked run: {ex.Message}");
            ticket.Fail("the Archive could not be reached");
        }
    }
}
