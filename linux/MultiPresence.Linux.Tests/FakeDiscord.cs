using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MultiPresence.Linux.Tests;

/// <summary>A Discord IPC socket: answers the handshake and records every SET_ACTIVITY.</summary>
internal sealed class FakeDiscord : IDisposable
{
    private readonly Socket server = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly List<JsonElement?> activities = [];
    private readonly string path;

    public FakeDiscord(string folder)
    {
        Directory.CreateDirectory(folder);
        path = Path.Combine(folder, "discord-ipc-0");
        File.Delete(path);
        server.Bind(new UnixDomainSocketEndPoint(path));
        server.Listen(8);
        _ = AcceptAsync();
    }

    /// <summary>The "state" of every activity received so far, null for a cleared one.</summary>
    public IReadOnlyList<string?> States
    {
        get
        {
            lock (activities)
            {
                return activities.Select(static activity =>
                    activity is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("state", out var state)
                        ? state.GetString()
                        : null).ToArray();
            }
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await server.AcceptAsync();
                _ = ServeAsync(client);
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // Closed.
        }
    }

    private async Task ServeAsync(Socket client)
    {
        using var stream = new NetworkStream(client, ownsSocket: true);
        var header = new byte[8];
        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(header);
                var opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
                var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
                await stream.ReadExactlyAsync(body);
                using var message = JsonDocument.Parse(body);
                var root = message.RootElement;
                if (opcode == 0)
                {
                    await SendAsync(stream, 1, """
                        {"cmd":"DISPATCH","evt":"READY","nonce":null,"data":{"v":1,
                        "config":{"cdn_host":"cdn.discordapp.com","api_endpoint":"//discord.com/api","environment":"production"},
                        "user":{"id":"1","username":"tester","discriminator":"0","avatar":null}}}
                        """);
                }
                else if (opcode == 1 && root.TryGetProperty("cmd", out var command) && command.GetString() == "SET_ACTIVITY")
                {
                    var arguments = root.GetProperty("args");
                    JsonElement? activity = arguments.TryGetProperty("activity", out var value) &&
                        value.ValueKind == JsonValueKind.Object ? value.Clone() : null;
                    lock (activities)
                    {
                        activities.Add(activity);
                    }

                    var nonce = root.TryGetProperty("nonce", out var id) ? id.GetRawText() : "null";
                    await SendAsync(stream, 1, $$"""{"cmd":"SET_ACTIVITY","evt":null,"nonce":{{nonce}},"data":null}""");
                }
                else if (opcode == 2)
                {
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or EndOfStreamException or JsonException)
        {
            // The client went away.
        }
    }

    private static async Task SendAsync(Stream stream, int opcode, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await stream.WriteAsync(frame);
    }

    public void Dispose()
    {
        server.Dispose();
        File.Delete(path);
    }
}
