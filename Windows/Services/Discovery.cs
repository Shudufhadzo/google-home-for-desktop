using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HomeManager.WindowsApp.Models;

namespace HomeManager.WindowsApp.Services;

internal static class Discovery
{
    static readonly HttpClient client = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false })
    {
        MaxResponseContentBufferSize = 256 * 1024,
        Timeout = TimeSpan.FromSeconds(3)
    };

    public static IEnumerable<Device> Gateways()
    {
        var seen = new HashSet<string>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            foreach (var gateway in adapter.GetIPProperties().GatewayAddresses)
            {
                string host = gateway.Address.ToString();
                if (gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                    AddressPolicy.IsLocal(host) && seen.Add(host))
                    yield return new("gateway:" + host, "Network gateway", "Windows route", host, new Uri($"http://{host}/"));
            }
        }
    }

    public static Uri? Location(string text, IPAddress source)
    {
        if (!text.StartsWith("HTTP/1.1 200 ", StringComparison.OrdinalIgnoreCase) || IPAddress.IsLoopback(source)) return null;
        var lines = text.Split("\r\n");
        string? Header(string key) => lines.FirstOrDefault(line =>
            line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..].Trim();
        if (Header("usn")?.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase) != true ||
            Header("location") is not string url) return null;
        try
        {
            var uri = AddressPolicy.Check(url, false);
            return uri.Host == source.ToString() ? uri : null;
        }
        catch (ArgumentException) { return null; }
    }

    public static Device? ParseDescription(byte[] data, Uri location)
    {
        using var input = new MemoryStream(data);
        using var reader = XmlReader.Create(input, new() { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 262144 });
        var root = XDocument.Load(reader).Root;
        var device = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "device");
        string? Field(string key) => device?.Elements().FirstOrDefault(e => e.Name.LocalName == key && !e.HasElements)?.Value.Trim();
        var name = Field("friendlyName");
        var id = Field("UDN")?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || id?.StartsWith("uuid:") != true || id.Length > 512) return null;
        Uri? management = null;
        if (Field("presentationURL") is { Length: >0 } path && Uri.TryCreate(location, path, out var page) && page.Host == location.Host)
        {
            try { management = AddressPolicy.Check(page.AbsoluteUri, false); }
            catch (ArgumentException) { }
        }
        return new("ssdp:" + id, name, "UPnP", location.Host, management);
    }

    static async Task<Device?> LookupAsync(Uri uri, CancellationToken ct)
    {
        try { return ParseDescription(await client.GetByteArrayAsync(uri, ct), uri); }
        catch (Exception e) when (e is XmlException or OperationCanceledException or HttpRequestException or IOException) { return null; }
    }

    public static async Task<List<Device>> SearchAsync(CancellationToken ct)
    {
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        const string request = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n";
        var data = Encoding.ASCII.GetBytes(request);
        await socket.SendAsync(data, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(3000);
        var pending = new Dictionary<Uri, Task<Device?>>();
        try
        {
            while (pending.Count < 32)
            {
                var response = await socket.ReceiveAsync(timeout.Token);
                if (response.Buffer.Length > 16384) continue;
                var location = Location(Encoding.UTF8.GetString(response.Buffer), response.RemoteEndPoint.Address);
                if (location != null && !pending.ContainsKey(location)) pending[location] = LookupAsync(location, ct);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        var devices = await Task.WhenAll(pending.Values);
        return devices.OfType<Device>().DistinctBy(d => d.Id).ToList();
    }
}
