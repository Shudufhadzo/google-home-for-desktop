using System.Net;
using HomeManager.WindowsApp.Casting;

public static class ArtworkTests
{
    public static void Run()
    {
        static void Check(bool pass, string description)
        {
            if (!pass) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        string?[] invalid = [null, "", "/cover.jpg", "file:///cover.jpg", "http://cdn.example/cover",
            "https://user:pass@cdn.example/cover", "https://cdn.example:9999/cover", "https://printer.local./",
            "https://localhost/", "https://192.168.1.7/cover", "https://[::1]/", "https://cdn.example/\r\nsuffix"];
        const string cover = "https://cdn.example/cover.jpg?size=600";
        Check(ArtworkLoader.ParseUrl(cover)?.AbsoluteUri == cover && invalid.All(url => ArtworkLoader.ParseUrl(url) == null),
            "Only HTTPS artwork hosts without embedded credentials");

        string[] blocked = ["0.0.0.0", "127.0.0.2", "100.95.0.5", "169.254.169.254", "10.10.20.30", "172.31.1.5",
            "192.168.0.2", "224.0.0.1", "255.255.255.255", "::1", "::ffff:192.168.0.2", "fe80::1", "fd00::1",
            "2001:db8::1", "2002:7f00:1::1", "64:ff9b::7f00:1"];
        Check(blocked.All(address => !ArtworkLoader.IsPublic(IPAddress.Parse(address))) &&
              ArtworkLoader.IsPublic(IPAddress.Parse("8.8.8.8")) &&
              ArtworkLoader.IsPublic(IPAddress.Parse("2606:4700:4700::1111")),
            "Artwork checks resolved IPv4 and IPv6 destinations before connecting");

        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        Check(ArtworkLoader.IsSupportedImage(png) &&
              !ArtworkLoader.IsSupportedImage("<html>not an image</html>"u8) &&
              !ArtworkLoader.IsSupportedImage(png.AsSpan(0, 5)) &&
              !ArtworkLoader.IsSupportedImage([.. png, .. new byte[4 * 1024 * 1024]]),
            "Artwork accepts image signatures and rejects oversized or unrelated content");

        Check(ArtworkLoader.LoadAsync(cover, new CancellationToken(true)).IsCanceled,
            "Cancelled artwork does not start a request");
    }
}
