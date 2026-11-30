namespace NFMWorld.Updates;

internal sealed class InstallProgress : IDisposable
{
    internal sealed record WindowInfo(string Target, string? LibraryPath);

    internal sealed record Frame(string Detail, int? Percentage);

    internal sealed record Error(string Message, string? LogPath);

    private readonly TaskCompletionSource<WindowInfo> _window = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DirectoryInfo? _runtime;
    private Frame _frame = new("Waiting for NFM World to close...", null);
    private Error? _error;

    internal Task<WindowInfo> Window => _window.Task;
    internal Frame Current => Volatile.Read(ref _frame);
    internal Error? Failure => Volatile.Read(ref _error);

    internal void Begin(string root, InstallManifest installed, string target)
    {
        var relative = installed.Rid switch
        {
            "win-x64" => "libs/x64/SDL3.dll",
            "linux-x64" => "libs/lib64/libSDL3.so.0",
            "osx-x64" or "osx-arm64" => "libs/osx/libSDL3.0.dylib",
            _ => throw new PlatformNotSupportedException()
        };

        string? library = null;

        try
        {
            if (!installed.Files.TryGetValue(relative, out var expected))

                throw new InvalidDataException("The SDL library is missing from the installation manifest.");

            _runtime = InstallLayout.CreateTempOutside(root, "nfmw-update-ui-");
            var path = Path.Combine(_runtime.FullName, Path.GetFileName(relative));
            File.Copy(InstallLayout.CheckedPath(root, relative), path);

            if (InstallLayout.Hash(path) != expected)

                throw new InvalidDataException("The installed SDL library failed verification.");

            library = path;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Updater window: {ex.Message}");
        }

        _window.SetResult(new(target, library));
    }

    internal void Report(string detail, int? percentage)
    {
        var current = Current;
        if (current.Detail != detail || current.Percentage != percentage)
            Volatile.Write(ref _frame, new(detail, percentage));
    }

    internal void ReportFiles(InstallStage stage, int completed, int total)
    {
        switch (stage)
        {
            case InstallStage.PreparingFiles:
                Report("Backing up and preparing files...", Percentage(0, 60));

                break;
            case InstallStage.InstallingFiles:
                Report("Installing update files...", Percentage(60, 95));

                break;
            case InstallStage.RestoringFiles:
                Report("Restoring the previous version...", total > 0 ? Percentage(0, 100) : null);

                break;
        }

        int Percentage(int start, int end) => start + (end - start) * completed / total;
    }

    internal void Fail(string message, string? logPath)
    {
        if (Failure is { } previous)
        {
            if (previous.Message != message)
                message = $"{previous.Message}\n\n{message}";
            logPath ??= previous.LogPath;
        }

        Volatile.Write(ref _error, new(message, logPath));
    }

    public void Dispose()
    {
        try
        {
            _runtime?.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Updater window cleanup: {ex.Message}");
        }
    }
}
