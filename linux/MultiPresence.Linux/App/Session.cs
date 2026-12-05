using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>What the window and the tray menu share: the detection loop and every action.</summary>
internal sealed class Session : IDisposable
{
    private const string ServerInvite = "https://discord.gg/49vHb3qE65";
    private const string TestApplicationId = "1559032305669115985";

    private readonly CancellationTokenSource stop = new();

    public Session()
    {
        Controller = new PresenceController(Notify);
        Controller.Changed += () => Changed?.Invoke();
        PresenceStatus.Changed += () => Changed?.Invoke();
    }

    public Settings Settings { get; } = Settings.Load();

    public PresenceController Controller { get; }

    public LinuxRelease? Update { get; private set; }

    public bool OldPresence { get; private set; }

    public bool Testing { get; private set; }

    public event Action? Changed;

    public void Start()
    {
        Journal.Write($"MultiPresence {Updater.Current} · Linux", JournalLevel.Muted);
        try
        {
            if (Desktop.Install())
            {
                Journal.Write(Tr($"Instalado en {Path.GetDirectoryName(Desktop.InstalledAppImage)} y añadido al menú de aplicaciones.",
                    $"Installed in {Path.GetDirectoryName(Desktop.InstalledAppImage)} and added to the applications menu."), JournalLevel.Muted);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Journal.Write(Tr($"No se pudo instalar: {exception.Message}", $"Could not install: {exception.Message}"), JournalLevel.Error);
        }

        OldPresence = Desktop.OldPresenceFound;
        if (PtraceScope() is { } scope && scope != 0)
        {
            Journal.Write(Tr($"kernel.yama.ptrace_scope={scope}: Linux no deja leer la memoria de los juegos. Se detectan, pero sin detalles.",
                $"kernel.yama.ptrace_scope={scope}: Linux blocks reading game memory. Games are detected, without details."), JournalLevel.Warning);
        }

        Journal.Write(DiscordSocket() is null
            ? Tr("Discord no está abierto; se publicará cuando lo abras.", "Discord is not running; presence starts when you open it.")
            : Tr("Discord abierto. Esperando un juego…", "Discord is running. Waiting for a game…"));
        Controller.Start();
        if (Settings.AutoUpdates)
        {
            _ = CheckUpdatesAsync(reportNothing: false);
        }
    }

    /// <summary>0 lets a program read other processes of the same user (Fedora's default).</summary>
    private static int? PtraceScope()
    {
        try
        {
            return int.TryParse(File.ReadAllText("/proc/sys/kernel/yama/ptrace_scope").Trim(), out var scope) ? scope : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The IPC socket of a running Discord, native or Flatpak.</summary>
    public static string? DiscordSocket()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtime))
        {
            return null;
        }

        return new[] { string.Empty, "app/com.discordapp.Discord", "snap.discord" }
            .SelectMany(folder => Enumerable.Range(0, 10).Select(index => Path.Combine(runtime, folder, $"discord-ipc-{index}")))
            .FirstOrDefault(File.Exists);
    }

    public bool IsBlocked(string game) => Controller.Blacklist.Contains(game);

    public void SetBlocked(string game, bool blocked)
    {
        try
        {
            Controller.SetBlocked(game, blocked);
            Journal.Write(blocked
                ? Tr($"{game} bloqueado.", $"{game} blacklisted.")
                : Tr($"{game} permitido.", $"{game} allowed."), JournalLevel.Muted);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Journal.Write(Tr("No se pudo guardar la lista negra.", "The blacklist could not be saved."), JournalLevel.Error);
            AppLog.Warning("Could not update the game blacklist.", exception);
        }
    }

    public void SetNotifications(bool enabled)
    {
        Settings.Notifications = enabled;
        Settings.Save();
        Changed?.Invoke();
    }

    public void SetAutoUpdates(bool enabled)
    {
        Settings.AutoUpdates = enabled;
        Settings.Save();
        Changed?.Invoke();
    }

    public void SetAutostart(bool enabled)
    {
        try
        {
            Desktop.SetAutostart(enabled);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Journal.Write(Tr($"No se pudo cambiar el autoinicio: {exception.Message}",
                $"Could not change autostart: {exception.Message}"), JournalLevel.Error);
        }

        Changed?.Invoke();
    }

    public void ReplaceOldPresence()
    {
        try
        {
            Journal.Write(Desktop.ReplaceOldPresence(), JournalLevel.Ok);
            OldPresence = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Journal.Write(exception.Message, JournalLevel.Error);
        }

        Changed?.Invoke();
    }

    public void OpenConfigFolder() => Open(Paths.ConfigFolder);

    public void OpenLog() => Open(AppLog.CurrentLogPath);

    public void OpenDiscordServer() => Open(ServerInvite);

    public async Task CheckUpdatesAsync(bool reportNothing)
    {
        try
        {
            Update = await Updater.CheckAsync(stop.Token).ConfigureAwait(false);
            if (Update is not null)
            {
                Journal.Write(Tr($"Hay una versión nueva: {Update.Version}.", $"A new version is available: {Update.Version}."), JournalLevel.Warning);
                Notify(Tr($"MultiPresence {Update.Version} disponible.", $"MultiPresence {Update.Version} is available."));
            }
            else if (reportNothing)
            {
                Journal.Write(Tr($"Estás al día ({Updater.Current}).", $"You are up to date ({Updater.Current})."), JournalLevel.Ok);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            AppLog.Warning("Could not check for updates.", exception);
            if (reportNothing)
            {
                Journal.Write(Tr("No se pudo consultar GitHub.", "Could not reach GitHub."), JournalLevel.Warning);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Downloads the new AppImage over the installed one. True when a restart applies it.</summary>
    public async Task<bool> ApplyUpdateAsync()
    {
        var release = Update;
        var target = File.Exists(Desktop.InstalledAppImage) ? Desktop.InstalledAppImage : Desktop.RunningAppImage;
        if (release is null || target is null)
        {
            Open(release?.Page ?? "https://github.com/dizzi1222/MultiPresence/releases");
            return false;
        }

        try
        {
            Journal.Write(Tr($"Descargando {release.Version}…", $"Downloading {release.Version}…"));
            await Updater.InstallAsync(release, target, stop.Token).ConfigureAwait(false);
            Journal.Write(Tr("Descarga verificada (SHA-256). Reiniciando…", "Download verified (SHA-256). Restarting…"), JournalLevel.Ok);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException)
        {
            Journal.Write(Tr($"La actualización falló: {exception.Message}", $"The update failed: {exception.Message}"), JournalLevel.Error);
            return false;
        }
    }

    /// <summary>A short test card, to see Discord accept a presence without opening a game.</summary>
    public async Task TestDiscordAsync()
    {
        if (Testing || PresenceRuntime.HasActiveLoops)
        {
            return;
        }

        Testing = true;
        Changed?.Invoke();
        try
        {
            using var client = new DiscordRpcClient(TestApplicationId);
            client.Initialize();
            client.SetPresence(new RichPresence
            {
                Details = "MultiPresence",
                State = Tr("Prueba desde Linux", "Test from Linux"),
                Timestamps = Timestamps.Now
            });
            Journal.Write(Tr("Prueba enviada a Discord durante 15 segundos.", "Test card sent to Discord for 15 seconds."));
            await Task.Delay(TimeSpan.FromSeconds(5), stop.Token).ConfigureAwait(false);
            Journal.Write(PresenceStatus.Link == DiscordLink.Connected
                    ? Tr("Discord aceptó la conexión: revisa tu perfil.", "Discord accepted the connection: check your profile.")
                    : Tr("Discord no respondió. ¿Está abierta la app de escritorio?", "Discord did not answer. Is the desktop app open?"),
                PresenceStatus.Link == DiscordLink.Connected ? JournalLevel.Ok : JournalLevel.Warning);
            await Task.Delay(TimeSpan.FromSeconds(10), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Quitting.
        }
        finally
        {
            Testing = false;
            Changed?.Invoke();
        }
    }

    private void Notify(string message)
    {
        if (Settings.Notifications)
        {
            Launch("notify-send", "--app-name=MultiPresence", "--icon=multipresence", "MultiPresence", message);
        }
    }

    private static void Open(string target) => Launch("xdg-open", target);

    private static void Launch(string program, params string[] arguments)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = System.Diagnostics.Process.Start(start);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
        {
            AppLog.Warning($"Could not run {program}.", exception);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        Controller.Dispose();
    }
}
