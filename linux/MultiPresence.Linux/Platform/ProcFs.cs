using System.Text;

namespace MultiPresence.Platform;

/// <summary>What /proc says about one process.</summary>
/// <param name="Pid">Process id.</param>
/// <param name="Name">The name Windows would give it: the executable without its folder or ".exe".</param>
/// <param name="CommandLine">argv, without the empty entries Wine leaves behind.</param>
/// <param name="StartTicks">Kernel start time, to tell a reused pid apart.</param>
/// <param name="Aliases">Extra names the process also answers to.</param>
internal sealed record ProcessInfo(
    int Pid,
    string Name,
    IReadOnlyList<string> CommandLine,
    ulong StartTicks,
    IReadOnlyList<string> Aliases)
{
    public bool Matches(string name) =>
        Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        Aliases.Contains(name, StringComparer.OrdinalIgnoreCase);
}

/// <summary>One line of /proc/&lt;pid&gt;/maps.</summary>
internal readonly record struct MemoryRegion(ulong Start, ulong End, string Permissions, ulong Offset, string Path)
{
    public bool Readable => Permissions.Length > 0 && Permissions[0] == 'r';
    public bool Executable => Permissions.Length > 2 && Permissions[2] == 'x';
}

/// <summary>Reads the Linux process table the way the shared code expects a Windows one.</summary>
internal static class ProcFs
{
    /// <summary>The name bbport answers to, launcher or game (see Presence/Bloodborne.cs).</summary>
    public const string BbportAlias = "bbport";

    /// <summary>
    /// The name GTA VI answers to: its own file name. Under VIctory xmem that is not the process
    /// name, see <see cref="IsVictoryGame"/>.
    /// </summary>
    public const string GtaAlias = "game_scarlett_master";

    /// <summary>The kernel counts process start times in clock ticks (USER_HZ), 100 a second.</summary>
    private const long ClockTicksPerSecond = 100;

    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromMilliseconds(750);
    private static readonly Lock Sync = new();
    private static IReadOnlyList<ProcessInfo> snapshot = [];
    private static long snapshotTaken = long.MinValue;

    //Process table

    /// <summary>Every readable process. Cached briefly: each poll asks for it several times.</summary>
    public static IReadOnlyList<ProcessInfo> Snapshot()
    {
        lock (Sync)
        {
            if (snapshotTaken != long.MinValue &&
                Environment.TickCount64 - snapshotTaken < SnapshotLifetime.TotalMilliseconds)
            {
                return snapshot;
            }

            var processes = new List<ProcessInfo>();
            foreach (var directory in Directory.EnumerateDirectories("/proc"))
            {
                if (int.TryParse(System.IO.Path.GetFileName(directory), out var pid) && Read(pid) is { } info)
                {
                    processes.Add(info);
                }
            }

            snapshot = WithAntiCheatAlias(processes);
            snapshotTaken = Environment.TickCount64;
            return snapshot;
        }
    }

    /// <summary>Forgets the cached table, so the next call sees processes just started.</summary>
    public static void Invalidate()
    {
        lock (Sync)
        {
            snapshotTaken = long.MinValue;
        }
    }

    public static ProcessInfo? Read(int pid)
    {
        var argv = CommandLine(pid);
        if (argv.Count == 0 || !TryStat(pid, out var state, out var started) || state is 'Z' or 'X')
        {
            return null;
        }

        var name = NameFor(argv[0]);
        var aliases = new List<string>();
        if (name.Equals("bb-probe", StringComparison.OrdinalIgnoreCase) ||
            argv.Any(static argument => argument.EndsWith("bbport_launcher.py", StringComparison.Ordinal)))
        {
            aliases.Add(BbportAlias);
        }

        if (name.Equals("Cemu_release", StringComparison.OrdinalIgnoreCase))
        {
            aliases.Add("Cemu");
        }

        if (IsVictoryGame(name, argv))
        {
            aliases.Add(GtaAlias);
        }

        return new ProcessInfo(pid, name, argv, started, aliases);
    }

    /// <summary>
    /// VIctory xmem runs the game as "victory.exe run &lt;folder&gt;\game_scarlett_master.exe": Wine
    /// names the process after victory.exe (argv[0]) and the game is only an argument. Its "warm"
    /// workers share the name without that argument, and the wrappers (systemd-inhibit, the launch
    /// script, start.exe) carry the argument under other names, so only the game itself matches.
    /// </summary>
    internal static bool IsVictoryGame(string name, IReadOnlyList<string> argv) =>
        name.Equals("victory", StringComparison.OrdinalIgnoreCase) &&
        argv.Skip(1).Any(static argument => argument.Contains(GtaAlias, StringComparison.OrdinalIgnoreCase));

    /// <summary>When a process started, from the boot time in /proc/stat; null if that cannot be read.</summary>
    public static DateTime? StartedAt(ulong startTicks)
    {
        try
        {
            var line = File.ReadLines("/proc/stat")
                .FirstOrDefault(static entry => entry.StartsWith("btime ", StringComparison.Ordinal));
            return line is not null && long.TryParse(line.AsSpan("btime ".Length), out var boot)
                ? StartedAt(startTicks, boot)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static DateTime StartedAt(ulong startTicks, long bootSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(bootSeconds).UtcDateTime
            .AddTicks(checked((long)startTicks) * (TimeSpan.TicksPerSecond / ClockTicksPerSecond));

    /// <summary>
    /// The Windows process name for argv[0]. Wine keeps the path it was given, Windows style
    /// (C:\...\Game.exe) or Unix style, so both separators count.
    /// </summary>
    public static string NameFor(string argument)
    {
        var start = argument.LastIndexOfAny(['/', '\\']) + 1;
        var name = argument[start..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>
    /// Elden Ring is only read while Easy Anti-Cheat is off. Windows shows that as the
    /// EasyAntiCheat_EOS process; under Proton it is start_protected_game.exe or a module
    /// loaded inside the game, so either one is reported under the Windows name.
    /// </summary>
    private static IReadOnlyList<ProcessInfo> WithAntiCheatAlias(List<ProcessInfo> processes)
    {
        var protectedBy = processes.FirstOrDefault(static process => process.Matches("start_protected_game"))
            ?? processes.Where(static process => process.Matches("eldenring"))
                .FirstOrDefault(static process => Maps(process.Pid).Any(static region =>
                    region.Path.Contains("easyanticheat", StringComparison.OrdinalIgnoreCase)));
        if (protectedBy is not null)
        {
            processes.Add(protectedBy with { Name = "EasyAntiCheat_EOS", Aliases = [] });
        }

        return processes;
    }

    //Per process

    public static IReadOnlyList<string> CommandLine(int pid) =>
        ReadNulSeparated($"/proc/{pid}/cmdline").Where(static part => part.Length > 0).ToArray();

    public static IReadOnlyDictionary<string, string> EnvironmentOf(int pid)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in ReadNulSeparated($"/proc/{pid}/environ"))
        {
            var separator = entry.IndexOf('=');
            if (separator > 0)
            {
                variables[entry[..separator]] = entry[(separator + 1)..];
            }
        }

        return variables;
    }

    public static int ParentOf(int pid) =>
        TryStatFields(pid, out var fields) && int.TryParse(fields[1], out var parent) ? parent : 0;

    public static bool TryStat(int pid, out char state, out ulong startTicks)
    {
        state = '?';
        startTicks = 0;
        if (!TryStatFields(pid, out var fields) || fields.Length < 20)
        {
            return false;
        }

        state = fields[0][0];
        return ulong.TryParse(fields[19], out startTicks);
    }

    /// <summary>The fields of /proc/pid/stat after the command name, which may contain spaces.</summary>
    private static bool TryStatFields(int pid, out string[] fields)
    {
        fields = [];
        try
        {
            var text = File.ReadAllText($"/proc/{pid}/stat");
            var end = text.LastIndexOf(')');
            if (end < 0)
            {
                return false;
            }

            fields = text[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static IReadOnlyList<MemoryRegion> Maps(int pid)
    {
        var regions = new List<MemoryRegion>();
        try
        {
            foreach (var line in File.ReadLines($"/proc/{pid}/maps"))
            {
                if (ParseRegion(line) is { } region)
                {
                    regions.Add(region);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The process ended, or belongs to someone else: no regions.
        }

        return regions;
    }

    /// <summary>"start-end perms offset dev inode    path", where the path may contain spaces.</summary>
    internal static MemoryRegion? ParseRegion(string line)
    {
        var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            return null;
        }

        var dash = parts[0].IndexOf('-');
        if (dash < 0)
        {
            return null;
        }

        return new MemoryRegion(
            Convert.ToUInt64(parts[0][..dash], 16),
            Convert.ToUInt64(parts[0][(dash + 1)..], 16),
            parts[1],
            Convert.ToUInt64(parts[2], 16),
            parts.Length > 5 ? parts[5].TrimStart() : string.Empty);
    }

    private static IEnumerable<string> ReadNulSeparated(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Encoding.UTF8.GetString(buffer.ToArray()).Split('\0');
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
