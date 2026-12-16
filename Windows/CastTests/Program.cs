using System.Net;
using System.Net.Sockets;
using HomeManager.WindowsApp.Casting;
using NAudio.Lame;
using NAudio.Wave;

static void Check(bool condition, string title)
{
    if (!condition) throw new InvalidOperationException(title);
    Console.WriteLine("PASS " + title);
}

StatusTests.Run();
ArtworkTests.Run();

var ip = IPAddress.Parse("192.168.1.12");
var local = IPAddress.Loopback;
byte[] packet = [0,0,132,0,0,1,0,2,0,0,0,0, ..CastDiscovery.Query[12..],
    3,97,98,99,192,12,0,33,0,1,0,0,0,60,0,7,0,0,0,0,31,73,0,
    3,97,98,99,192,12,0,16,0,1,0,0,0,60,0,25,6,.. "fn=Den"u8,5,.. "id=42"u8,11,.. "md=My group"u8];
var group = CastDiscovery.Parse(packet, ip).Single();
Check(group.Group && group.Name == "Den" && group.Port == 8009 && group.Id == "42", "Compressed SRV and TXT records");
Check(CastDiscovery.Parse(packet, IPAddress.Parse("8.8.8.8")).Count == 0, "Ignore non-local announcements");
for (int i = 0; i < packet.Length; ++i)
    try { CastDiscovery.Parse(packet[..i], ip); }
    catch (InvalidDataException) { }
Console.WriteLine("PASS Truncated advertisements");
var speaker = group with { Group = false };
Check(!Receiver.CanAdd([speaker], group) && !Receiver.CanAdd([group], speaker) &&
      !Receiver.CanAdd(Enumerable.Repeat(speaker, 8), speaker) && Receiver.CanAdd([speaker], speaker), "Group and individual selection limits");
var longName = new string('a', 500);
var msg = CastWire.Pack("receiver-0", "receiver", new { type = "LAUNCH", name = longName });
var status = await CastWire.ReadAsync(new MemoryStream(msg), default);
Check(status.GetProperty("name").GetString() == longName, "Cast V2 message framing");
try
{
    await CastWire.ReadAsync(new MemoryStream([0,1,0,1]), default);
    throw new Exception("Accepted oversized frame");
}
catch (InvalidDataException) { Console.WriteLine("PASS Oversized frame rejected"); }

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
using var relay = new AudioRelay([(local, local)]);
var url = new Uri(relay.Url(local, local));
using (var denied = new TcpClient())
{
    await denied.ConnectAsync(local, url.Port, timeout.Token);
    await denied.GetStream().WriteAsync("GET /wrong.mp3 HTTP/1.0\r\n\r\n"u8.ToArray(), timeout.Token);
    Check(await denied.GetStream().ReadAsync(new byte[1], timeout.Token) == 0, "Incorrect stream path rejected");
}
using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
Check(response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "audio/mpeg", "Authorised loopback stream");
var format = AudioRelay.EncoderFormat(new WaveFormatExtensible(48000, 32, 2));
Check(format.Encoding == WaveFormatEncoding.IeeeFloat, "Extensible WASAPI stereo float accepted");
using var mp3 = new LameMP3FileWriter(relay, format, 192);
var silence = new byte[48000 * 2 * 4];
mp3.Write(silence, 0, silence.Length);
var audio = await response.Content.ReadAsStreamAsync(timeout.Token);
var frame = new byte[2048];
await audio.ReadExactlyAsync(frame, timeout.Token);
Check(frame.Contains((byte)255), "Synthetic PCM encoded to MP3 and received over loopback");

using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), timeout.Token);
Check(head.IsSuccessStatusCode && relay.Receiving(local), "HEAD request keeps the live stream connected");
