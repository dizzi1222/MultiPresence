using DiscordRPC;
using MultiPresence.Infrastructure;

namespace MultiPresence.Platform;

/// <summary>What the card on Discord says right now, as last sent.</summary>
internal sealed record PresenceCard(string Details, string State, string? ImageUrl, string? ImageText, DateTime? Since);

internal enum DiscordLink
{
    Idle,
    Connecting,
    Connected,
    Failed
}

/// <summary>The live state the window shows. Integrations feed it through DiscordRpcClient.</summary>
internal static class PresenceStatus
{
    private static readonly Lock Sync = new();
    private static readonly List<DiscordRpcClient> Clients = [];

    public static event Action? Changed;

    public static DiscordLink Link { get; private set; }
    public static PresenceCard? Card { get; private set; }
    public static DiscordRpcClient? Owner { get; private set; }

    public static void Register(DiscordRpcClient client)
    {
        lock (Sync)
        {
            Clients.Add(client);
        }
    }

    public static void SetLink(DiscordLink link)
    {
        if (Link != link)
        {
            Link = link;
            Changed?.Invoke();
        }
    }

    public static void Published(DiscordRpcClient client, RichPresence presence)
    {
        var image = presence.Assets?.LargeImageKey;
        var card = new PresenceCard(
            presence.Details ?? string.Empty,
            presence.State ?? string.Empty,
            Uri.TryCreate(image, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? image : null,
            presence.Assets?.LargeImageText,
            presence.Timestamps?.Start);
        Owner = client;
        if (card != Card)
        {
            Card = card;
            AppLog.Information("Presence published.", new { card.Details, card.State });
            Changed?.Invoke();
        }
    }

    public static void Released(DiscordRpcClient client)
    {
        lock (Sync)
        {
            Clients.Remove(client);
        }

        if (ReferenceEquals(Owner, client))
        {
            Owner = null;
            Card = null;
            Link = DiscordLink.Idle;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Takes every card down. Cancelling a presence loop leaves its client connected, so
    /// blocking a game or quitting has to close them.
    /// </summary>
    public static void ClearAll()
    {
        DiscordRpcClient[] clients;
        lock (Sync)
        {
            clients = [.. Clients];
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }
}
