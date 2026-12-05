using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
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

    /// <summary>What GameDetector finds, plus the bbport launcher before the game itself starts.</summary>
    internal static DetectedGame? Detect()
    {
        var detected = GameDetector.Detect();
        if (detected is not null)
        {
            return detected;
        }

        var launcher = ProcFs.Snapshot().FirstOrDefault(static process => process.Matches(ProcFs.BbportAlias));
        return launcher is null ? null : new DetectedGame("Bloodborne", launcher.Name, launcher.Pid);
    }

    internal async Task TickAsync()
    {
        var detected = Detect();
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
