using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Runtime;
using System.Text.Json;

namespace MultiPresence.Presence;

/// <summary>
/// Azur Promilia (JP), launched by Nadare through Wine/Proton: the game process is AzurPromiliaJP.exe.
/// Nothing is read from memory. The card says the game is open, and the Discord application is the
/// "AppId" of its configuration, so it can be set without rebuilding.
/// </summary>
public static class AzurPromilia
{
    private const string GameName = "Azur Promilia (JP)";
    private const string ProcessName = "AzurPromiliaJP";
    private const string ConfigPath = "Assets/Config/Azur Promilia (JP).json";

    private static DiscordRpcClient? discord;
    private static DiscordStatusUpdater? updater;
    private static bool reportedMissingAppId;

    /// <summary>Starts the presence loop, or says why it cannot while the configuration has no AppId.</summary>
    public static Task DoAction()
    {
        var appId = ReadAppId();
        if (appId is null)
        {
            if (!reportedMissingAppId)
            {
                reportedMissingAppId = true;
                AppLog.Warning($"{GameName} is running, but nothing is published: set \"AppId\" in '{ConfigPath}'.");
            }

            return Task.CompletedTask;
        }

        discord = new DiscordRpcClient(appId);
        discord.Initialize();
        updater = new DiscordStatusUpdater(ConfigPath);
        PresenceRuntime.Start(nameof(AzurPromilia), ProcessName, RPC);
        return Task.CompletedTask;
    }

    /// <summary>Publishes the card while the process runs. When it exits, clears the card and detects again.</summary>
    private static Task RPC()
    {
        if (discord is null || updater is null)
        {
            return Task.CompletedTask;
        }

        if (ProcessMonitor.IsRunning(ProcessName))
        {
            PlaceholderHelper.UpdateDiscordStatus(discord, updater, GameName, new Dictionary<string, object>());
            return Task.CompletedTask;
        }

        discord.Deinitialize();
        updater.Dispose();
        PresenceRuntime.RequestDetection();
        return Task.CompletedTask;
    }

    /// <summary>The "AppId" of the configuration; null while it is empty or the file cannot be read.</summary>
    private static string? ReadAppId()
    {
        try
        {
            using var stream = new FileStream(
                Path.GetFullPath(ConfigPath, AppContext.BaseDirectory),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            return document.RootElement.TryGetProperty("AppId", out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString())
                    ? value.GetString()
                    : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // DoAction reports a missing AppId once; the file is read again on every attempt.
            return null;
        }
    }
}
