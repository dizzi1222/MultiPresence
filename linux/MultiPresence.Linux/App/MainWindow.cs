using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>
/// Status window laid out like the Atlas updater: three status cells, the card as Discord
/// shows it, actions, options and a log. Closing it leaves MultiPresence in the tray.
/// </summary>
internal sealed class MainWindow : Window
{
    private static readonly HttpClient Images = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly Session session;
    private readonly Action restart;

    private readonly TextBlock discordValue = Value();
    private readonly TextBlock gameValue = Value();
    private readonly TextBlock presenceValue = Value();
    private readonly TextBlock details = Ui.Label("—");
    private readonly TextBlock state = Ui.Label("—");
    private readonly TextBlock elapsed = Ui.Label("—");
    private readonly TextBlock summary = Ui.Label(string.Empty, Ui.Muted);
    private readonly Image cover = new() { Width = 84, Height = 84, Stretch = Stretch.UniformToFill };
    private readonly Border banner;
    private readonly TextBlock bannerText = Ui.Label(string.Empty, Ui.Amber);
    private readonly Button bannerButton;
    private readonly Button blockButton;
    private readonly Button testButton;
    private readonly CheckBox notifications;
    private readonly CheckBox autostart;
    private readonly CheckBox autoUpdates;
    private readonly StackPanel log = new() { Spacing = 2 };
    private readonly ScrollViewer logScroll;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private Action bannerAction = static () => { };
    private GamesWindow? games;
    private string? coverUrl;
    private bool syncing;

    public MainWindow(Session session, Action restart)
    {
        this.session = session;
        this.restart = restart;
        Title = "MultiPresence";
        Width = 840;
        Height = 700;
        MinWidth = 680;
        MinHeight = 600;
        Background = Ui.Background;

        bannerButton = Ui.Button(string.Empty, () => bannerAction(), primary: true);
        blockButton = Ui.Button(Tr("Bloquear juego", "Blacklist game"), ToggleBlocked, primary: true);
        testButton = Ui.Button(Tr("Probar Discord", "Test Discord"), () => _ = session.TestDiscordAsync());
        notifications = Option(Tr("Notificaciones", "Notifications"), value => session.SetNotifications(value));
        autostart = Option(Tr("Iniciar con la sesión", "Launch at login"), value => session.SetAutostart(value));
        autoUpdates = Option(Tr("Buscar actualizaciones", "Check for updates"), value => session.SetAutoUpdates(value));
        logScroll = new ScrollViewer { Content = log, Padding = new Thickness(10, 8) };
        banner = Ui.Card(BannerContent());
        banner.IsVisible = false;
        Content = Build();

        foreach (var line in Journal.History())
        {
            Append(line);
        }

        Journal.Added += line => Dispatcher.UIThread.Post(() => Append(line));
        session.Changed += () => Dispatcher.UIThread.Post(Refresh);
        clock.Tick += (_, _) => Refresh();
        clock.Start();
        Refresh();
    }

    private static TextBlock Value() => new() { FontFamily = Ui.Serif, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis };

    //Layout

    private Control Build()
    {
        var header = new StackPanel
        {
            Margin = new Thickness(26, 18, 26, 14),
            Children =
            {
                new TextBlock { Text = "MULTIPRESENCE", FontFamily = Ui.Serif, FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Ui.Gold },
                Ui.Label(Tr("Discord Rich Presence para tus juegos · Linux", "Discord Rich Presence for your games · Linux"), Ui.Muted)
            }
        };

        var cells = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*,*") };
        var captions = new[] { ("DISCORD", discordValue), (Tr("JUEGO", "GAME"), gameValue), (Tr("PRESENCIA", "PRESENCE"), presenceValue) };
        for (var index = 0; index < captions.Length; index++)
        {
            var cell = new StackPanel { Spacing = 3, Children = { Ui.Label(captions[index].Item1, Ui.Muted, 11), captions[index].Item2 } };
            Grid.SetColumn(cell, index);
            cells.Children.Add(cell);
        }

        var rows = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        rows.Children.Add(Row(Tr("Detalles", "Details"), details));
        rows.Children.Add(Row(Tr("Estado", "State"), state));
        rows.Children.Add(Row(Tr("Tiempo", "Elapsed"), elapsed));
        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16 };
        var coverFrame = new Border { Width = 84, Height = 84, Background = Ui.Ink, CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = cover };
        Grid.SetColumn(rows, 1);
        preview.Children.Add(coverFrame);
        preview.Children.Add(rows);
        var previewCard = Ui.Card(new StackPanel { Spacing = 10, Children = { preview, summary } });

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        actions.Children.Add(blockButton);
        actions.Children.Add(testButton);
        actions.Children.Add(Ui.Button(Tr("Juegos", "Games"), ShowGames));
        actions.Children.Add(Ui.Button(Tr("Abrir carpeta", "Open folder"), session.OpenConfigFolder));
        actions.Children.Add(Ui.Button(Tr("Ver registro", "Open log"), session.OpenLog));
        actions.Children.Add(Ui.Button(Tr("Buscar actualización", "Check for updates"), () => _ = session.CheckUpdatesAsync(reportNothing: true)));

        var options = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 18, Children = { notifications, autostart, autoUpdates } };

        var logFrame = new Border { Background = Ui.Ink, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = logScroll, MinHeight = 120 };
        var footer = Ui.Label(Tr("Cerrar la ventana deja MultiPresence en la bandeja; «Salir» está en el menú del icono.",
            "Closing the window keeps MultiPresence in the tray; Exit is in the icon's menu."), Ui.Muted, 12);

        var top = new StackPanel { Spacing = 12, Children = { Ui.Card(cells), previewCard, banner, actions, options } };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12, Margin = new Thickness(26, 14, 26, 16) };
        Grid.SetRow(logFrame, 1);
        Grid.SetRow(footer, 2);
        body.Children.Add(top);
        body.Children.Add(logFrame);
        body.Children.Add(footer);

        var root = new DockPanel();
        var line = new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(26, 0) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(line);
        root.Children.Add(body);
        return root;
    }

    private static Control Row(string caption, TextBlock value)
    {
        value.HorizontalAlignment = HorizontalAlignment.Right;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        Grid.SetColumn(value, 1);
        row.Children.Add(Ui.Label(caption, Ui.Muted, 12));
        row.Children.Add(value);
        return row;
    }

    private Control BannerContent()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        bannerText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bannerButton, 1);
        grid.Children.Add(bannerText);
        grid.Children.Add(bannerButton);
        return grid;
    }

    private CheckBox Option(string text, Action<bool> changed)
    {
        var box = new CheckBox { Content = text, Foreground = Ui.Text };
        box.IsCheckedChanged += (_, _) =>
        {
            if (!syncing)
            {
                changed(box.IsChecked == true);
            }
        };
        return box;
    }

    //State

    private void Refresh()
    {
        syncing = true;
        notifications.IsChecked = session.Settings.Notifications;
        autostart.IsChecked = Desktop.AutostartEnabled;
        autoUpdates.IsChecked = session.Settings.AutoUpdates;
        syncing = false;

        var game = session.Controller.Game?.GameName;
        var blocked = game is not null && session.IsBlocked(game);
        var unsupported = game is not null && SteamPresenceLauncher.UnsupportedGames.Contains(game);
        var card = PresenceStatus.Card;
        var socket = Session.DiscordSocket();
        var connected = PresenceStatus.Link == DiscordLink.Connected;

        (discordValue.Text, discordValue.Foreground) = connected
            ? (Tr("Conectado", "Connected"), Ui.Green)
            : socket is not null ? (Tr("Abierto", "Running"), Ui.Text) : (Tr("Cerrado", "Closed"), Ui.Red);
        gameValue.Text = game ?? Tr("Ninguno", "None");
        gameValue.Foreground = game is null ? Ui.Muted : Ui.Text;
        (presenceValue.Text, presenceValue.Foreground) = blocked
            ? (Tr("Bloqueada", "Blacklisted"), Ui.Amber)
            : unsupported ? (Tr("No disponible", "Unavailable"), Ui.Amber)
            : card is not null ? (connected ? (Tr("Publicando", "Publishing"), Ui.Green) : (Tr("Esperando", "Waiting"), Ui.Amber))
            : (Tr("Inactiva", "Idle"), Ui.Muted);

        details.Text = card?.Details is { Length: > 0 } text ? text : "—";
        state.Text = card?.State is { Length: > 0 } status ? status : "—";
        elapsed.Text = card?.Since is { } since ? Format(DateTime.UtcNow - since) : "—";
        summary.Text = Summary(game, blocked, unsupported, card is not null, connected, socket is not null);
        ShowCover(card?.ImageUrl);

        blockButton.IsEnabled = game is not null;
        blockButton.Content = blocked ? Tr("Permitir juego", "Whitelist game") : Tr("Bloquear juego", "Blacklist game");
        testButton.IsEnabled = !session.Testing && game is null;

        if (session.OldPresence)
        {
            ShowBanner(Tr("Bloodborne Presence 0.1 sigue instalado y publica lo mismo que MultiPresence.",
                    "Bloodborne Presence 0.1 is still installed and publishes the same card as MultiPresence."),
                Tr("Reemplazar", "Replace"), session.ReplaceOldPresence);
        }
        else if (session.Update is { } update)
        {
            ShowBanner(Tr($"MultiPresence {update.Version} está disponible.", $"MultiPresence {update.Version} is available."),
                Tr("Actualizar", "Update"), () => _ = ApplyUpdateAsync());
        }
        else
        {
            banner.IsVisible = false;
        }

        games?.Refresh();
    }

    private static string Summary(string? game, bool blocked, bool unsupported, bool publishing, bool connected, bool discordRunning)
    {
        if (!discordRunning)
        {
            return Tr("Discord de escritorio no está abierto (la versión web no sirve).", "The Discord desktop app is not running (the web version cannot be used).");
        }

        if (game is null)
        {
            return Tr("Abre un juego compatible: se detecta solo. Valen los de Steam con Proton y Bloodborne (bbport).",
                "Open a supported game and it is detected: Steam games under Proton and Bloodborne (bbport).");
        }

        if (blocked)
        {
            return Tr($"{game} está en tu lista negra.", $"{game} is blacklisted.");
        }

        if (unsupported)
        {
            return Tr($"{game} necesita el host de Steam de Windows.", $"{game} needs the Windows Steam host.");
        }

        return publishing && connected
            ? Tr("Publicado en tu perfil de Discord.", "Showing on your Discord profile.")
            : Tr($"Leyendo {game}…", $"Reading {game}…");
    }

    private static string Format(TimeSpan time) =>
        time < TimeSpan.Zero ? "0:00" : time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private void ShowBanner(string text, string button, Action action)
    {
        bannerText.Text = text;
        bannerButton.Content = button;
        bannerAction = action;
        banner.IsVisible = true;
    }

    private async void ShowCover(string? url)
    {
        if (url == coverUrl)
        {
            return;
        }

        coverUrl = url;
        cover.Source = null;
        if (url is null)
        {
            return;
        }

        try
        {
            var bytes = await Images.GetByteArrayAsync(url);
            if (url == coverUrl)
            {
                using var stream = new MemoryStream(bytes);
                cover.Source = new Bitmap(stream);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            // The preview is decoration: Discord loads the image on its own.
        }
    }

    //Actions

    private void ToggleBlocked()
    {
        if (session.Controller.Game?.GameName is { } game)
        {
            session.SetBlocked(game, !session.IsBlocked(game));
            Refresh();
        }
    }

    private async Task ApplyUpdateAsync()
    {
        bannerButton.IsEnabled = false;
        if (await session.ApplyUpdateAsync())
        {
            restart();
        }

        bannerButton.IsEnabled = true;
    }

    private void ShowGames()
    {
        if (games is null)
        {
            games = new GamesWindow(session) { Icon = Icon };
            games.Closed += (_, _) => games = null;
            games.Show(this);
        }

        games.Activate();
    }

    private void Append(JournalLine line)
    {
        var color = line.Level switch
        {
            JournalLevel.Ok => Ui.Green,
            JournalLevel.Warning => Ui.Amber,
            JournalLevel.Error => Ui.Red,
            JournalLevel.Muted => Ui.Muted,
            _ => Ui.Text
        };
        log.Children.Add(new SelectableTextBlock
        {
            Text = $"{line.Time:HH:mm:ss}  {line.Text}",
            Foreground = color,
            FontFamily = Ui.Mono,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        });
        if (log.Children.Count > 200)
        {
            log.Children.RemoveAt(0);
        }

        Dispatcher.UIThread.Post(logScroll.ScrollToEnd, DispatcherPriority.Background);
    }
}
