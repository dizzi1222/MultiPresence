using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using System.Text.Json;

namespace MultiPresence.Presence;

/// <summary>
/// Grand Theft Auto VI running through VIctory xmem on Linux. Wine names that process after
/// victory.exe and the game is only an argument, so ProcFs reports it under the game's own
/// name (<see cref="ProcFs.GtaAlias"/>): detection, the presence loop and this class all find it
/// the same way. Looking for another name here ends the loop the moment it starts.
/// </summary>
public static class GTA6
{
    private const string ConfigPath = "Assets/config/Grand Theft Auto VI.json";
    private const string DefaultApplicationId = "1578911335746506772";

    /// <summary>Discord only takes a few updates a minute.</summary>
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

        // The timer counts the real play time, even when MultiPresence was opened after the game.
        if (Find() is { } game && ProcFs.StartedAt(game.StartTicks) is { } started)
        {
            PlaceholderHelper._startTimestamp = new Timestamps(started);
        }

        PresenceRuntime.Start(nameof(GTA6), ProcFs.GtaAlias, RPC);
    }

    private static async Task RPC()
    {
        if (Find() is null)
        {
            discord?.Deinitialize();
            updater?.Dispose();
            PresenceRuntime.RequestDetection();
            return;
        }

        var card = Describe();
        if (throttle.Allows(card.Key, Environment.TickCount64))
        {
            PlaceholderHelper.UpdateDiscordStatus(discord, updater, "Grand Theft Auto VI", card.Placeholders, card.Template);
        }
    }

    private static ProcessInfo? Find() =>
        ProcFs.Snapshot().FirstOrDefault(static process => process.Matches(ProcFs.GtaAlias));

    /// <summary>
    /// Nothing reads the game's memory yet, so the card only says what is known: it is running,
    /// and through what. The template (Assets/Config) can use any of these placeholders.
    /// </summary>
    private static (string Template, Dictionary<string, object> Placeholders, string Key) Describe()
    {
        var values = new Dictionary<string, object>
        {
            ["edition"] = "VIctory xmem",
            ["state"] = "In Game · VIctory xmem"
        };

        return ("Default", values, "Default");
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
