using MultiPresence.Infrastructure;
using System.Security.Cryptography;

namespace MultiPresence.App;

/// <summary>
/// One folder for everything, like the Atlas updater's: ~/.local/share/MultiPresence holds
/// app/ (the installed AppImage), Assets/Config (the editable templates), Logs and settings.
/// </summary>
internal static class Paths
{
    public static string DataHome => XdgDirectory("XDG_DATA_HOME", ".local/share");

    public static string ConfigHome => XdgDirectory("XDG_CONFIG_HOME", ".config");

    public static string Root => Path.Combine(DataHome, "MultiPresence");

    public static string ConfigFolder => Path.Combine(Root, "Assets", "Config");

    /// <summary>
    /// Points the shared code's relative "Assets/..." paths at the data folder, since an
    /// AppImage is read-only, and writes the missing templates.
    /// </summary>
    public static void Prepare()
    {
        Directory.CreateDirectory(ConfigFolder);

        // Windows ignores case, and the integrations ask for both Assets/config and Assets/Config.
        var lowercase = Path.Combine(Root, "Assets", "config");
        if (!Directory.Exists(lowercase))
        {
            Directory.CreateSymbolicLink(lowercase, "Config");
        }

        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Root + Path.DirectorySeparatorChar);
        Directory.SetCurrentDirectory(Root);
        RemoveOutdatedTemplates();
        ConfigurationDefaults.CreateMissingFiles(Root);
    }

    /// <summary>
    /// Templates are only written when missing, so a default that gained states is replaced
    /// here, and only if the player never edited it (same bytes as shipped before).
    /// </summary>
    private static void RemoveOutdatedTemplates()
    {
        var bloodborne = Path.Combine(ConfigFolder, "Bloodborne.json");
        if (File.Exists(bloodborne) &&
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(bloodborne))) == Bloodborne100)
        {
            File.Delete(bloodborne);
        }
    }

    /// <summary>The Bloodborne.json of 1.0.0, before it read the game.</summary>
    private const string Bloodborne100 = "75202b9496f7a9779488f115e9916b0fea5e2d01d80f57752e1963dca5a926e8";

    private static string XdgDirectory(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value)
            ? value
            : Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/", fallback);
    }
}
