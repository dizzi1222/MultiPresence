using MultiPresence.Infrastructure;

namespace MultiPresence.Runtime;

/// <summary>
/// Diablo IV, Overwatch and Temtem: Swarm mirror Steam rich presence through a helper that
/// relies on Windows named events and steam_api64.dll. Not ported: the window says so and
/// never starts them, and this keeps the shared code compiling.
/// </summary>
internal static class SteamPresenceLauncher
{
    /// <summary>The detected games that cannot publish on Linux.</summary>
    public static readonly IReadOnlySet<string> UnsupportedGames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Diablo IV", "Overwatch", "Temtem: Swarm" };

    public static Task LaunchAsync(string processName, uint steamAppId)
    {
        AppLog.Warning($"Steam presence for '{processName}' is not available on Linux.");
        return Task.CompletedTask;
    }
}
