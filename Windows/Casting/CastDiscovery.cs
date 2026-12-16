using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HomeManager.WindowsApp.Casting;

internal record Receiver(string Id, string Name, IPAddress Address, int Port, bool Group)
{
    public static bool CanAdd(IEnumerable<Receiver> current, Receiver item)
        => !current.Any() || (!item.Group && !current.Any(r => r.Group) && current.Count() < 8);
}

internal static class CastDiscovery
{
    private const string Service = "_googlecast._tcp.local";
    // Legacy unicast mDNS request. Use an ephemeral port so Bonjour and other browsers can coexist.
    internal static readonly byte[] Query = [
        0,0,0,0,0,1,0,0,0,0,0,0,11,.. "_googlecast"u8,4,.. "_tcp"u8,5,.. "local"u8,0,0,12,0,1
    ];

    public static async Task<Receiver[]> ScanAsync()
    {
        using var udp = new UdpClient(0);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var results = new Dictionary<string, Receiver>(StringComparer.OrdinalIgnoreCase);
        await udp.SendAsync(Query, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
        try
        {
            while (!limit.IsCancellationRequested)
            {
                var reply = await udp.ReceiveAsync(limit.Token);
                if (reply.RemoteEndPoint.Port != 5353) continue;
                try
                {
                    foreach (var receiver in Parse(reply.Buffer, reply.RemoteEndPoint.Address))
                        results[receiver.Id] = receiver;
                }
                catch (InvalidDataException) { /* Malformed advertisement. */ }
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
        return results.Values.OrderBy(r => r.Name).ToArray();
    }

    internal static bool IsLocal(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] or [169, 254, _, _];

    // Bind the destination to the sender, never an address embedded by a different host.
    internal static List<Receiver> Parse(byte[] packet, IPAddress source)
    {
        if (!IsLocal(source) || packet.Length < 12 || (packet[2] & 128) == 0) return [];
        int Word(int i) => i + 2 <= packet.Length
            ? BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(i)) : throw new InvalidDataException();
        int offset = 12;
        string Name()
        {
            int p = offset, resume = -1;
            var labels = new List<string>();
            for (int depth = 0; depth < 64 && p < packet.Length; depth++)
            {
                int n = packet[p++];
                if (n == 0)
                {
                    offset = resume < 0 ? p : resume;
                    return string.Join(".", labels);
                }
                if (n >= 192)
                {
                    if (resume < 0) resume = p + 1;
                    p = Word(p - 1) & 0x3fff;
                    continue;
                }
                if (n > 63 || p + n > packet.Length) break;
                labels.Add(Encoding.UTF8.GetString(packet, p, n));
                p += n;
            }
            throw new InvalidDataException();
        }

        var ports = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var details = new Dictionary<string, Dictionary<string,string>>(StringComparer.OrdinalIgnoreCase);
        for (int i = Word(4); i > 0; i--) { Name(); offset += 4; }
        for (int i = Word(6) + Word(8) + Word(10); i > 0; i--)
        {
            string name = Name();
            int type = Word(offset), size = Word(offset + 8);
            offset += 10;
            int end = offset + size;
            if (end > packet.Length) throw new InvalidDataException();
            if (name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase))
            {
                if (type == 33 && size >= 7 && Word(offset + 4) >= 1024)
                    ports[name] = Word(offset + 4);
                if (type == 16)
                {
                    var txt = details[name] = new(StringComparer.OrdinalIgnoreCase);
                    while (offset < end)
                    {
                        int len = packet[offset++];
                        if (offset + len > end) throw new InvalidDataException();
                        var parts = Encoding.UTF8.GetString(packet, offset, len).Split('=', 2);
                        if (parts.Length == 2) txt[parts[0]] = parts[1];
                        offset += len;
                    }
                }
            }
            offset = end;
        }
        var results = new List<Receiver>();
        foreach (var (name, port) in ports)
        {
            var txt = details.GetValueOrDefault(name) ?? [];
            string title = txt.GetValueOrDefault("fn", name[..^(Service.Length + 1)]);
            bool group = txt.GetValueOrDefault("md", "").Contains("group", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Google-Cast-Group", StringComparison.OrdinalIgnoreCase);
            results.Add(new Receiver(txt.GetValueOrDefault("id", $"{source}:{port}"), title, source, port, group));
        }
        return results;
    }
}
