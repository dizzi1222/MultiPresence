using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MultiPresence.App;

/// <summary>The palette and building blocks of the Atlas updater's dark, gold-trimmed window.</summary>
internal static class Ui
{
    public static readonly IBrush Background = Brush.Parse("#0f0d0b");
    public static readonly IBrush Panel = Brush.Parse("#191512");
    public static readonly IBrush PanelButton = Brush.Parse("#211b15");
    public static readonly IBrush Ink = Brush.Parse("#0a0807");
    public static readonly IBrush Gold = Brush.Parse("#c9a35a");
    public static readonly IBrush Text = Brush.Parse("#e9dfcc");
    public static readonly IBrush Muted = Brush.Parse("#9a8a74");
    public static readonly IBrush Green = Brush.Parse("#8bbd6e");
    public static readonly IBrush Amber = Brush.Parse("#d9a94e");
    public static readonly IBrush Red = Brush.Parse("#d0735f");
    public static readonly IBrush Line = Brush.Parse("#32271b");

    public static readonly FontFamily Serif = new("Georgia, DejaVu Serif, Noto Serif, serif");
    public static readonly FontFamily Mono = new("JetBrains Mono, DejaVu Sans Mono, Noto Sans Mono, monospace");

    public static TextBlock Label(string text, IBrush? color = null, double size = 13) => new()
    {
        Text = text,
        Foreground = color ?? Text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap
    };

    public static Border Card(Control child) => new()
    {
        Background = Panel,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(16, 12),
        Child = child
    };

    public static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Background = primary ? Gold : PanelButton,
            Foreground = primary ? Ink : Text,
            BorderBrush = Line,
            BorderThickness = new Thickness(primary ? 0 : 1),
            FontWeight = primary ? FontWeight.Bold : FontWeight.Normal,
            Padding = new Thickness(14, 7)
        };
        button.Click += (_, _) => click();
        return button;
    }
}
