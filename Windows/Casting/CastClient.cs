using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace HomeManager.WindowsApp.Casting;

// Same Cast V2 fields as Sources/HomeSpeaker/CastClient.swift. Only JSON payloads are used.
internal static class CastWire
{
    public static byte[] Pack(string destination, string channel, object payload)
    {
        using var buffer = new MemoryStream();
        void Field(byte tag, string value)
        {
            buffer.WriteByte(tag);
            var bytes = Encoding.UTF8.GetBytes(value);
            int n = bytes.Length;
            while (n >= 128) { buffer.WriteByte((byte)(128 | (n & 127))); n >>= 7; }
            buffer.WriteByte((byte)n);
            buffer.Write(bytes);
        }
        buffer.Write([0,0,0,0,8,0]);
        Field(18, "sender-0");
        Field(26, destination);
        Field(34, "urn:x-cast:com.google.cast." + channel);
        buffer.Write([40,0]);
        Field(50, JsonSerializer.Serialize(payload));
        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(bytes, bytes.Length - 4);
        return bytes;
    }

    public static async Task<JsonElement> ReadAsync(Stream stream, CancellationToken token) =>
        (await ReadPacketAsync(stream, token)).Payload;

    internal static async Task<(string? Source, string? Channel, JsonElement Payload)> ReadPacketAsync(
        Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > 65536) throw new InvalidDataException();
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, token);
        int cursor = 0;
        int Number()
        {
            int result = 0;
            for (int shift = 0; shift <= 21 && cursor < length; shift += 7)
            {
                int part = data[cursor++];
                result |= (part & 127) << shift;
                if (part < 128) return result;
            }
            throw new InvalidDataException();
        }
        string? source = null, channel = null;
        while (cursor < length)
        {
            int tag = Number();
            if ((tag & 7) == 0) { Number(); continue; }
            if ((tag & 7) != 2) throw new InvalidDataException();
            int count = Number();
            if (cursor + count > length) throw new InvalidDataException();
            if (tag == 18) source = Encoding.UTF8.GetString(data, cursor, count);
            if (tag == 34) channel = Encoding.UTF8.GetString(data, cursor, count);
            if (tag == 50) return (source, channel, JsonSerializer.Deserialize<JsonElement>(data.AsSpan(cursor, count)));
            cursor += count;
        }
        throw new InvalidDataException();
    }
}

internal sealed class CastClient(Receiver target) : IDisposable
{
    private const string ReceiverId = "receiver-0", AppId = "CC1AD845";
    private readonly TcpClient socket = new();
    private SslStream? tls;
    private int request;
    private string? transport;
    private int? session;
    private CastStatusReader? observer;
    public double? LastVolume { get; private set; }
    public bool LastMuted { get; private set; }
    public Receiver Target => target;
    public IPAddress LocalAddress => ((IPEndPoint)socket.Client.LocalEndPoint!).Address;

    public async Task OpenAsync(CancellationToken ct)
    {
        if (!CastDiscovery.IsLocal(target.Address)) throw new InvalidOperationException("Choose a local receiver.");
        await socket.ConnectAsync(target.Address, target.Port, ct);
        // Cast's receiver certificate is self-signed. This exception applies only to the
        // explicitly selected mDNS source IP and never to hub credentials or other URLs.
        tls = new SslStream(socket.GetStream(), false, (_, certificate, _, _) => certificate != null);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = target.Address.ToString() }, ct);
        await ConnectAsync(ReceiverId, ct);
    }

    private ValueTask SendAsync(string id, string ns, object body, CancellationToken ct)
        => tls!.WriteAsync(CastWire.Pack(id, ns, body), ct);

    private ValueTask ConnectAsync(string id, CancellationToken ct)
        => SendAsync(id, "tp.connection", new { type = "CONNECT" }, ct);

    private async Task<JsonElement> QueryAsync(string id, string ns, object body, CancellationToken ct)
    {
        await SendAsync(id, ns, body, ct);
        while (true)
        {
            var (source, channel, reply) = await CastWire.ReadPacketAsync(tls!, ct);
            if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("type", out var kind) ||
                kind.ValueKind != JsonValueKind.String) continue;
            string? type = kind.GetString();
            if (type == "PING")
            {
                await SendAsync(ReceiverId, "tp.heartbeat", new { type = "PONG" }, ct);
                continue;
            }
            if (type == "CLOSE") throw new IOException("Receiver closed the Cast session.");
            if (!reply.TryGetProperty("requestId", out var n) || n.ValueKind != JsonValueKind.Number ||
                !n.TryGetInt32(out int key) || key != request)
            {
                // A phone may change tracks between our polls. The broadcast can carry the
                // only copy of the new artwork if the GET_STATUS reply omits unchanged media.
                if (observer?.Transport is string active && source == active && type == "MEDIA_STATUS" &&
                    channel == "urn:x-cast:com.google.cast.media" && reply.TryGetProperty("status", out var update))
                    observer.ReadMedia(update);
                continue;
            }
            if (type is "MEDIA_STATUS" && ns != "media" || type is "RECEIVER_STATUS" && ns != "receiver")
                continue;
            if (type is not ("RECEIVER_STATUS" or "MEDIA_STATUS"))
            {
                if (observer != null && ns == "media" && type is "INVALID_REQUEST" or "INVALID_PLAYER_STATE")
                    return default;
                throw new IOException("Receiver declined the command. Check the active media and Windows firewall.");
            }
            return reply.GetProperty("status");
        }
    }

    // Use a dedicated connection, separate from commands and Windows audio. Joining an
    // existing app does not launch a player or acquire ownership of its media session.
    public async Task<CastStatus> ReadStatusAsync(CancellationToken ct)
    {
        LastVolume = null;
        LastMuted = false;
        observer ??= new CastStatusReader();
        var receiver = await QueryAsync(ReceiverId, "receiver", new { type = "GET_STATUS", requestId = ++request }, ct);
        var previous = observer.Transport;
        observer.ReadReceiver(receiver);
        LastVolume = observer.Current.Volume;
        LastMuted = observer.Current.Muted;
        if (observer.Transport is not string active) return observer.Current;
        if (previous != active) await ConnectAsync(active, ct);
        var media = await QueryAsync(active, "media", new { type = "GET_STATUS", requestId = ++request }, ct);
        return observer.ReadMedia(media);
    }

    private async Task AttachAsync(bool launch, CancellationToken ct)
    {
        var status = await QueryAsync(ReceiverId, "receiver", launch
            ? new { type = "LAUNCH", appId = AppId, requestId = ++request }
            : new { type = "GET_STATUS", requestId = ++request }, ct);
        if (status.TryGetProperty("applications", out var apps))
            foreach (var app in apps.EnumerateArray())
            {
                if (launch && app.GetProperty("appId").GetString() != AppId) continue;
                transport = app.GetProperty("transportId").GetString()!;
                await ConnectAsync(transport, ct);
                return;
            }
        throw new IOException("No active Cast player on " + target.Name);
    }

    public async Task LoadAsync(string url, CancellationToken ct)
    {
        await AttachAsync(true, ct);
        var result = await QueryAsync(transport!, "media", new {
            type = "LOAD", requestId = ++request, autoplay = true,
            media = new { contentId = url, streamType = "LIVE", contentType = "audio/mpeg",
                          metadata = new { metadataType = 0, title = "Windows audio", subtitle = "Home Manager" } }
        }, ct);
        session = MediaId(result);
    }

    private static int MediaId(JsonElement status)
    {
        if (status.GetArrayLength() == 0 || status[0].GetProperty("playerState").GetString() == "IDLE")
            throw new IOException("No active media. Check receiver access to this PC and try again.");
        return status[0].GetProperty("mediaSessionId").GetInt32();
    }

    public async Task MonitorAsync(CancellationToken ct)
    {
        var media = await QueryAsync(transport!, "media", new { type = "GET_STATUS", requestId = ++request }, ct);
        if (MediaId(media) != session) throw new IOException("Another session replaced this stream.");
    }

    public async Task ControlAsync(string command, CancellationToken ct, double volume = 0)
    {
        if (command == "SET_VOLUME")
        {
            await QueryAsync(ReceiverId, "receiver", new {
                type = command, requestId = ++request, volume = new { level = Math.Clamp(volume, 0, 1) }
            }, ct);
            return;
        }
        if (transport == null) await AttachAsync(false, ct);
        session ??= MediaId(await QueryAsync(transport!, "media", new { type = "GET_STATUS", requestId = ++request }, ct));
        await QueryAsync(transport!, "media", command is "NEXT" or "PREVIOUS"
            ? new { type = "QUEUE_UPDATE", jump = command == "NEXT" ? 1 : -1, mediaSessionId = session, requestId = ++request }
            : new { type = command, mediaSessionId = session, requestId = ++request }, ct);
    }

    public Task StopOwnedAsync(CancellationToken token) => session.HasValue ? ControlAsync("STOP", token) : Task.CompletedTask;

    public void Dispose() { tls?.Dispose(); socket.Dispose(); }
}
