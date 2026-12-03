using System.Text;
using NFMWorldLibrary;

namespace NFMWorld.Server.SharedMemory;

/// <summary>Resource ceilings for one race worker.</summary>
/// <param name="MemoryMb">Hard memory limit in MiB.</param>
/// <param name="CpuPercent">Share of one core.</param>
/// <param name="Pids">Most processes and threads.</param>
public sealed record WorkerResourceLimits(int MemoryMb, int CpuPercent, int Pids)
{
    public static WorkerResourceLimits FromEnvironment() => new(
        Positive("GM_WORKER_MEMORY_MB", 512),
        Positive("GM_WORKER_CPU_PERCENT", 50),
        Positive("GM_WORKER_PIDS", 128)
    );

    private static int Positive(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) && value > 0 ? value : fallback;

    /// <summary>
    /// Environment for the worker. It starts outside its cgroup's view of the limit, so the GC cannot
    /// discover the memory limit itself; the heap cap sits under the cgroup's so a runaway
    /// allocation is an OutOfMemoryException before it is an OOM kill. The runtime reads the value as hex.
    /// </summary>
    public IReadOnlyDictionary<string, string> WorkerEnvironment => new Dictionary<string, string>
    {
        ["DOTNET_GCHeapHardLimit"] = (MemoryMb * 1024L * 1024L * 3 / 4).ToString("X"),
        ["DOTNET_PROCESSOR_COUNT"] = "1",
        ["DOTNET_gcServer"] = "0",
    };
}

/// <summary>One race's resource group: every worker process in it is limited together.</summary>
public interface IWorkerGroup : IDisposable
{
    void Add(int pid);

    /// <summary>Why the group's processes died, such as <c>oom_kill=1</c>; empty when nothing is known.</summary>
    string DescribeExit();
}

public interface IWorkerSandbox
{
    IWorkerGroup CreateGroup(string name);

    IReadOnlyDictionary<string, string> WorkerEnvironment { get; }
}

public static class WorkerSandbox
{
    /// <summary>
    /// <c>GM_WORKER_SANDBOX</c> is <c>cgroup</c> or <c>none</c>; the default is cgroup on Linux and none elsewhere.
    /// A cgroup sandbox that cannot be prepared throws: a game master that cannot limit its workers must not run them.
    /// </summary>
    public static IWorkerSandbox FromEnvironment()
    {
        var limits = WorkerResourceLimits.FromEnvironment();
        var mode = Environment.GetEnvironmentVariable("GM_WORKER_SANDBOX")?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(mode))
            mode = OperatingSystem.IsLinux() ? "cgroup" : "none";

        switch (mode)
        {
            case "cgroup":

                if (!OperatingSystem.IsLinux())
                    throw new InvalidOperationException(
                        "GM_WORKER_SANDBOX=cgroup needs Linux; set GM_WORKER_SANDBOX=none to run without limits."
                    );

                return new CgroupV2Sandbox(limits);
            case "none":
                Logging.Warning("[GM] Worker resource limits are OFF (GM_WORKER_SANDBOX=none).");

                return new UnsandboxedWorkerSandbox(limits);
            default:

                throw new InvalidOperationException($"GM_WORKER_SANDBOX must be 'cgroup' or 'none', not '{mode}'.");
        }
    }
}

public sealed class UnsandboxedWorkerSandbox(WorkerResourceLimits limits) : IWorkerSandbox
{
    public IReadOnlyDictionary<string, string> WorkerEnvironment => limits.WorkerEnvironment;

    public IWorkerGroup CreateGroup(string name) => new NoGroup();

    private sealed class NoGroup : IWorkerGroup
    {
        public void Add(int pid)
        {
        }

        public string DescribeExit() => "";

        public void Dispose()
        {
        }
    }
}

/// <summary>cgroup v2 limits. Plain file I/O under the game master's own cgroup.</summary>
public sealed class CgroupV2Sandbox : IWorkerSandbox
{
    private const string GroupPrefix = "race-";

    private readonly WorkerResourceLimits _limits;
    private readonly string _base;

    public CgroupV2Sandbox(WorkerResourceLimits limits)
    {
        _limits = limits;
        _base = ResolveBase();

        var controllersFile = Path.Combine(_base, "cgroup.controllers");

        if (!File.Exists(controllersFile))
            throw new InvalidOperationException(
                $"cgroup v2 is not mounted at {_base}. Set GM_WORKER_SANDBOX=none to run workers without limits."
            );

        var available = File.ReadAllText(controllersFile).Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var missing = new[] { "cpu", "memory", "pids" }.Where(c => !available.Contains(c)).ToArray();

        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"cgroup controllers not available here: {string.Join(", ", missing)}. Set GM_WORKER_SANDBOX=none to run workers without limits."
            );

        try
        {
            // Controllers can only be enabled for children on a cgroup with no processes of its own.
            var manager = Path.Combine(_base, "manager");
            Directory.CreateDirectory(manager);

            foreach (var pid in File.ReadAllLines(Path.Combine(_base, "cgroup.procs")))
            {
                if (!string.IsNullOrWhiteSpace(pid))
                    WriteFile(Path.Combine(manager, "cgroup.procs"), pid.Trim());
            }

            WriteFile(Path.Combine(_base, "cgroup.subtree_control"), "+cpu +memory +pids");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Could not prepare {_base} for worker limits ({ex.Message}). The container needs a writable cgroup; set GM_WORKER_SANDBOX=none to run workers without limits.",
                ex
            );
        }

        foreach (var stale in Directory.GetDirectories(_base, GroupPrefix + "*"))
            RemoveGroup(stale);
    }

    public IReadOnlyDictionary<string, string> WorkerEnvironment => _limits.WorkerEnvironment;

    public IWorkerGroup CreateGroup(string name)
    {
        var path = Path.Combine(_base, GroupPrefix + name);
        Directory.CreateDirectory(path);

        try
        {
            WriteFile(Path.Combine(path, "memory.max"), (_limits.MemoryMb * 1024L * 1024L).ToString());

            // Swap accounting may be disabled on the host.
            try
            {
                WriteFile(Path.Combine(path, "memory.swap.max"), "0");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
            }

            WriteFile(Path.Combine(path, "memory.oom.group"), "1");
            WriteFile(Path.Combine(path, "cpu.max"), $"{_limits.CpuPercent * 1000} 100000");
            WriteFile(Path.Combine(path, "pids.max"), _limits.Pids.ToString());
        }
        catch
        {
            RemoveGroup(path);

            throw;
        }

        return new Group(path);
    }

    private static string ResolveBase()
    {
        var root = Environment.GetEnvironmentVariable("GM_CGROUP_ROOT");

        if (!string.IsNullOrWhiteSpace(root))
            return root;

        var own = File.ReadLines("/proc/self/cgroup").FirstOrDefault(l => l.StartsWith("0::", StringComparison.Ordinal));

        if (own is null)
            throw new InvalidOperationException(
                "This process is not in a cgroup v2 hierarchy. Set GM_WORKER_SANDBOX=none to run workers without limits."
            );

        return Path.GetFullPath("/sys/fs/cgroup" + own[3..].Trim());
    }

    // cgroup files take one whole write and no truncate.
    private static void WriteFile(string path, string value)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1);
        var bytes = Encoding.UTF8.GetBytes(value);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static void RemoveGroup(string path)
    {
        try
        {
            WriteFile(Path.Combine(path, "cgroup.kill"), "1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;
                Directory.Delete(path, false);

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }

        Logging.Warning($"[GM] Could not remove cgroup {path}");
    }

    private sealed class Group(string path) : IWorkerGroup
    {
        public void Add(int pid) => WriteFile(Path.Combine(path, "cgroup.procs"), pid.ToString());

        public string DescribeExit()
        {
            try
            {
                foreach (var line in File.ReadLines(Path.Combine(path, "memory.events")))
                {
                    var parts = line.Split(' ');

                    if (parts is ["oom_kill", var count] && count != "0")
                        return $"oom_kill={count}";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return "";
        }

        public void Dispose() => RemoveGroup(path);
    }
}
