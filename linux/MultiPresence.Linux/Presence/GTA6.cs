using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace MultiPresence.Presence;

/// <summary>
/// Grand Theft Auto VI running through VIctory-xmem on Linux.
/// The game runs as wine64-preloader (shown as "main") with command line containing "game_scarlett_master.exe".
/// </summary>
public static class GTA6
{
    private const string ConfigPath = "Assets/config/Grand Theft Auto VI.json";
    private const string DefaultApplicationId = "1543790165286387713";

    /// <summary>Health changes often in a fight; Discord only takes a few updates a minute.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private static DiscordRpcClient? discord;
    private static DiscordStatusUpdater? updater;
    private static PresenceThrottle throttle = new(Interval);

    public static void DoAction()
    {
        discord = new DiscordRpcClient(ReadSetting("AppId") ?? DefaultApplicationId);
        discord.Initialize();
        updater = new DiscordStatusUpdater(ConfigPath);
        throttle = new PresenceThrottle(Interval);
        PresenceRuntime.Start(nameof(GTA6), "main", RPC);
    }

    private static async Task RPC()
    {
        var processes = ProcFs.Snapshot().Where(static p =>
            p.Name.Equals("main", StringComparison.OrdinalIgnoreCase) &&
            p.CommandLine.Any(static arg => arg.Contains("game_scarlett_master", StringComparison.OrdinalIgnoreCase))
        ).ToArray();

        if (processes.Length == 0)
        {
            discord?.Deinitialize();
            updater?.Dispose();
            PresenceRuntime.RequestDetection();
            return;
        }

        var game = processes.First();
        var card = Describe(game.Pid);
        if (throttle.Allows(card.Key, Environment.TickCount64))
        {
            PlaceholderHelper.UpdateDiscordStatus(discord, updater, "Grand Theft Auto VI", card.Placeholders, card.Template);
        }
    }

    private static (string Template, Dictionary<string, object> Placeholders, string Key) Describe(int pid)
    {
        var values = new Dictionary<string, object>
        {
            ["edition"] = "VIctory xmem",
            ["state"] = "In Game"
        };

        return ("Default", values, $"Default|VIctory xmem");
    }

    private static string? ReadSetting(string property)
    {
        try
        {
            var path = Path.GetFullPath(ConfigPath, AppContext.BaseDirectory);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty(property, out var value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warning("Could not read the GTA VI configuration.", exception);
            return null;
        }
    }
}
