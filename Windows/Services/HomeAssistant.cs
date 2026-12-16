using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HomeManager.WindowsApp.Services;

internal static class AddressPolicy
{
    public static Uri Check(string input, bool hub)
    {
        var value = input.Trim();
        if (value.Any(char.IsWhiteSpace) || value.Contains('\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Port < 1 ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            (hub && uri.AbsolutePath != "/"))
            throw new ArgumentException(hub ? "Enter the server root, including http:// or https:// and its port." :
                "Enter an HTTP or HTTPS address without credentials, query or fragment.");

        if (IPAddress.TryParse(uri.Host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
            !value.Split('/')[2].Split(':')[0].Equals(ip.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Enter all four parts of the IP address in decimal.");
        if ((!hub || uri.Scheme == "http") && !IsLocal(uri.IdnHost))
            throw new ArgumentException(hub ? "Use HTTPS for remote servers." :
                "Use a private network address or a .local name.");
        return uri;
    }

    public static bool IsLocal(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        var b = ip.GetAddressBytes();
        return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal ||
            b is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] or [169, 254, _, _];
    }
}

internal record Adjustment(string Key, double Value, double Min, double Max, double Step, string Unit);
internal record Control(string Label, string Service, Adjustment? Setting = null);
internal record Entity(string Id, string Name, string State, List<Control> Controls)
{
    public string Domain => Id.Split('.')[0];

    // Mirrors Sources/HomeCore/HomeEntity.swift. Both the entity and the service catalog
    // must support a command. Never use arbitrary service names returned by a server.
    public static List<Entity> Parse(JsonElement states, JsonElement catalog)
    {
        var services = new HashSet<(string?, string)>();
        foreach (var domain in catalog.EnumerateArray())
            foreach (var service in domain.GetProperty("services").EnumerateObject())
                services.Add((domain.GetProperty("domain").GetString(), service.Name));

        var seen = new HashSet<string>();
        var result = new List<Entity>();
        foreach (var item in states.EnumerateArray())
        {
            var id = item.GetProperty("entity_id").GetString();
            if (id == null || !Regex.IsMatch(id, @"\A[a-z_]+\.[a-z0-9_]+\z") || !seen.Add(id)) continue;
            var domain = id.Split('.')[0];
            var state = item.GetProperty("state").GetString() ?? "unknown";
            var attrs = item.GetProperty("attributes");
            string? Str(string key) => attrs.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            double? Number(string key) => attrs.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
                v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
            var flags = attrs.TryGetProperty("supported_features", out var features) &&
                features.ValueKind == JsonValueKind.Number && features.TryGetUInt64(out var f) ? f : 0;
            var controls = new List<Control>();
            var unit = Str("unit_of_measurement");
            result.Add(new(id, Str("friendly_name") ?? id, (state.Replace('_', ' ') + " " + unit).Trim(), controls));
            if (state == "unavailable" || (state == "unknown" && domain != "scene")) continue;

            void Add(string title, string service, ulong mask = 0, Adjustment? setting = null)
            {
                if ((flags & mask) == mask && services.Contains((domain, service)))
                    controls.Add(new(title, service, setting));
            }

            switch (domain)
            {
                case "light": case "switch": case "input_boolean": case "automation":
                    Add("Turn on", "turn_on");
                    Add("Turn off", "turn_off");
                    if (domain == "light" && attrs.TryGetProperty("supported_color_modes", out var modes)
                        && modes.ValueKind == JsonValueKind.Array && modes.EnumerateArray().Any(mode =>
                            mode.ValueKind == JsonValueKind.String && mode.GetString() is not ("onoff" or "unknown")))
                        Add("Brightness", "turn_on", 0, new("brightness_pct", Math.Round((Number("brightness") ?? 0) / 2.55), 1, 100, 1, "%"));
                    break;
                case "fan":
                    Add("Turn on", "turn_on", 32);
                    Add("Turn off", "turn_off", 16);
                    Add("Fan speed", "set_percentage", 1, new("percentage", Number("percentage") ?? 0, 0, 100, 1, "%"));
                    break;
                case "cover":
                    Add("Open", "open_cover", 1);
                    Add("Close", "close_cover", 2);
                    Add("Stop", "stop_cover", 8);
                    break;
                case "media_player":
                    Add("Play", "media_play", 16384);
                    Add("Pause", "media_pause", 1);
                    Add("Stop", "media_stop", 4096);
                    Add("Volume", "volume_set", 4, new("volume_level", Math.Round((Number("volume_level") ?? 0) * 100), 0, 100, 1, "%"));
                    break;
                case "climate":
                    if (Number("min_temp") is double min && Number("max_temp") is double max &&
                        min < max && Number("temperature") is double temp)
                        Add("Temperature", "set_temperature", 1, new("temperature", temp, min, max,
                            Number("target_temp_step") is double step && step > 0 ? step : .5, Str("temperature_unit") ?? ""));
                    break;
                case "vacuum":
                    Add("Start cleaning", "start", 8192);
                    Add("Pause", "pause", 4);
                    Add("Stop", "stop", 8);
                    Add("Return to dock", "return_to_base", 16);
                    break;
                case "scene": case "script": Add("Run", "turn_on"); break;
            }
        }
        return result;
    }
}

internal sealed class HomeAssistant : IDisposable
{
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };

    public Uri Address => http.BaseAddress!;
    public IReadOnlyList<Entity> Entities { get; private set; } = [];
    public bool Online { get; private set; }

    public HomeAssistant(string address, string token)
    {
        http.BaseAddress = AddressPolicy.Check(address, true);
        if (token.Length == 0 || token.Any(c => c <= 32 || c > 126))
            throw new ArgumentException("Enter a valid long-lived access token.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        try
        {
            var pair = await Task.WhenAll(GetAsync("api/states", ct), GetAsync("api/services", ct));
            Entities = Entity.Parse(pair[0], pair[1]);
            Online = true;
        }
        catch { Online = false; throw; }
    }

    public async Task SendAsync(string id, Control requested, double? value, CancellationToken ct)
    {
        var entity = Entities.FirstOrDefault(e => e.Id == id);
        var control = entity?.Controls.FirstOrDefault(c => c.Service == requested.Service &&
            c.Setting?.Key == requested.Setting?.Key);
        if (!Online || entity == null || control == null) throw new InvalidOperationException("Control unavailable.");
        var data = new Dictionary<string, object> { ["entity_id"] = id };
        if (control.Setting is { } setting)
        {
            if (value is not double v || !double.IsFinite(v) || v < setting.Min || v > setting.Max)
                throw new ArgumentOutOfRangeException(nameof(value));
            data[setting.Key] = setting.Key switch
            {
                "volume_level" => v / 100,
                "temperature" => v,
                _ => Math.Round(v)
            };
        }
        try
        {
            using var body = new StringContent(JsonSerializer.Serialize(data), System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync($"api/services/{entity.Domain}/{control.Service}", body, ct);
            response.EnsureSuccessStatusCode();
            await RefreshAsync(ct);
        }
        catch { Online = false; throw; }
    }
    public void Dispose() => http.Dispose();
}
