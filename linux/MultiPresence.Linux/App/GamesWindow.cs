using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MultiPresence.Runtime;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>Every integration, searchable; unticking one blacklists it.</summary>
internal sealed class GamesWindow : Window
{
    private readonly Session session;
    private readonly TextBox search = new();
    private readonly StackPanel list = new() { Spacing = 2 };
    private readonly Dictionary<string, CheckBox> boxes = new(StringComparer.OrdinalIgnoreCase);
    private bool syncing;

    public GamesWindow(Session session)
    {
        this.session = session;
        Title = Tr("MultiPresence — Juegos", "MultiPresence — Games");
        Width = 520;
        Height = 640;
        Background = Ui.Background;

        var games = GameIntegrationRegistry.SupportedGames.OrderBy(static game => game, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var game in games)
        {
            var unsupported = SteamPresenceLauncher.UnsupportedGames.Contains(game);
            var box = new CheckBox
            {
                Content = unsupported ? $"{game}  ·  {Tr("no disponible en Linux", "not available on Linux")}" : game,
                Foreground = unsupported ? Ui.Muted : Ui.Text,
                IsEnabled = !unsupported
            };
            box.IsCheckedChanged += (_, _) =>
            {
                if (!syncing)
                {
                    session.SetBlocked(game, box.IsChecked != true);
                }
            };
            boxes[game] = box;
            list.Children.Add(box);
        }

        search.TextChanged += (_, _) =>
        {
            var text = search.Text?.Trim() ?? string.Empty;
            foreach (var (game, box) in boxes)
            {
                box.IsVisible = game.Contains(text, StringComparison.OrdinalIgnoreCase);
            }
        };

        var supported = games.Length - games.Count(SteamPresenceLauncher.UnsupportedGames.Contains);
        var header = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(18, 16, 18, 8),
            Children =
            {
                Ui.Label(Tr($"{supported} juegos. Desmarca uno para no publicarlo.", $"{supported} games. Untick one to never publish it."), Ui.Muted),
                search
            }
        };
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(new ScrollViewer { Content = list, Padding = new Thickness(18, 0, 18, 12), HorizontalAlignment = HorizontalAlignment.Stretch });
        Content = root;
        Refresh();
    }

    public void Refresh()
    {
        syncing = true;
        foreach (var (game, box) in boxes)
        {
            box.IsChecked = box.IsEnabled && !session.IsBlocked(game);
        }

        syncing = false;
    }
}
