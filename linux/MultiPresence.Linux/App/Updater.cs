using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiPresence.App;

internal sealed record LinuxRelease(Version Version, Uri AppImage, Uri Checksums, string Page);

/// <summary>
/// Updates for the Linux build: releases tagged linux-vX.Y.Z, kept apart from the dated tags
/// the Windows updater reads. The download is checked against SHA256SUMS.txt.
/// </summary>
internal static class Updater
{
    private const string Repository = "dizzi1222/MultiPresence";
    private const string TagPrefix = "linux-v";
    private const string AssetName = "MultiPresence-x86_64.AppImage";
    private const string ChecksumsName = "SHA256SUMS.txt";

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, version.Build)
        : new Version(0, 0, 0);

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MultiPresence", Current.ToString()));
        return client;
    }

    /// <summary>The newest Linux release above the running version, if any.</summary>
    public static async Task<LinuxRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        using var client = CreateClient(TimeSpan.FromSeconds(15));
        await using var stream = await client.GetStreamAsync(
            $"https://api.github.com/repos/{Repository}/releases?per_page=30", cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return Newest(document.RootElement, Current);
    }

    internal static LinuxRelease? Newest(JsonElement releases, Version current)
    {
        LinuxRelease? best = null;
        foreach (var release in releases.EnumerateArray())
        {
            var tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
            if (release.GetProperty("draft").GetBoolean() ||
                !tag.StartsWith(TagPrefix, StringComparison.Ordinal) ||
                !Version.TryParse(tag[TagPrefix.Length..], out var version) ||
                version <= current || (best is not null && version <= best.Version))
            {
                continue;
            }

            Uri? appImage = null;
            Uri? checksums = null;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
                appImage = name == AssetName ? url : appImage;
                checksums = name == ChecksumsName ? url : checksums;
            }

            if (appImage is not null && checksums is not null)
            {
                best = new LinuxRelease(version, appImage, checksums, release.GetProperty("html_url").GetString()!);
            }
        }

        return best;
    }

    /// <summary>Downloads, verifies and replaces an AppImage file in place.</summary>
    public static async Task InstallAsync(LinuxRelease release, string target, CancellationToken cancellationToken)
    {
        using var client = CreateClient(TimeSpan.FromMinutes(10));
        var sums = await client.GetStringAsync(release.Checksums, cancellationToken).ConfigureAwait(false);
        var expected = ChecksumFor(sums, AssetName)
            ?? throw new InvalidDataException($"{ChecksumsName} does not list {AssetName}.");

        var temporary = target + ".download";
        try
        {
            await using (var source = await client.GetStreamAsync(release.AppImage, cancellationToken).ConfigureAwait(false))
            await using (var destination = File.Create(temporary))
            {
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            await using (var downloaded = File.OpenRead(temporary))
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, cancellationToken).ConfigureAwait(false));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The download does not match its SHA-256.");
                }
            }

            File.SetUnixFileMode(temporary, (UnixFileMode)0b111_101_101);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static string? ChecksumFor(string sums, string name) =>
        sums.Split('\n')
            .Select(static line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == name)
            .Select(static parts => parts[0])
            .FirstOrDefault();
}
