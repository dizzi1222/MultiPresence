using MultiPresence.Infrastructure;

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
        ConfigurationDefaults.CreateMissingFiles(Root);
    }

    private static string XdgDirectory(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value)
            ? value
            : Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/", fallback);
    }
}
