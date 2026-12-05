using MultiPresence.Infrastructure;
using System.Text.Json;

namespace MultiPresence.App;

/// <summary>The Windows menu checkboxes that are not a file on disk (autostart is one).</summary>
internal sealed class Settings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public bool Notifications { get; set; } = true;

    public bool AutoUpdates { get; set; } = true;

    private static string FilePath => Path.Combine(Paths.Root, "settings.json");

    public static Settings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings()
                : new Settings();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warning("Could not read the settings; using the defaults.", exception);
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("Could not save the settings.", exception);
        }
    }
}
