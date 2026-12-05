using System.Text.RegularExpressions;

namespace MultiPresence.Platform;

/// <summary>
/// Window titles through xprop. Wine windows are X11 (XWayland included) and carry their
/// Linux pid. Only Cemu and two games with a generic "game.exe" need titles.
/// </summary>
internal static partial class WindowTitles
{
    public static string For(int pid)
    {
        var list = Run("-root", "_NET_CLIENT_LIST");
        foreach (Match window in WindowId().Matches(list))
        {
            var properties = Run("-id", window.Value, "_NET_WM_PID", "_NET_WM_NAME", "WM_NAME");
            var owner = OwnerPid().Match(properties);
            if (owner.Success && owner.Groups[1].Value == pid.ToString())
            {
                var title = Title().Match(properties);
                if (title.Success)
                {
                    return title.Groups[1].Value.Replace("\\\"", "\"");
                }
            }
        }

        return string.Empty;
    }

    private static string Run(params string[] arguments)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("xprop")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = System.Diagnostics.Process.Start(start);
            if (process is null)
            {
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            return output;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    [GeneratedRegex(@"0x[0-9a-fA-F]+")]
    private static partial Regex WindowId();

    [GeneratedRegex(@"_NET_WM_PID\(CARDINAL\) = (\d+)")]
    private static partial Regex OwnerPid();

    [GeneratedRegex("""(?:_NET_WM_NAME|WM_NAME)\([A-Z0-9_]+\) = "((?:\\.|[^"\\])*)"$""", RegexOptions.Multiline)]
    private static partial Regex Title();
}
