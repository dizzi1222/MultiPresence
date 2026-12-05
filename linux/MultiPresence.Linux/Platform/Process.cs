using MultiPresence.Platform;

namespace MultiPresence;

/// <summary>
/// Linux stand-in for <see cref="System.Diagnostics.Process"/>, with the members the shared code
/// uses. Living in the MultiPresence namespace, it is the "Process" every integration resolves,
/// so they compile and behave here without edits. Wine processes are named like on Windows.
/// </summary>
public sealed class Process : IDisposable
{
    private readonly ProcessInfo info;
    private IReadOnlyList<ProcessModule>? modules;

    private Process(ProcessInfo info) => this.info = info;

    public int Id => info.Pid;

    public string ProcessName => info.Name;

    public bool HasExited =>
        !ProcFs.TryStat(info.Pid, out var state, out var started) ||
        state is 'Z' or 'X' ||
        started != info.StartTicks;

    public string MainWindowTitle => WindowTitles.For(info.Pid);

    /// <summary>The loaded images of the process: Windows PE files under Wine, ELF otherwise.</summary>
    public IReadOnlyList<ProcessModule> Modules => modules ??= LoadModules();

    /// <summary>The game executable: the module named like the process.</summary>
    public ProcessModule? MainModule =>
        Modules.FirstOrDefault(module => ProcFs.NameFor(module.ModuleName)
            .Equals(info.Name, StringComparison.OrdinalIgnoreCase))
        ?? MainImageFallback();

    public static Process[] GetProcesses() =>
        ProcFs.Snapshot().Select(static process => new Process(process)).ToArray();

    public static Process[] GetProcessesByName(string processName) =>
        ProcFs.Snapshot()
            .Where(process => process.Matches(processName))
            .Select(static process => new Process(process))
            .ToArray();

    public static Process GetProcessById(int processId) =>
        ProcFs.Read(processId) is { } process
            ? new Process(process)
            : throw new ArgumentException($"Process {processId} is not running.", nameof(processId));

    public void Dispose()
    {
        // Nothing to release: /proc is read on demand.
    }

    /// <summary>
    /// A module starts at the mapping of its file with offset 0. A file can be mapped twice
    /// (read as data too), so the copy with executable pages right after it wins.
    /// </summary>
    private IReadOnlyList<ProcessModule> LoadModules()
    {
        var regions = ProcFs.Maps(info.Pid);
        var found = new Dictionary<string, (ulong Base, bool Executable)>(StringComparer.Ordinal);
        for (var index = 0; index < regions.Count; index++)
        {
            var region = regions[index];
            if (region.Offset != 0 || !region.Path.StartsWith('/') || !region.Readable)
            {
                continue;
            }

            var executable = region.Executable ||
                regions.Skip(index + 1).Take(4).Any(next => next.Path == region.Path && next.Executable);
            if (!found.TryGetValue(region.Path, out var known) || (executable && !known.Executable))
            {
                found[region.Path] = (region.Start, executable);
            }
        }

        return found
            .OrderBy(static pair => pair.Value.Base)
            .Select(pair => new ProcessModule(info.Pid, pair.Key, pair.Value.Base, regions))
            .ToArray();
    }

    /// <summary>For native programs, whose image is /proc/pid/exe rather than a ".exe".</summary>
    private ProcessModule? MainImageFallback()
    {
        var target = new FileInfo($"/proc/{info.Pid}/exe").LinkTarget;
        return target is null ? null : Modules.FirstOrDefault(module => module.LinuxPath == target);
    }
}

/// <summary>Linux stand-in for <see cref="System.Diagnostics.ProcessModule"/>.</summary>
public sealed class ProcessModule
{
    private readonly int pid;
    private readonly IReadOnlyList<MemoryRegion> regions;
    private int? size;

    internal ProcessModule(int pid, string linuxPath, ulong baseAddress, IReadOnlyList<MemoryRegion> regions)
    {
        this.pid = pid;
        this.regions = regions;
        LinuxPath = linuxPath;
        BaseAddress = unchecked((IntPtr)(long)baseAddress);
    }

    internal string LinuxPath { get; }

    public string ModuleName => Path.GetFileName(LinuxPath);

    /// <summary>With Windows separators, which is what the integrations compare against.</summary>
    public string FileName => LinuxPath.Replace('/', '\\');

    public IntPtr BaseAddress { get; }

    /// <summary>SizeOfImage from the PE header; for other files, the span of their mappings.</summary>
    public int ModuleMemorySize => size ??= ReadImageSize();

    public PeVersionInfo FileVersionInfo => PeVersionInfo.Read(LinuxPath);

    private int ReadImageSize()
    {
        var start = unchecked((ulong)BaseAddress.ToInt64());
        if (ProcessMemory.TryReadImageSize(pid, start) is { } image)
        {
            return image;
        }

        var end = regions.Where(region => region.Path == LinuxPath && region.Start >= start)
            .Select(static region => region.End)
            .DefaultIfEmpty(start)
            .Max();
        return checked((int)Math.Min(end - start, int.MaxValue));
    }
}
