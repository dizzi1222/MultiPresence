using Avalonia;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

internal static class Program
{
    /// <summary>Set by an update: the AppImage to start once this instance has released its lock.</summary>
    public static string? RestartAfterExit { get; set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--version"))
        {
            Console.WriteLine($"MultiPresence {Updater.Current} (Linux)");
            return 0;
        }

        Paths.Prepare();
        if (args.Contains("--check"))
        {
            return Check();
        }

        if (args.Contains("--uninstall"))
        {
            Desktop.Uninstall();
            Console.WriteLine(Tr($"Desinstalado. La configuración sigue en {Paths.Root}.", $"Uninstalled. The configuration stays in {Paths.Root}."));
            return 0;
        }

        if (args.Contains("--install"))
        {
            if (!Desktop.Install())
            {
                Console.WriteLine(Tr("--install solo funciona desde el AppImage.", "--install only works from the AppImage."));
                return 2;
            }

            Console.WriteLine(Desktop.MenuEntry);
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += static (_, eventArgs) =>
            AppLog.Error("Unhandled exception.", eventArgs.ExceptionObject as Exception ?? new InvalidOperationException("Unknown error."));
        TaskScheduler.UnobservedTaskException += static (_, eventArgs) =>
        {
            AppLog.Error("An unobserved background task failed.", eventArgs.Exception);
            eventArgs.SetObserved();
        };

        int exitCode;
        using (var instance = SingleInstance.TryAcquire())
        {
            if (instance is null)
            {
                return 0;
            }

            exitCode = AppBuilder.Configure(() => new MultiPresenceApp(args.Contains("--minimized"), instance))
                .UsePlatformDetect()
                .WithInterFont()
                .StartWithClassicDesktopLifetime(args);
        }

        if (RestartAfterExit is { } program)
        {
            System.Diagnostics.Process.Start(program);
        }

        return exitCode;
    }

    /// <summary>Like the updater's --check: report what is detected, change nothing.</summary>
    private static int Check()
    {
        var game = PresenceController.Detect();
        var games = GameIntegrationRegistry.SupportedGames.Count;
        void Line(string spanish, string english, object value) => Console.WriteLine($"{Tr(spanish, english),-22}{value}");

        Console.WriteLine($"MultiPresence {Updater.Current} (Linux)");
        Line("Datos:", "Data:", Paths.Root);
        Line("Instalado:", "Installed:", Desktop.IsInstalled);
        Line("Autoinicio:", "Launch at login:", Desktop.AutostartEnabled);
        Line("Discord:", "Discord:", Session.DiscordSocket() ?? Tr("cerrado", "closed"));
        Line("Juego detectado:", "Detected game:", game is null ? "—" : $"{game.GameName} ({game.ProcessName}, pid {game.ProcessId})");
        Line("Juegos:", "Games:", Tr(
            $"{games - SteamPresenceLauncher.UnsupportedGames.Count} de {games} disponibles en Linux",
            $"{games - SteamPresenceLauncher.UnsupportedGames.Count} of {games} available on Linux"));
        Line("Procesos:", "Processes:", ProcFs.Snapshot().Count);
        if (ProcFs.Snapshot().FirstOrDefault(static process => process.Matches("bb-probe")) is { } bloodborne)
        {
            var (readable, status) = Presence.BB.ReadGame(bloodborne.Pid);
            Line("Bloodborne:", "Bloodborne:", !readable
                ? Tr("no legible como 1.09", "not readable as 1.09")
                : status is null
                    ? Tr("en menús o cargando", "in menus or loading")
                    : $"{Presence.BloodborneNames.Area(status.Map)} (m{status.Map >> 24}_{(status.Map >> 16) & 0xff:00}), " +
                      $"HP {status.Hp}/{status.MaxHp}, Level {status.Level}, Echoes {status.Echoes}, " +
                      $"Insight {status.Insight}, Boss {(status.Boss > 0 ? Presence.BloodborneNames.Boss(status.Boss) ?? status.Boss.ToString() : "—")}");
        }

        return 0;
    }
}
