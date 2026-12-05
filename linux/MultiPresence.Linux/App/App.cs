using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>The tray icon with the Windows menu, and the status window.</summary>
internal sealed class MultiPresenceApp : Application
{
    private readonly bool startMinimized;
    private readonly SingleInstance? instance;

    private Session? session;
    private MainWindow? window;
    private NativeMenuItem? activeGame;
    private NativeMenuItem? blacklist;
    private NativeMenuItem? noNotifications;
    private NativeMenuItem? noUpdates;
    private NativeMenuItem? autostart;
    private bool quitting;

    public MultiPresenceApp(bool startMinimized, SingleInstance? instance)
    {
        this.startMinimized = startMinimized;
        this.instance = instance;
    }

    public override void Initialize()
    {
        Name = "MultiPresence";
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;

        // The updater's gold instead of Fluent's blue on checkboxes and selections.
        var gold = Color.Parse("#c9a35a");
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorLight1", "SystemAccentColorLight2" })
        {
            Resources[key] = gold;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MultiPresence/Assets/multipresence.png")));
            session = new Session();
            window = new MainWindow(session, () => Quit(desktop, restart: true)) { Icon = icon };
            window.Closing += (_, eventArgs) =>
            {
                if (!quitting)
                {
                    eventArgs.Cancel = true;
                    window.Hide();
                }
            };
            BuildTray(desktop, icon);
            session.Changed += () => Dispatcher.UIThread.Post(RefreshTray);
            if (instance is not null)
            {
                instance.ShowRequested += () => Dispatcher.UIThread.Post(ShowWindow);
            }

            desktop.ShutdownRequested += (_, _) => session.Dispose();
            session.Start();
            RefreshTray();
            if (!startMinimized)
            {
                window.Show();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void BuildTray(IClassicDesktopStyleApplicationLifetime desktop, WindowIcon icon)
    {
        activeGame = new NativeMenuItem { IsEnabled = false };
        blacklist = Toggle(Tr("Bloquear juego actual", "Blacklist current game"), () =>
        {
            if (session!.Controller.Game?.GameName is { } game)
            {
                session.SetBlocked(game, !session.IsBlocked(game));
            }
        });
        noNotifications = Toggle(Tr("Desactivar notificaciones", "Disable system notifications"),
            () => session!.SetNotifications(!session.Settings.Notifications));
        noUpdates = Toggle(Tr("Desactivar actualizaciones automáticas", "Disable auto-updates"),
            () => session!.SetAutoUpdates(!session.Settings.AutoUpdates));
        autostart = Toggle(Tr("Iniciar con la sesión", "Launch at login"), () => session!.SetAutostart(!Desktop.AutostartEnabled));

        var menu = new NativeMenu
        {
            Item(Tr("Abrir MultiPresence", "Open MultiPresence"), ShowWindow),
            new NativeMenuItem { Header = $"MultiPresence {Updater.Current} Linux (dizzi1222)", IsEnabled = false },
            activeGame,
            blacklist,
            noNotifications,
            noUpdates,
            Item(Tr("Abrir carpeta de configuración", "Open config folder"), () => session!.OpenConfigFolder()),
            Item("Discord - MultiPresence", () => session!.OpenDiscordServer()),
            autostart,
            new NativeMenuItemSeparator(),
            Item(Tr("Salir", "Exit"), () => Quit(desktop, restart: false))
        };

        var tray = new TrayIcon { Icon = icon, ToolTipText = "MultiPresence", Menu = menu };
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, [tray]);
    }

    private static NativeMenuItem Item(string header, Action click)
    {
        var item = new NativeMenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private static NativeMenuItem Toggle(string header, Action click)
    {
        var item = Item(header, click);
        item.ToggleType = MenuItemToggleType.CheckBox;
        return item;
    }

    private void RefreshTray()
    {
        if (session is null || activeGame is null || blacklist is null || noNotifications is null || noUpdates is null || autostart is null)
        {
            return;
        }

        var game = session.Controller.Game?.GameName;
        activeGame.Header = Tr($"Juego activo: {game ?? "ninguno"}", $"Active game: {game ?? "None"}");
        blacklist.IsEnabled = game is not null;
        blacklist.IsChecked = game is not null && session.IsBlocked(game);
        noNotifications.IsChecked = !session.Settings.Notifications;
        noUpdates.IsChecked = !session.Settings.AutoUpdates;
        autostart.IsChecked = Desktop.AutostartEnabled;
    }

    private void ShowWindow()
    {
        if (window is null)
        {
            return;
        }

        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void Quit(IClassicDesktopStyleApplicationLifetime desktop, bool restart)
    {
        quitting = true;
        session?.Dispose();
        if (restart)
        {
            Program.RestartAfterExit = File.Exists(Desktop.InstalledAppImage) ? Desktop.InstalledAppImage : Desktop.RunningAppImage;
        }

        desktop.Shutdown();
    }
}
