using DiscordRPC;
using MultiPresence.Infrastructure;
using MultiPresence.Platform;

namespace MultiPresence;

/// <summary>
/// The client the integrations create. It wraps the DiscordRPC one (same Unix socket support
/// and automatic reconnection) and records what is sent, so the window can show it.
/// </summary>
public sealed class DiscordRpcClient : IDisposable
{
    private readonly DiscordRPC.DiscordRpcClient client;
    private bool disposed;

    public DiscordRpcClient(string applicationID)
    {
        client = new DiscordRPC.DiscordRpcClient(applicationID);
        client.OnReady += (_, _) => PresenceStatus.SetLink(DiscordLink.Connected);
        client.OnConnectionFailed += (_, _) => PresenceStatus.SetLink(DiscordLink.Failed);
        client.OnClose += (_, _) => PresenceStatus.SetLink(DiscordLink.Connecting);
        client.OnError += (_, message) => AppLog.Warning($"Discord rejected a presence: {message.Message}");
        PresenceStatus.Register(this);
    }

    public bool Initialize()
    {
        PresenceStatus.SetLink(DiscordLink.Connecting);
        return client.Initialize();
    }

    public void SetPresence(RichPresence presence)
    {
        if (disposed)
        {
            return;
        }

        client.SetPresence(presence);
        PresenceStatus.Published(this, presence);
    }

    public void ClearPresence()
    {
        if (!disposed)
        {
            client.ClearPresence();
        }
    }

    public RichPresence? UpdateDetails(string details) => disposed ? null : client.UpdateDetails(details);

    public RichPresence? UpdateState(string state) => disposed ? null : client.UpdateState(state);

    public void Deinitialize() => Dispose();

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (client.IsInitialized)
        {
            client.ClearPresence();
        }

        client.Dispose();
        PresenceStatus.Released(this);
    }
}
