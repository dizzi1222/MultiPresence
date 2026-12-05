using System.Net.Sockets;
using System.Text;

namespace MultiPresence.App;

/// <summary>
/// One instance per session. Opening MultiPresence again from the menu asks the running one
/// to show its window, so there is never a hidden copy the player cannot reach.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Socket listener;
    private readonly string path;
    private readonly FileStream lockFile;

    private SingleInstance(Socket listener, string path, FileStream lockFile)
    {
        this.listener = listener;
        this.path = path;
        this.lockFile = lockFile;
    }

    public event Action? ShowRequested;

    private static string RuntimeDirectory =>
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } directory ? directory : Path.GetTempPath();

    /// <summary>Null when another instance is running; that one is told to show itself.</summary>
    public static SingleInstance? TryAcquire()
    {
        var path = Path.Combine(RuntimeDirectory, "multipresence.sock");
        if (path.Length > 100) // Unix socket paths are limited to 108 bytes.
        {
            path = $"/tmp/multipresence-{Environment.UserName}.sock";
        }

        FileStream lockFile;
        try
        {
            lockFile = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            Signal(path);
            return null;
        }

        File.Delete(path);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        var instance = new SingleInstance(listener, path, lockFile);
        _ = instance.AcceptAsync();
        return instance;
    }

    private static void Signal(string path)
    {
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path));
            client.Send(Encoding.ASCII.GetBytes("show"));
        }
        catch (SocketException)
        {
            // The other instance is still starting; it will show its window anyway.
        }
    }

    private async Task AcceptAsync()
    {
        var buffer = new byte[16];
        try
        {
            while (true)
            {
                using var client = await listener.AcceptAsync().ConfigureAwait(false);
                await client.ReceiveAsync(buffer).ConfigureAwait(false);
                ShowRequested?.Invoke();
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // Closing.
        }
    }

    public void Dispose()
    {
        listener.Dispose();
        File.Delete(path);
        lockFile.Dispose();
    }
}
