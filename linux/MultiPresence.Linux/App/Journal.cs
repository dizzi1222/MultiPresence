using MultiPresence.Infrastructure;

namespace MultiPresence.App;

internal enum JournalLevel
{
    Info,
    Ok,
    Warning,
    Error,
    Muted
}

internal sealed record JournalLine(DateTime Time, string Text, JournalLevel Level);

/// <summary>The log panel of the window, also written to the shared log file.</summary>
internal static class Journal
{
    private const int Capacity = 200;
    private static readonly Lock Sync = new();
    private static readonly List<JournalLine> Lines = [];

    public static event Action<JournalLine>? Added;

    public static void Write(string text, JournalLevel level = JournalLevel.Info)
    {
        var line = new JournalLine(DateTime.Now, text, level);
        lock (Sync)
        {
            Lines.Add(line);
            if (Lines.Count > Capacity)
            {
                Lines.RemoveAt(0);
            }
        }

        AppLog.Information(text);
        Added?.Invoke(line);
    }

    public static IReadOnlyList<JournalLine> History()
    {
        lock (Sync)
        {
            return [.. Lines];
        }
    }
}
