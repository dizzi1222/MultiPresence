namespace MultiPresence.App;

/// <summary>
/// Spanish / English, as in the Hunter's Atlas updater: the session locale decides, and
/// MULTIPRESENCE_LANG=es|en overrides it. Texts are written in place as Tr("es", "en").
/// </summary>
internal static class Strings
{
    private static readonly bool Spanish = IsSpanish();

    public static string Tr(string spanish, string english) => Spanish ? spanish : english;

    private static bool IsSpanish()
    {
        foreach (var name in new[] { "MULTIPRESENCE_LANG", "LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE" })
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                return value.StartsWith("es", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }
}
