using System.Text;
using static MultiPresence.App.Strings;

namespace MultiPresence.App;

/// <summary>
/// Installation as the Atlas updater does it: the program copies itself into its data folder,
/// writes its entry in the applications menu and keeps entries the player hid. "Launch with
/// Windows" becomes an XDG autostart entry.
/// </summary>
internal static class Desktop
{
    private const string EntryName = "multipresence.desktop";
    private const string OldName = "bloodborne-presence";

    public static string InstalledAppImage => Path.Combine(Paths.Root, "app", "MultiPresence.AppImage");

    public static string MenuEntry => Path.Combine(Paths.DataHome, "applications", EntryName);

    public static string AutostartEntry => Path.Combine(Paths.ConfigHome, "autostart", EntryName);

    private static string IconPath => Path.Combine(Paths.DataHome, "icons", "hicolor", "256x256", "apps", "multipresence.png");

    /// <summary>The AppImage that is running, or null in a development build.</summary>
    public static string? RunningAppImage
    {
        get
        {
            var path = Environment.GetEnvironmentVariable("APPIMAGE");
            return !string.IsNullOrEmpty(path) && File.Exists(path) ? Path.GetFullPath(path) : null;
        }
    }

    public static bool IsInstalled => File.Exists(InstalledAppImage) && File.Exists(MenuEntry);

    public static bool AutostartEnabled => File.Exists(AutostartEntry);

    /// <summary>
    /// Copies the running AppImage into place (only when it is a different file) and writes the
    /// icon and menu entry. Returns false outside an AppImage.
    /// </summary>
    public static bool Install()
    {
        var running = RunningAppImage;
        if (running is null)
        {
            return false;
        }

        if (running != InstalledAppImage && !SameContent(running, InstalledAppImage))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(InstalledAppImage)!);
            var temporary = InstalledAppImage + ".new";
            File.Copy(running, temporary, overwrite: true);
            File.SetUnixFileMode(temporary, (UnixFileMode)0b111_101_101);
            File.Move(temporary, InstalledAppImage, overwrite: true);
        }

        var appDirectory = Environment.GetEnvironmentVariable("APPDIR");
        var icon = appDirectory is null ? null : Path.Combine(appDirectory, "multipresence.png");
        if (icon is not null && File.Exists(icon))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IconPath)!);
            File.Copy(icon, IconPath, overwrite: true);
        }

        WriteEntry(MenuEntry, Entry($"{Quote(InstalledAppImage)}"));
        if (AutostartEnabled)
        {
            WriteEntry(AutostartEntry, Entry($"{Quote(InstalledAppImage)} --minimized"));
        }

        return true;
    }

    public static void SetAutostart(bool enabled)
    {
        if (!enabled)
        {
            Remove(AutostartEntry);
            return;
        }

        var program = File.Exists(InstalledAppImage) ? InstalledAppImage : RunningAppImage ?? Environment.ProcessPath!;
        WriteEntry(AutostartEntry, Entry($"{Quote(program)} --minimized"));
    }

    public static void Uninstall()
    {
        foreach (var path in new[] { AutostartEntry, MenuEntry, IconPath, InstalledAppImage })
        {
            Remove(path);
        }
    }

    //The first Linux build, a Bloodborne-only background script, publishes the same card

    private static string OldAutostart => Path.Combine(Paths.ConfigHome, "autostart", OldName + ".desktop");

    private static string OldMenuEntry => Path.Combine(Paths.DataHome, "applications", OldName + ".desktop");

    private static string OldIcon => Path.Combine(Paths.DataHome, "icons", "hicolor", "256x256", "apps", OldName + ".png");

    private static string OldBinary => Path.Combine(
        Environment.GetEnvironmentVariable("HOME") ?? "/", ".local", "bin", OldName + ".AppImage");

    public static bool OldPresenceFound =>
        File.Exists(OldAutostart) || File.Exists(OldBinary) || OldProcesses().Count > 0;

    /// <summary>
    /// Stops and removes Bloodborne Presence. Its autostart becomes this program's, so a
    /// player who had it starting with the session keeps that.
    /// </summary>
    public static string ReplaceOldPresence()
    {
        var startedWithSession = File.Exists(OldAutostart);
        foreach (var pid in OldProcesses())
        {
            try
            {
                System.Diagnostics.Process.GetProcessById(pid).Kill();
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }
        }

        foreach (var path in new[] { OldAutostart, OldMenuEntry, OldIcon, OldBinary })
        {
            Remove(path);
        }

        if (startedWithSession)
        {
            SetAutostart(true);
        }

        return startedWithSession
            ? Tr("Bloodborne Presence 0.1 reemplazado; MultiPresence arrancará con la sesión como él.",
                "Bloodborne Presence 0.1 replaced; MultiPresence will start with the session as it did.")
            : Tr("Bloodborne Presence 0.1 reemplazado.", "Bloodborne Presence 0.1 replaced.");
    }

    private static List<int> OldProcesses() =>
        MultiPresence.Platform.ProcFs.Snapshot()
            .Where(static process => process.CommandLine.Any(static argument =>
                argument.EndsWith("bloodborne_presence.py", StringComparison.Ordinal) ||
                argument.EndsWith(OldName + ".AppImage", StringComparison.Ordinal)))
            .Select(static process => process.Pid)
            .ToList();

    /// <summary>File.Delete throws when the folder is missing, which here just means done.</summary>
    private static void Remove(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    //Desktop entry format

    private static string Entry(string command) =>
        "[Desktop Entry]\n" +
        "Type=Application\n" +
        "Name=MultiPresence\n" +
        $"Comment={Tr("Discord Rich Presence para tus juegos", "Discord Rich Presence for your games")}\n" +
        $"Exec={command}\n" +
        $"Icon={(File.Exists(IconPath) ? "multipresence" : "applications-games")}\n" +
        "Categories=Game;Utility;\n" +
        "Terminal=false\n" +
        "StartupWMClass=MultiPresence\n";

    /// <summary>Quotes a path for Exec= as the desktop entry specification asks.</summary>
    internal static string Quote(string path)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in path)
        {
            if (character is '"' or '`' or '$' or '\\')
            {
                quoted.Append('\\');
            }

            quoted.Append(character);
        }

        return quoted.Append('"').ToString().Replace("%", "%%");
    }

    /// <summary>
    /// Rewrites an entry. What the player set survives: NoDisplay=true and Hidden=true, and the desktop
    /// actions they added (Actions= and each [Desktop Action] group). The rest is generated.
    /// </summary>
    internal static void WriteEntry(string path, string content)
    {
        var (entry, actions) = PlayerLines(File.Exists(path) ? File.ReadAllLines(path) : []);
        var text = content + string.Concat(entry.Select(static line => line + "\n"));
        if (actions.Count > 0)
        {
            text += "\n" + string.Concat(actions.Select(static line => line + "\n"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>
    /// The lines of an existing entry that the player set: NoDisplay=true, Hidden=true and Actions= from
    /// [Desktop Entry], and every line of each [Desktop Action] group, its header included.
    /// </summary>
    internal static (List<string> Entry, List<string> Actions) PlayerLines(IEnumerable<string> lines)
    {
        var entry = new List<string>();
        var actions = new List<string>();
        var group = string.Empty;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                group = line;
                if (line.StartsWith("[Desktop Action ", StringComparison.Ordinal))
                {
                    actions.Add(line);
                }
            }
            else if (group == "[Desktop Entry]")
            {
                if (line.Equals("NoDisplay=true", StringComparison.OrdinalIgnoreCase) ||
                    line.Equals("Hidden=true", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Actions=", StringComparison.OrdinalIgnoreCase))
                {
                    entry.Add(line);
                }
            }
            else if (group.StartsWith("[Desktop Action ", StringComparison.Ordinal) && line.Length > 0)
            {
                actions.Add(line);
            }
        }

        return (entry, actions);
    }

    private static bool SameContent(string first, string second)
    {
        if (!File.Exists(second) || new FileInfo(first).Length != new FileInfo(second).Length)
        {
            return false;
        }

        using var left = File.OpenRead(first);
        using var right = File.OpenRead(second);
        return System.Security.Cryptography.SHA256.HashData(left)
            .AsSpan()
            .SequenceEqual(System.Security.Cryptography.SHA256.HashData(right));
    }
}
