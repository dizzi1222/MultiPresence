using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using System.Text.Json;

namespace MultiPresence.Presence;

/// <summary>
/// Bloodborne through bbport, which is native on Linux: bb-probe is the game and
/// bbport_launcher.py its launcher. Replaces the Windows BB.cs, which tells them apart by
/// reading guest memory, and adds the edition (Hunter's Atlas or the official build) from the
/// BBPORT_EDITION and BB_DATA_DIR that the menu entries set.
/// </summary>
public static class BB
{
    private const string ConfigPath = "Assets/config/Bloodborne.json";
    private const string GameProcess = "bb-probe";
    private const string DefaultApplicationId = "1559032305669115985";
    private const string AtlasEdition = "atlas";
    private const string OfficialEdition = "oficial";

    private static DiscordRpcClient? discord;
    private static DiscordStatusUpdater? updater;

    public static void DoAction()
    {
        discord = new DiscordRpcClient(ReadSetting("AppId") ?? DefaultApplicationId);
        discord.Initialize();
        updater = new DiscordStatusUpdater(ConfigPath);
        PresenceRuntime.Start(nameof(BB), ProcFs.BbportAlias, RPC);
    }

    private static async Task RPC()
    {
        var processes = ProcFs.Snapshot().Where(static process => process.Matches(ProcFs.BbportAlias)).ToArray();
        if (processes.Length == 0)
        {
            discord?.Deinitialize();
            updater?.Dispose();
            PresenceRuntime.RequestDetection();
            return;
        }

        var game = processes.FirstOrDefault(static process =>
            process.Name.Equals(GameProcess, StringComparison.OrdinalIgnoreCase));
        var edition = EditionOf(game ?? processes[0]);
        var placeholders = new Dictionary<string, object>
        {
            ["state"] = game is null ? "At Launcher" : "In Game",
            ["edition"] = ReadSetting("Editions", edition) ?? edition
        };
        PlaceholderHelper.UpdateDiscordStatus(discord, updater, "Bloodborne", placeholders);
    }

    /// <summary>The environment of the process, or of the closest parent that still has it.</summary>
    private static string EditionOf(ProcessInfo process)
    {
        var pid = process.Pid;
        for (var depth = 0; depth < 8 && pid > 1; depth++, pid = ProcFs.ParentOf(pid))
        {
            var variables = ProcFs.EnvironmentOf(pid);
            if (EditionFrom(variables.GetValueOrDefault("BBPORT_EDITION"), variables.GetValueOrDefault("BB_DATA_DIR")) is { } edition)
            {
                return edition;
            }
        }

        // bb-probe gets paths inside the data folder as arguments.
        return process.CommandLine.Select(static argument => EditionFrom(null, argument))
            .FirstOrDefault(static edition => edition is not null) ?? AtlasEdition;
    }

    /// <summary>Atlas keeps its data in ".../bbport-atlas" and the official build in ".../bbport".</summary>
    internal static string? EditionFrom(string? variable, string? path)
    {
        if (!string.IsNullOrWhiteSpace(variable))
        {
            return variable;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var folders = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (folders.Contains("bbport-atlas"))
        {
            return AtlasEdition;
        }

        return folders.Contains("bbport") && folders.Contains("share") ? OfficialEdition : null;
    }

    /// <summary>A string of Bloodborne.json outside "Games": AppId or an edition label.</summary>
    private static string? ReadSetting(string property, string? child = null)
    {
        try
        {
            var path = Path.GetFullPath(ConfigPath, AppContext.BaseDirectory);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty(property, out var value) ||
                (child is not null && (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(child, out value))))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warning("Could not read the Bloodborne configuration.", exception);
            return null;
        }
    }
}
