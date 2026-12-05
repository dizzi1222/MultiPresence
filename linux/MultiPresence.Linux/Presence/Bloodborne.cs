using MultiPresence.Infrastructure;
using MultiPresence.Platform;
using MultiPresence.Runtime;
using System.Globalization;
using System.Text.Json;

namespace MultiPresence.Presence;

/// <summary>
/// Bloodborne through bbport, which is native on Linux: bb-probe is the game and
/// bbport_launcher.py its launcher. Replaces the Windows BB.cs. In the game it reads the area,
/// health, level and boss fight (see BloodborneMemory); the edition (Hunter's Atlas or the
/// official build) comes from the BBPORT_EDITION and BB_DATA_DIR that the menu entries set.
/// </summary>
public static class BB
{
    private const string ConfigPath = "Assets/config/Bloodborne.json";
    private const string GameProcess = "bb-probe";
    private const string DefaultApplicationId = "1559032305669115985";
    private const string AtlasEdition = "atlas";
    private const string OfficialEdition = "oficial";

    /// <summary>Health changes often in a fight; Discord only takes a few updates a minute.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private static DiscordRpcClient? discord;
    private static DiscordStatusUpdater? updater;
    private static PresenceThrottle throttle = new(Interval);
    private static int readablePid;
    private static int warnedPid;

    public static void DoAction()
    {
        discord = new DiscordRpcClient(ReadSetting("AppId") ?? DefaultApplicationId);
        discord.Initialize();
        updater = new DiscordStatusUpdater(ConfigPath);
        throttle = new PresenceThrottle(Interval);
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
        var (readable, status) = game is null ? (false, null) : ReadGame(game.Pid);
        var card = Describe(game is not null, readable, status, ReadSetting("Editions", edition) ?? edition);
        if (throttle.Allows(card.Key, Environment.TickCount64))
        {
            PlaceholderHelper.UpdateDiscordStatus(discord, updater, "Bloodborne", card.Placeholders, card.Template);
        }
    }

    /// <summary>Whether the game can be read (a 1.09 image) and, if so, what it says.</summary>
    internal static (bool Readable, BloodborneStatus? Status) ReadGame(int pid)
    {
        bool Read(ulong address, Span<byte> destination) => ProcessMemory.TryRead(pid, address, destination);

        if (pid != readablePid)
        {
            // Only success is remembered: the image is not there while the game is booting.
            if (!BloodborneMemory.IsSupported(Read))
            {
                if (pid != warnedPid)
                {
                    warnedPid = pid;
                    AppLog.Information("Bloodborne's memory is not readable as 1.09 (yet); showing the basic card.");
                }

                return (false, null);
            }

            readablePid = pid;
        }

        return (true, BloodborneMemory.Read(Read));
    }

    /// <summary>
    /// The template state of Bloodborne.json to render and its placeholders. The key holds what
    /// should be published at once; health and echoes alone wait for the interval.
    /// </summary>
    internal static (string Template, Dictionary<string, object> Placeholders, string Key) Describe(
        bool inGame, bool readable, BloodborneStatus? status, string edition)
    {
        var values = new Dictionary<string, object>
        {
            ["edition"] = edition,
            ["state"] = inGame ? "In Game" : "At Launcher"
        };
        var template = !inGame ? "Launcher" : !readable ? "InGame" : status is null ? "Menu" : "Default";
        if (status is null)
        {
            return (template, values, $"{template}|{edition}");
        }

        var area = BloodborneNames.Area(status.Map) ?? "Bloodborne";
        values["area"] = area;
        values["hp"] = status.Hp;
        values["maxhp"] = status.MaxHp;
        values["level"] = status.Level;
        values["echoes"] = status.Echoes.ToString("N0", CultureInfo.InvariantCulture);
        values["insight"] = status.Insight;
        var boss = string.Empty;
        if (status.Boss > 0)
        {
            template = "Boss";
            boss = BloodborneNames.Boss(status.Boss) ?? "a foe";
        }

        values["boss"] = boss;
        return (template, values, $"{template}|{edition}|{area}|{boss}|{status.Level}|{status.Hp == 0}");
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

/// <summary>Lets a change of place or boss through at once and other changes every interval.</summary>
internal sealed class PresenceThrottle(TimeSpan interval)
{
    private string? lastKey;
    private long lastSent;

    public bool Allows(string key, long milliseconds)
    {
        if (key == lastKey && milliseconds - lastSent < interval.TotalMilliseconds)
        {
            return false;
        }

        lastKey = key;
        lastSent = milliseconds;
        return true;
    }
}
