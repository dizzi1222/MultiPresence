using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using System.Diagnostics;
using System.IO;
using System.Text;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>
/// The detection loop of the Windows MainForm: every three seconds, unless an integration is
/// already running, find a game and start its integration.
/// </summary>
internal sealed class PresenceController : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource stop = new();
    private readonly Action<string> notify;
    private string? reported;

    public PresenceController(Action<string> notify) => this.notify = notify;

    public BlacklistStore Blacklist { get; } = new(Path.Combine("Assets", "blacklist.txt"));

    /// <summary>The game found last, or the one whose integration is running.</summary>
    public DetectedGame? Game { get; private set; }

    public event Action? Changed;

    public void Start() => Task.Run(RunAsync);

    /// <summary>Linux-native detection: GTA VI (VIctory xmem) + Bloodborne (bbport).</summary>
    internal static DetectedGame? Detect()
    {
        // Invalidate cache to get fresh process list
        ProcFs.Invalidate();
        Console.WriteLine($"[DEBUG] Detect() called, snapshot size={ProcFs.Snapshot().Count}");
        
        // GTA VI via VIctory-xmem: the actual game process is wine64-preloader (argv[0] = victory.exe)
        // with command line containing BOTH "victory.exe" AND "game_scarlett_master.exe"
        // The parent systemd-inhibit also has victory.exe in cmdline but its name is "systemd-inhibit"
        foreach (var process in ProcFs.Snapshot())
        {
            try
            {
                var cmdline = GetCommandLine(process.Pid);
                var exeName = GetExeName(process.Pid);
                Console.WriteLine($"[DEBUG] GTA check: pid={process.Pid}, procfs name='{process.Name}', exeName='{exeName}', has victory={cmdline?.Contains("victory.exe", StringComparison.OrdinalIgnoreCase)}, has game_scarlett={cmdline?.Contains("game_scarlett_master", StringComparison.OrdinalIgnoreCase)}");
                if (!string.IsNullOrEmpty(cmdline) &&
                    cmdline.Contains("victory.exe", StringComparison.OrdinalIgnoreCase) &&
                    cmdline.Contains("game_scarlett_master", StringComparison.OrdinalIgnoreCase) &&
                    exeName.Equals("victory", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[DEBUG] Detected GTA VI: pid={process.Pid}, exeName='{exeName}'");
                    return new DetectedGame("Grand Theft Auto VI", "game_scarlett_master", process.Pid);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DEBUG] Error checking GTA VI process {process.Pid}: {ex.Message}");
            }
        }

        // Bloodborne on Linux (bbport): launcher is python3 running bbport_launcher.py
        foreach (var process in ProcFs.Snapshot())
        {
            try
            {
                if (!string.IsNullOrEmpty(process.Name) &&
                    process.Name.Equals("python3", StringComparison.OrdinalIgnoreCase))
                {
                    var cmdline = GetCommandLine(process.Pid);
                    if (!string.IsNullOrEmpty(cmdline) &&
                        cmdline.Contains("bbport_launcher", StringComparison.OrdinalIgnoreCase))
                    {
                        return new DetectedGame("Bloodborne", "bb-probe", process.Pid);
                    }
                }
            }
            catch
            {
                // ignore processes we can't inspect
            }
        }

        // Fallback to shared GameDetector for other games
        var detected = GameDetector.Detect();
        if (detected is not null)
        {
            return detected;
        }

        // Fallback: Bloodborne via ProcFs alias (bb-probe)
        var launcher = ProcFs.Snapshot().FirstOrDefault(static process => process.Matches(ProcFs.BbportAlias));
        return launcher is null ? null : new DetectedGame("Bloodborne", launcher.Name, launcher.Pid);
    }

    /// <summary>Reads the command line of a Linux process from /proc/<pid>/cmdline.</summary>
    private static string GetCommandLine(int pid)
    {
        try
        {
            var path = $"/proc/{pid}/cmdline";
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
            {
                return string.Empty;
            }

            return string.Join(" ", Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Reads the first argument (argv[0]) from /proc/<pid>/cmdline and extracts the executable name.</summary>
    private static string GetExeName(int pid)
    {
        try
        {
            var path = $"/proc/{pid}/cmdline";
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
            {
                return string.Empty;
            }

            // First null-separated argument is argv[0]
            var firstNull = Array.IndexOf(bytes, (byte)0);
            var argv0 = firstNull >= 0 
                ? Encoding.UTF8.GetString(bytes, 0, firstNull)
                : Encoding.UTF8.GetString(bytes);

            if (string.IsNullOrEmpty(argv0))
            {
                return string.Empty;
            }

            // Extract executable name from path (Windows or Unix style)
            var start = argv0.LastIndexOfAny(new[] { '/', '\\' }) + 1;
            var name = argv0[start..];
            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal async Task TickAsync()
    {
        Console.WriteLine($"[DEBUG] TickAsync called");
        var detected = Detect();
        Console.WriteLine($"[DEBUG] Detect returned: {detected?.GameName ?? "null"}");
        Update(detected);
        if (detected is null)
        {
            reported = null;
            return;
        }

        var game = detected.GameName;
        if (Blacklist.Contains(game))
        {
            Report(game, Tr($"{game} está en tu lista negra: no se publica.", $"{game} is blacklisted: nothing is published."), JournalLevel.Warning);
            return;
        }

        if (SteamPresenceLauncher.UnsupportedGames.Contains(game))
        {
            Report(game, Tr($"{game} usa el host de Steam de Windows y no está disponible en Linux.",
                $"{game} needs the Windows Steam host and is not available on Linux."), JournalLevel.Warning);
            return;
        }

        if (!GameIntegrationRegistry.TryGet(game, out var start) || start is null)
        {
            AppLog.Warning($"No integration is registered for detected game '{game}'.");
            return;
        }

        PlaceholderHelper._startTimestamp = Timestamps.Now;
        if (reported != game)
        {
            reported = game;
            Journal.Write(Tr($"Siguiendo {game} (proceso {detected.ProcessName}).", $"Tracking {game} (process {detected.ProcessName})."), JournalLevel.Ok);
            notify(Tr($"Siguiendo {game}.", $"Tracking {game}."));
        }

        await start().ConfigureAwait(false);
    }

    public void SetBlocked(string game, bool blocked)
    {
        Blacklist.SetBlocked(game, blocked);
        reported = null;
        if (blocked && string.Equals(Game?.GameName, game, StringComparison.OrdinalIgnoreCase))
        {
            PresenceRuntime.StopAll();
            PresenceStatus.ClearAll();
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        stop.Cancel();
        PresenceRuntime.StopAll();
        PresenceStatus.ClearAll();
        Hypervisor.DetachProcess();
    }

    private async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // Detecting while a loop runs would detach the memory session it is reading.
                if (!PresenceRuntime.HasActiveLoops)
                {
                    await TickAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                AppLog.Error("Starting a game integration failed.", exception, new { Game = Game?.GameName });
                Journal.Write(Tr($"La integración falló: {exception.Message}", $"The integration failed: {exception.Message}"), JournalLevel.Error);
            }

            try
            {
                await Task.Delay(Interval, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Report(string game, string text, JournalLevel level)
    {
        if (reported != game)
        {
            reported = game;
            Journal.Write(text, level);
        }
    }

    private void Update(DetectedGame? detected)
    {
        if (Game?.GameName == detected?.GameName)
        {
            Game = detected;
            return;
        }

        if (detected is null && Game is not null)
        {
            Journal.Write(Tr($"{Game.GameName} se cerró.", $"{Game.GameName} closed."), JournalLevel.Muted);
        }

        Game = detected;
        Changed?.Invoke();
    }
}
