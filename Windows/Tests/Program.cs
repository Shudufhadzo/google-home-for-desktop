using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using HomeManager.WindowsApp.Models;
using HomeManager.WindowsApp.Services;

static void Assert(bool value, string test)
{
    if (!value) throw new Exception(test);
    Console.WriteLine($"PASS {test}");
}

foreach (var url in new[] { "http://example.com", "https://user:secret@host", "https://host/?token", "file:///local",
    "http://10.0.0.1/path", "http://010.0.0.1", "http://127.1", "http://192.169.0.1" })
{
    try { AddressPolicy.Check(url, true); throw new Exception("Unexpectedly accepted " + url); }
    catch (ArgumentException) { }
}
Assert(AddressPolicy.Check("http://homeassistant.local:8123", true).Port == 8123, "Local and remote endpoint rules");
Assert(AddressPolicy.Check("https://sample.example", true).Scheme == "https", "HTTPS remote hub");
var sender = IPAddress.Parse("192.168.1.2");
const string s = "HTTP/1.1 200 OK\r\nUSN:uuid:abc\r\nLOCATION: http://192.168.1.2/device.xml\r\n";
var location = Discovery.Location(s, sender)!;
Assert(location != null && Discovery.Location(s, IPAddress.Parse("192.168.1.3")) == null, "SSDP reply matched to sender");
Device Parse(string page) => Discovery.ParseDescription(Encoding.UTF8.GetBytes(
    $"<root><device><friendlyName>TV</friendlyName><UDN>uuid:123</UDN><presentationURL>{page}</presentationURL><deviceList><device><friendlyName>Other</friendlyName></device></deviceList></device></root>"), location!)!;
var tv = Parse("/admin");
Assert(tv.Name == "TV" && tv.Page!.AbsolutePath == "/admin" && Parse("http://192.168.1.3").Page == null, "UPnP root and same-host management page");
var settings = new Settings();
settings.Set(tv, new("TV 1", "Kitchen", true));
var cast = new Device("cast:1", "Big TV", "Google Cast", tv.Host);
var group = new Device("cast:2", "All", "Google Cast", tv.Host, Group: true);
var merged = Device.Merge([tv, cast, group]).ToArray();
Assert(merged.Length == 2 && settings.Find(merged.Single(d => !d.Group)).Starred, "Preserve group and room annotations");
Assert(JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!.Find(tv).Name == "TV 1", "Settings round trip");
var legacy = JsonSerializer.Deserialize<Settings>("""{"Labels":{"cast:1":{"Room":"Study","Starred":true}}}""")!;
Assert(legacy.ListView is null && legacy.Find(cast).Starred, "Previous preferences use automatic layout and retain favourites");
legacy.ListView = true;
var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(legacy))!;
Assert(restored.ListView == true && restored.Find(cast).Room == "Study", "List layout persists alongside room assignments");
var fixture = Path.Combine(AppContext.BaseDirectory, "mock-home-hub.py");
using var server = Process.Start(new ProcessStartInfo("python")
{
    ArgumentList = { fixture, "--port", "0" }, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
})!;
try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var ct = timeout.Token;
    var address = (await server.StandardOutput.ReadLineAsync(ct))!.Split(' ').Last();
    using var invalid = new HomeAssistant(address, "invalid");
    try { await invalid.RefreshAsync(ct); throw new Exception("Accepted invalid token"); }
    catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
    using var hub = new HomeAssistant(address, "home-manager-local-demo");
    await hub.RefreshAsync(ct);
    Entity Find(string id) => hub.Entities.Single(x => x.Id == id);
    Assert(hub.Online && hub.Entities.Count == 9 && Find("light.demo_offline").Controls.Count == 0, "Live synthetic fixture authentication, inventory and offline guard");
    Assert(Find("scene.demo_evening").Controls.Count == 1 && Find("vacuum.demo_cleaner").Controls.Count == 4, "Feature flags and scene activation");
    var desk = "light.demo_desk";
    var control = Find(desk).Controls.Single(c => c.Setting != null);
    try { await hub.SendAsync(desk, control, 101, ct); throw new Exception("Out-of-range brightness"); }
    catch (ArgumentOutOfRangeException) { }
    await hub.SendAsync(desk, control, 35, ct);
    Assert(Find(desk).State == "on" && Find(desk).Controls.Last().Setting!.Value == 35, "Brightness and immediate readback");
    await hub.SendAsync(desk, new("Off", "turn_off"), null, ct);
    Assert(Find(desk).State == "off", "Turn off");
    server.Kill();
    await server.WaitForExitAsync(ct);
    try { await hub.RefreshAsync(ct); throw new Exception("Still connected"); }
    catch (HttpRequestException) { }
    Assert(!hub.Online && hub.Entities.Count == 9, "Last known state retained after failure");
    try { await hub.SendAsync(desk, control, 20, ct); throw new Exception("Stale command"); }
    catch (InvalidOperationException) { Console.WriteLine("PASS Offline commands disabled"); }
}
finally { if (!server.HasExited) server.Kill(); }
