using System.Reflection.PortableExecutable;
using System.Text;

namespace MultiPresence;

/// <summary>
/// The version strings of a Windows executable. .NET only reads them from managed assemblies
/// on Linux, and one integration picks its offsets by the game's ProductVersion.
/// </summary>
public sealed class PeVersionInfo
{
    private PeVersionInfo(string? productVersion) => ProductVersion = productVersion;

    public string? ProductVersion { get; }

    internal static PeVersionInfo Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new PEReader(stream);
            var section = reader.PEHeaders.SectionHeaders.FirstOrDefault(static header => header.Name == ".rsrc");
            if (section.SizeOfRawData <= 0 || section.SizeOfRawData > 64 * 1024 * 1024)
            {
                return new PeVersionInfo(null);
            }

            var bytes = new byte[section.SizeOfRawData];
            stream.Position = section.PointerToRawData;
            stream.ReadExactly(bytes);
            return new PeVersionInfo(FindString(bytes, "ProductVersion"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return new PeVersionInfo(null);
        }
    }

    /// <summary>
    /// A String entry of VS_VERSIONINFO: the UTF-16 key, a terminator, padding to four bytes
    /// and the UTF-16 value.
    /// </summary>
    internal static string? FindString(ReadOnlySpan<byte> resources, string key)
    {
        var needle = Encoding.Unicode.GetBytes(key + "\0");
        var found = resources.IndexOf(needle);
        if (found < 0)
        {
            return null;
        }

        var position = found + needle.Length;
        while (position + 1 < resources.Length && resources[position] == 0 && resources[position + 1] == 0)
        {
            position += 2;
        }

        var end = position;
        while (end + 1 < resources.Length && (resources[end] != 0 || resources[end + 1] != 0))
        {
            end += 2;
        }

        var value = Encoding.Unicode.GetString(resources[position..Math.Min(end, resources.Length)]).Trim();
        return value.Length == 0 ? null : value;
    }
}
