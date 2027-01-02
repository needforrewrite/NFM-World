using System.Security.Cryptography;
using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Radpack;
using TightPack;

namespace NFMWorld.Gameplay;

/// <summary>
/// Lists local recordings and published replays, and opens one in the viewer.
/// </summary>
/// <remarks>
/// A malformed file is skipped with a count rather than failing the browser, and the list is
/// bounded so a directory full of recordings cannot stall the menu. The remote list is paged by
/// the archive's own cursor; nothing here keeps a full index.
/// </remarks>
internal sealed class ReplayBrowserController : IDisposable
{
    private const int MaxListed = 200;
    private const int RemotePageSize = 40;
    private const string RemotePrefix = "archive:";

    private readonly ReplayBrowserState _state = new();
    private readonly Lazy<ArchiveReplayClient> _client =
        new(() => new ArchiveReplayClient(ArchiveEndpoint.Url));

    private CancellationTokenSource? _onlineCancellation;
    private int _onlineGeneration;
    private int? _nextCursor;
    private string _query = "";
    private IReadOnlyList<ReplayBrowserEntry> _localEntries = [];
    private bool _disposed;
    private readonly Action _back;
    private Node? _view;

    public ReplayBrowserController(Action back)
    {
        _back = back;
        _ = RefreshLocalAsync(_onlineGeneration);
    }

    public Node BuildUi() => _view = ReplayBrowserView.Build(
        _state,
        new ReplayBrowserView.Actions(
            Open: Open,
            Upload: Upload,
            UploadAll: UploadAll,
            SourceSelected: SelectSource,
            Search: Search,
            LoadMore: () => _ = BrowseAsync(_query, append: true),
            Back: NavigateBack,
            Delete: id => _ = DeleteAsync(id)
        ),
        canNavigate: () => GameSparker.devConsole?.IsOpen() != true
    );

    public void KeyPressed(Key key)
    {
        if (key == Key.Escape)
            NavigateBack();
        else if (_view is ReplayBrowserView.InputView input)
            input.HandleKey(key);
    }

    public void NavigateBack()
    {
        if (_state.DeleteCandidate.Value is not null)
            _state.DeleteCandidate.Value = null;
        else
            _back();
    }

    private void SelectSource(bool online)
    {
        if (_state.Online.Value == online)
            return;

        _onlineCancellation?.Cancel();
        _onlineGeneration++;
        _state.Online.Value = online;
        _state.SelectedId.Value = null;
        _state.DeleteCandidate.Value = null;
        _state.Status.Value = "";
        _state.Busy.Value = false;
        _state.HasMore.Value = false;
        _nextCursor = null;

        if (online)
        {
            _state.Entries.Value = [];
            _ = BrowseAsync(_query, append: false);

            return;
        }

        _ = RefreshLocalAsync(_onlineGeneration);
    }

    /// <summary>Local rows are filtered as you type; only the archive needs to be asked.</summary>
    private void Search(string query)
    {
        _query = query.Trim();

        if (_state.Online.Value)
        {
            _ = BrowseAsync(_query, append: false);

            return;
        }

        ApplyLocalFilter();
    }

    private async Task BrowseAsync(string? query, bool append)
    {
        using var loading = LoadingWork.Begin("Loading replay list...");
        var previous = _onlineCancellation;
        previous?.Cancel();
        previous?.Dispose();

        var cancellation = _onlineCancellation = new CancellationTokenSource();
        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;
        _state.Status.Value = "Searching the archive...";

        try
        {
            var page = await _client.Value.BrowseAsync(query, RemotePageSize, append ? _nextCursor : null, cancellation.Token);
            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            var rows = page.Items.Select(ToRemoteEntry).ToArray();
            if (append && _state.Entries.Value is { Count: > 0 } existing)
                _state.Entries.Value = [.. existing, .. rows];
            else
                _state.Entries.Value = rows;

            _nextCursor = page.NextCursor;
            _state.HasMore.Value = page.NextCursor is not null;
            _state.Status.Value = _state.Entries.Value.Count == 0
                ? "No public replays matched."
                : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            if (!append)
                _state.Entries.Value = [];
            _state.Status.Value = $"Could not reach the archive: {ex.Message}";
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    private static ReplayBrowserEntry ToRemoteEntry(RemoteReplay replay)
        => new(
            Id: $"{RemotePrefix}{replay.Id}",
            Stage: replay.StageName,
            Car: replay.CarName,
            Time: FormatTime(replay.TotalTicks),
            Detail: $"{replay.Username}  ·  replay #{replay.Id}",
            Compatible: SavedTimeTrial.IsPlayable(replay.ReplayVersion),
            Uploadable: false,
            SavedAt: replay.CreatedAt,
            Deletable: false,
            Outdated: SavedTimeTrial.IsOutdated(replay.ReplayVersion)
        );

    private async Task<bool> RefreshLocalAsync(int generation)
    {
        using var loading = LoadingWork.Begin("Reading recordings...");
        _state.Busy.Value = true;
        _state.Status.Value = "Reading recordings...";

        try
        {
            // The race just left may still be on its way to the disk.
            await RaceReplayStore.WhenIdle();
            var result = await Task.Run(ReadLocal);
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return false;
            _localEntries = result.Entries;
            ApplyLocalFilter();
            _state.HasMore.Value = false;
            _state.Status.Value = result.Malformed == 0 ? ""
                : $"{result.Malformed} recording(s) could not be read and were skipped.";

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TightPackSerializationException)
        {
            await LoadingWork.NextFrame;
            if (!_disposed && generation == _onlineGeneration)
                _state.Status.Value = $"Could not read the recordings: {ex.Message}";

            return false;
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (!_disposed && generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    private static (IReadOnlyList<ReplayBrowserEntry> Entries, int Malformed) ReadLocal()
    {
        var pending = TimeTrialSubmissions.List();
        var (races, malformed) = RaceReplayStore.List(MaxListed);
        var entries = races.Select(ToRaceEntry).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var writable = VFS.EnumerateWriteFiles("data/tts", "*.timetrial", SearchOption.AllDirectories)
            .ToHashSet(StringComparer.Ordinal);

        if (VFS.DirectoryExists("data/tts"))
        {
            foreach (var file in VFS.EnumerateFiles("data/tts", "*.timetrial", SearchOption.AllDirectories)
                .OrderBy(file => (writable.Contains(file) ? 0 : 2)
                                 + (file.StartsWith(
                                     TimeTrialSubmissions.PendingDirectory + "/",
                                     StringComparison
                                         .Ordinal
                                 ) ? 1 : 0)
                )
                .Take(MaxListed))
            {
                SavedTimeTrial? replay;
                byte[] recording;

                try
                {
                    recording = VFS.ReadAllBytes(file);

                    if (!seen.Add(Convert.ToHexStringLower(SHA256.HashData(recording))))
                        continue;
                    replay = SavedTimeTrial.Load(recording);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or TightPackSerializationException)
                {
                    Logging.Warning($"[Replay] Skipping unreadable recording {file}: {ex.Message}");
                    malformed++;

                    continue;
                }

                if (replay is null && SavedTimeTrial.IsSealed(recording))
                {
                    entries.Add(
                        new ReplayBrowserEntry(
                            Id: file,
                            Stage: Path.GetFileNameWithoutExtension(file).Replace("++", "/"),
                            Car: "",
                            Time: "",
                            Detail: SavedTimeTrial.SealedError,
                            Compatible: false,
                            Uploadable: false,
                            SavedAt: VFS.GetLastWriteTimeUtc(file),
                            Deletable: writable.Contains(file)
                        )
                    );

                    continue;
                }

                if (replay is null)
                {
                    malformed++;

                    continue;
                }

                var submission = TimeTrialSubmissions.FindRecording(pending, recording);
                var status = submission?.Status switch
                {
                    "uploaded" => "Uploaded",
                    "pending" or "preparing" => "Upload pending",
                    "publish-required" => "Publish required",
                    "rejected" => "Upload refused",
                    _ => "Local only"
                };

                var version = replay.Version ?? 0;
                entries.Add(
                    new ReplayBrowserEntry(
                        Id: file,
                        Stage: replay.StageName,
                        Car: replay.CarName,
                        Time: FormatTime(replay.DemoData.Ticks.Count),
                        Detail: status,
                        Compatible: SavedTimeTrial.IsPlayable(version),
                        // The archive only ranks what was driven on one of its runs.
                        Uploadable: replay.RunId is not null && submission is not { Status: "uploaded" or "rejected" },
                        SavedAt: VFS.GetLastWriteTimeUtc(file)
                        ?? (submission is { RecordedAt: var date } && date != default ? date : null),
                        Deletable: writable.Contains(file),
                        Outdated: SavedTimeTrial.IsOutdated(version)
                    )
                );
            }
        }

        return (entries, malformed);
    }

    private static ReplayBrowserEntry ToRaceEntry(RaceReplayStore.Entry race)
    {
        var header = race.Header;
        var locked = race.Sealed && !AnticheatRuntime.Client.Available;

        return new ReplayBrowserEntry(
            Id: race.Path,
            Stage: header.StageTitle,
            Car: string.Join(", ", header.Racers),
            Time: FormatTime(header.Ticks),
            Detail: locked ? SavedTimeTrial.SealedError : "Online race",
            Compatible: !locked && RaceReplay.IsPlayable(header.Version),
            Uploadable: false,
            SavedAt: DateTimeOffset.FromUnixTimeMilliseconds(header.RecordedAtUnixMs)
        );
    }

    private void ApplyLocalFilter()
    {
        if (_query.Length == 0)
        {
            _state.Entries.Value = _localEntries;

            return;
        }

        _state.Entries.Value = _localEntries
            .Where(entry => entry.Stage.Contains(_query, StringComparison.OrdinalIgnoreCase)
                            || entry.Car.Contains(_query, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
    }

    private static string FormatTime(int ticks)
    {
        var seconds = ticks / 63.0;
        var minutes = (int)(seconds / 60);

        return $"{minutes}:{seconds - minutes * 60:00.000}";
    }

    private void Open(string id)
    {
        if (_state.Busy.Value)
            return;

        if (id.StartsWith(RemotePrefix, StringComparison.Ordinal))
        {
            if (int.TryParse(id.AsSpan(RemotePrefix.Length), out var remoteId))
                _ = OpenRemoteAsync(remoteId);

            return;
        }

        _ = OpenLocalAsync(id);
    }

    private async Task OpenLocalAsync(string id)
    {
        using var loading = LoadingWork.Begin("Loading replay...");
        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;

        try
        {
            if (RaceReplayStore.IsRaceReplay(id))
            {
                var race = await Task.Run(() => RaceReplayStore.Load(id));
                await LoadingWork.NextFrame;
                if (!_disposed && generation == _onlineGeneration)
                    GameSparker.PushPhase(new RaceReplayViewerPhase(race));

                return;
            }

            var replay = await Task.Run(() => SavedTimeTrial.Load(id));
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return;

            if (replay is null)
            {
                _state.Status.Value = "That recording could not be read.";

                return;
            }

            if (!SavedTimeTrial.IsPlayable(replay.Version ?? 0))
            {
                _state.Status.Value =
                    $"That recording is version {replay.Version ?? 0}; this build plays {SavedTimeTrial.OLDEST_PLAYABLE_VERSION}–{SavedTimeTrial.CURRENT_VERSION}.";

                return;
            }

            await SkinPrefetch.PrepareAsync([replay.Cosmetics]);
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return;

            GameSparker.PushPhase(new ReplayViewerPhase(replay));
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (!_disposed && generation == _onlineGeneration)
                _state.Status.Value = "Could not load the replay: " + ex.Message;
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (!_disposed && generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    /// <summary>
    /// Downloads a published replay before pushing the viewer, so an unreachable archive is a
    /// message in this list rather than a viewer that has nothing to play.
    /// </summary>
    private async Task OpenRemoteAsync(int id)
    {
        using var loading = LoadingWork.Begin("Downloading replay...");
        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;
        _state.Status.Value = $"Downloading replay #{id}...";

        try
        {
            var bytes = await _client.Value.DownloadAsync(id, RadpackLimits.MaxTimeTrialBytes, CancellationToken.None);
            var replay = await Task.Run(() => SavedTimeTrial.Load(bytes));
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return;

            if (replay is null)
            {
                _state.Status.Value = "That replay could not be read.";

                return;
            }

            if (!SavedTimeTrial.IsPlayable(replay.Version ?? 0))
            {
                _state.Status.Value =
                    $"Replay #{id} is version {replay.Version ?? 0}; this build plays {SavedTimeTrial.OLDEST_PLAYABLE_VERSION}–{SavedTimeTrial.CURRENT_VERSION}.";

                return;
            }

            await SkinPrefetch.PrepareAsync([replay.Cosmetics]);
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return;

            _state.Status.Value = "";
            GameSparker.PushPhase(new ReplayViewerPhase(replay));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException
            or TightPackSerializationException)
        {
            await LoadingWork.NextFrame;

            if (_disposed || generation != _onlineGeneration)
                return;
            _state.Status.Value = $"Could not download replay #{id}: {ex.Message}";
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (!_disposed && generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    private void Upload(string id)
        => _ = UploadRecordingsAsync(_state.Entries.Value.Where(entry => entry.Id == id && entry.Uploadable).ToArray());

    private async Task DeleteAsync(string id)
    {
        if (_state.Online.Value || _state.Busy.Value || !_localEntries.Any(entry => entry.Id == id && entry.Deletable))
            return;

        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;

        try
        {
            if (RaceReplayStore.IsRaceReplay(id))
                await RaceReplayStore.Delete(id);
            else
                await TimeTrialUploader.DeleteAsync(id);

            if (_disposed || generation != _onlineGeneration)
                return;
            _state.SelectedId.Value = null;

            if (!await RefreshLocalAsync(generation))
                return;
            _state.Status.Value = "Replay deleted from this device.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_disposed && generation == _onlineGeneration)
                _state.Status.Value = $"Could not delete the replay: {ex.Message}";
        }
        finally
        {
            if (!_disposed && generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    private void UploadAll()
        => _ = UploadRecordingsAsync(_state.Entries.Value.Where(entry => entry.Uploadable).ToArray());

    private async Task UploadRecordingsAsync(IReadOnlyList<ReplayBrowserEntry> uploadable)
    {
        if (_state.Online.Value || _state.Busy.Value)
            return;

        if (uploadable.Count == 0)
        {
            _state.Status.Value = "Every recording has already been submitted.";

            return;
        }

        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;
        _state.Status.Value = $"Submitting {uploadable.Count} recording(s)...";

        try
        {
            var results = new List<RequestResult>();
            foreach (var entry in uploadable)
                results.Add(await TimeTrialUploader.UploadAsync(entry.Id));

            if (_disposed || generation != _onlineGeneration)
                return;

            if (!await RefreshLocalAsync(generation))
                return;
            var submitted = results.Count(result => result.Success);
            var failure = results.FirstOrDefault(result => !result.Success);
            _state.Status.Value = results.Count == 1
                ? results[0].Message ?? "The archive returned no upload status."
                : $"Submitted {submitted}/{results.Count} recordings. {failure?.Message}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or TaskCanceledException
            or TightPackSerializationException)
        {
            if (!_disposed && generation == _onlineGeneration)
                _state.Status.Value = $"Could not submit the recording: {ex.Message}";
        }
        finally
        {
            if (!_disposed && generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _onlineGeneration++;

        // A connect still in flight would otherwise outlive the phase and write into a disposed
        // state object's signals.
        _onlineCancellation?.Cancel();
        _onlineCancellation?.Dispose();
        _onlineCancellation = null;

        if (_client.IsValueCreated)
            _client.Value.Dispose();
    }
}
