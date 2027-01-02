using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Util;

namespace NFMWorld.Accounts;

/// <summary>
/// Turns a completed run into a durable submission and, when possible, uploads it.
/// </summary>
/// <remarks>
/// The recording is copied and written before any network work, so leaving the race, an expired
/// session or a restart never loses a legitimate finish. The archive derives the stage and car
/// gameplay keys from the data embedded in the recording, so the upload is the recording alone.
/// A run without a ranked run id is only ever a local best.
/// </remarks>
public static class TimeTrialUploader
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SerialWorkQueue LocalWork = new();

    /// <param name="Finish">Digest to report as a finish that happened just now, before uploading.</param>
    private sealed record Prepared(PendingSubmission? Submission, byte[] Recording, string? Error = null, string? Finish = null);

    private static bool _recovered;

    public static void Enqueue(TimeTrialCompletion completion)
    {
        var account = GameSparker.AccountManager.ActiveAccount;
        var prepared = LocalWork.Enqueue(() =>
            {
                if (SavedTimeTrial.Load(completion.Recording) is not { } recording)
                {
                    Logging.Warning("[TT] Could not read the completed recording; it will not be submitted.");

                    return new Prepared(null, [], "That recording could not be read.");
                }

                return PrepareRecording(recording, account, saveBest: true);
            }
        );
        _ = ObserveAsync(SubmitAsync(prepared, account));
    }

    public static void Enqueue(SavedTimeTrial recording, bool saveBest)
    {
        var account = GameSparker.AccountManager.ActiveAccount;
        var prepared = LocalWork.Enqueue(() => PrepareRecording(recording, account, saveBest));
        _ = ObserveAsync(SubmitAsync(prepared, account));
    }

    private static Prepared PrepareRecording(SavedTimeTrial recording, Account? account, bool saveBest)
    {
        var plain = recording.ToBytes();
        // Sealed once: the best-run file and the queue entry have to stay the same bytes.
        var bytes = SavedTimeTrial.Protect(plain);
        if (saveBest)
            VFS.WriteAllBytesAtomic(SavedTimeTrial.GetPathName(recording.CarName, recording.StageName), bytes);
        var completion = new TimeTrialCompletion(
            recording.StageName,
            recording.CarName,
            recording.DemoData.Ticks.Count,
            recording.Version ?? 0,
            bytes
        );

        return recording.RunId is null
            ? new Prepared(null, [])
            : Prepare(completion, account, recording) with { Finish = ContentHashes.Of(plain) };
    }

    private static Prepared Prepare(TimeTrialCompletion completion, Account? account, SavedTimeTrial? replay = null)
    {
        if (!_recovered)
        {
            _recovered = true;
            TimeTrialSubmissions.Recover();
        }

        replay ??= SavedTimeTrial.Load(completion.Recording);

        if (replay is null)
        {
            Logging.Warning("[TT] Could not read the completed recording; it will not be submitted.");

            return new Prepared(null, [], "That recording could not be read.");
        }

        var submission = TimeTrialSubmissions.Record(
            completion,
            account?.Username,
            account is null ? "pending" : "preparing"
        );

        if (submission is null)
            return new Prepared(null, [], "That recording is empty.");

        return new Prepared(submission, completion.Recording);
    }

    /// <summary>Retries a durable submission from the replay browser.</summary>
    public static void Retry(PendingSubmission submission)
    {
        var account = GameSparker.AccountManager.ActiveAccount;
        var prepared = LocalWork.Enqueue(() => TimeTrialSubmissions.ReadRecording(submission) is { } recording
            ? new Prepared(submission, recording)
            : new Prepared(null, [], "The pending recording is missing or damaged."));
        _ = ObserveAsync(SubmitAsync(prepared, account));
    }

    public static void FlushPendingSaves()
    {
        try
        {
            LocalWork.WhenIdle().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logging.Warning($"[TT] Replay persistence failed: {ex.Message}");
        }
    }

    public static async Task DeleteAsync(string file)
    {
        await Gate.WaitAsync().ConfigureAwait(false);

        try
        {
            await LocalWork.Enqueue(() => TimeTrialSubmissions.DeleteRecording(file)).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Manually submits a stored recording that has no durable submission, or retries the one it
    /// has. The replay browser calls this for its UPLOAD button.
    /// </summary>
    public static Task<RequestResult> UploadAsync(string file)
    {
        var account = GameSparker.AccountManager.ActiveAccount;
        var prepared = LocalWork.Enqueue(() =>
            {
                var recording = VFS.ReadAllBytes(file);
                var replay = SavedTimeTrial.Load(recording);

                if (replay is null)
                    return new Prepared(null, [], "That recording could not be read.");
                var existing = TimeTrialSubmissions.FindRecording(TimeTrialSubmissions.List(), recording);

                if (existing is not null)
                    return new Prepared(existing, recording);
                if (replay.RunId is null)
                    return new Prepared(null, [], "This replay was not recorded on a ranked run.");

                return Prepare(
                    new TimeTrialCompletion(
                        replay.StageName,
                        replay.CarName,
                        replay.DemoData.Ticks.Count,
                        replay.Version ?? 0,
                        recording
                    ),
                    account,
                    replay
                );
            }
        );

        return SubmitAsync(prepared, account);
    }

    private static async Task<RequestResult> SubmitAsync(Task<Prepared> work, Account? account)
    {
        var prepared = await work.ConfigureAwait(false);

        if (prepared is { Finish: { } digest, Submission: { } finished }
            && account is not null
            && SavedTimeTrial.Load(prepared.Recording) is { RunId: { } runId } run)
        {
            var reported = await GameSparker.AccountManager.FinishRankedRunAsync(runId, run.TickCount, digest, account)
                .ConfigureAwait(false);

            // The Archive only takes a finish while it happens, so this run can never be ranked.
            if (!reported.Success)
                return Finish(finished, "rejected", reported.Message ?? "The archive refused this run.", false);
        }

        return prepared.Submission is { } submission
            ? await UploadAsync(submission, prepared.Recording, account).ConfigureAwait(false)
            : new RequestResult(prepared.Error, prepared.Error is null);
    }

    private static async Task ObserveAsync(Task<RequestResult> work)
    {
        try
        {
            var result = await work.ConfigureAwait(false);
            if (!result.Success)
                Logging.Warning($"[TT] {result.Message}");
        }
        catch (Exception ex)
        {
            Logging.Warning($"[TT] Could not save or submit the completed recording: {ex.Message}");
        }
    }

    private static async Task<RequestResult> UploadAsync(PendingSubmission submission, byte[] recording, Account? account)
    {
        await Gate.WaitAsync().ConfigureAwait(false);

        try
        {
            if (TimeTrialSubmissions.ReadRecording(submission) is null)
                return new RequestResult("This recording is no longer saved locally.", false);

            // Queued before ranked runs existed, or on a run that was paused.
            if (SavedTimeTrial.Load(recording) is { RunId: null })
                return Finish(submission, "rejected", "This replay was not recorded on a ranked run.", false);

            if (account is null)
            {
                return Finish(submission, "pending", "Sign in to submit this recording. It is still saved locally.", false);
            }

            // A run belongs to the account that finished it. Signing in as somebody else later
            // must not silently submit it in their name.

            if (submission.Account is { } owner
                && !string.Equals(owner, account.Username, StringComparison.OrdinalIgnoreCase))
            {
                return Finish(
                    submission,
                    "pending",
                    $"This run belongs to {owner}. Sign in to that account to submit it.",
                    false
                );
            }

            var result = await GameSparker.AccountManager.UploadTimeTrialAsync(recording, account).ConfigureAwait(false);

            return Finish(
                submission,
                result.Success ? "uploaded" : "pending",
                result.Message ?? (result.Success ? "Submitted." : "The archive refused this recording."),
                result.Success
            );
        }
        finally
        {
            Gate.Release();
        }
    }

    private static RequestResult Finish(PendingSubmission submission, string status, string message, bool success)
    {
        TimeTrialSubmissions.UpdateStatus(submission, status);
        if (success)
            Logging.Info($"[TT] {submission.StageName} / {submission.CarName}: {message}");
        else
            Logging.Warning($"[TT] {submission.StageName} / {submission.CarName}: {message}");

        return new RequestResult(message, success);
    }
}
