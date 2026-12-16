using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace HomeManager.WindowsApp.Casting;

// The URL is supplied by another device. Never pass it directly to an Image control.
internal static class ArtworkLoader
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectAsync,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        MaxConnectionsPerServer = 2,
        MaxResponseHeadersLength = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = MaxBytes
    };

    // Exclude private, special-purpose, multicast and transition networks.
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] Reserved = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
        "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20"
    }.Select(prefix => IPNetwork.Parse(prefix)).ToArray();

    internal static bool IsPublic(IPAddress address) =>
        (address.AddressFamily == AddressFamily.InterNetwork || GlobalV6.Contains(address)) &&
        !Reserved.Any(network => network.Contains(address));

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
        var destinations = addresses.Where(IsPublic).ToArray();
        if (destinations.Length == 0) throw new IOException("Artwork host has no public address.");

        // Connect to the checked addresses without a second lookup. HttpClient still
        // verifies the TLS certificate against the original HTTPS hostname.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(destinations, endpoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static Uri? ParseUrl(string? url)
    {
        if (url is not { Length: > 0 and <= 8192 } || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
            return null;
        var host = uri.Host.TrimEnd('.');
        return !host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase) ? null : uri;
    }

    internal static bool IsSupportedImage(ReadOnlySpan<byte> bytes) =>
        bytes.Length is >= 12 and <= MaxBytes && (
            bytes is [0xff, 0xd8, 0xff, ..] ||
            bytes is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..] ||
            bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) ||
            (bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)));

    public static async Task<byte[]?> LoadAsync(string? url, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ParseUrl(url) is not { } uri) return null;
        try
        {
            // ResponseContentRead enforces the size and timeout even for chunked bodies.
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return IsSupportedImage(data) ? data : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UriFormatException) { return null; }
    }
}
