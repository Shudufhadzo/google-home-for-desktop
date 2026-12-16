using HomeManager.WindowsApp.Models;
using HomeManager.WindowsApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using System.ComponentModel;

namespace HomeManager.WindowsApp.ViewModels;

public sealed class DeviceRow : INotifyPropertyChanged
{
    internal static readonly string[] Types = ["Router", "Extender / access point", "Home hub", "Speaker", "TV / media",
        "Light", "Switch / outlet", "Fan", "Climate", "Blind / cover", "Vacuum", "Sensor", "Camera", "Lock", "Smart accessory", "Device"];

    internal Device Device { get; }
    internal Label Label { get; }
    internal Control? Quick { get; }
    internal Control? Alternate { get; }
    public string Name => string.IsNullOrWhiteSpace(Label.Name) ? Device.Name : Label.Name;
    public string InspectName => $"Open {Name}";
    public string Room => Label.Room;
    public string Subtitle => string.IsNullOrWhiteSpace(Room) ? Kind : Room;
    public string Kind => Device.Entity?.Domain switch
    {
        "light" => "Light",
        "switch" or "input_boolean" => "Switch / outlet",
        "climate" or "humidifier" or "water_heater" => "Climate",
        "sensor" or "binary_sensor" or "device_tracker" or "weather" => "Sensor",
        "media_player" => "TV / media",
        "fan" => "Fan", "cover" => "Blind / cover", "vacuum" => "Vacuum",
        "camera" => "Camera", "lock" => "Lock", "scene" => "Scene",
        null => Device.IsCast ? (Device.Group ? "Speaker group" : "Speaker")
            : Device.Kind ?? (Device.Keys.Any(k => k.StartsWith("gateway:")) ? "Router" : "Device"),
        _ => "Smart accessory"
    };
    public string Detail => Device.Page == null ? Device.Source : $"{Device.Source} · Web management";
    public string State { get; }
    internal static string FormatState(string value) => value.Length > 0 && char.IsLower(value[0])
        ? char.ToUpperInvariant(value[0]) + value[1..] : value;
    public string DisplayState => Device.Entity == null ? State : FormatState(State);
    public string Action { get; }
    public string ActionName => $"{Action} {Name}";
    public string Secondary => Alternate?.Label ?? "Details";
    public string SecondaryName => $"{Secondary} · {Name}";
    public Visibility FavouriteVisible => Label.Starred ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnfavouriteVisible => Label.Starred ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DetailsVisible => Action == "Details" ? Visibility.Collapsed : Visibility.Visible;
    public string StarName => Label.Starred ? $"Remove {Name} from favourites" : $"Add {Name} to favourites";
    public event PropertyChangedEventHandler? PropertyChanged;
    bool busy;
    public bool Busy
    {
        get => busy;
        internal set
        {
            if (busy == value) return;
            busy = value;
            PropertyChanged?.Invoke(this, new(nameof(Busy)));
            PropertyChanged?.Invoke(this, new(nameof(Available)));
            PropertyChanged?.Invoke(this, new(nameof(BusyVisible)));
        }
    }
    public bool Available => !Busy;
    public Visibility BusyVisible => Busy ? Visibility.Visible : Visibility.Collapsed;

    // Each outline uses the same 24-unit canvas. Resolve the path only when the tile is realised.
    public Geometry Outline => (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Kind switch
    {
        "Router" => "M4 13 H20 Q22 13 22 15 V19 Q22 21 20 21 H4 Q2 21 2 19 V15 Q2 13 4 13 Z M5 17 H5.3 M8 17 H8.3 M15 17 H19 M6 5 Q12 0 18 5 M9 8 Q12 5.5 15 8 M12 10 H12.1",
        "Extender / access point" => "M2 8 Q12 -1 22 8 M5.5 11.5 Q12 5.5 18.5 11.5 M9 15 Q12 12 15 15 M13 19 A1 1 0 1 1 11 19 A1 1 0 1 1 13 19 Z",
        "Home hub" => "M2 11 L12 2 L22 11 M5 9 V19 Q5 21 7 21 H17 Q19 21 19 19 V9 M15 14 A3 3 0 1 1 9 14 A3 3 0 1 1 15 14 Z",
        "Speaker" => "M9 2 H15 Q19 2 19 6 V18 Q19 22 15 22 H9 Q5 22 5 18 V6 Q5 2 9 2 Z M10 6 H14 M16 14 A4 4 0 1 1 8 14 A4 4 0 1 1 16 14 Z",
        "Speaker group" => "M4 3 H8 Q10 3 10 5 V19 Q10 21 8 21 H4 Q2 21 2 19 V5 Q2 3 4 3 Z M5.5 7 H6.5 M8 14 A2 2 0 1 1 4 14 A2 2 0 1 1 8 14 Z M16 3 H20 Q22 3 22 5 V19 Q22 21 20 21 H16 Q14 21 14 19 V5 Q14 3 16 3 Z M17.5 7 H18.5 M20 14 A2 2 0 1 1 16 14 A2 2 0 1 1 20 14 Z",
        "TV / media" => "M4 4 H20 Q22 4 22 6 V16 Q22 18 20 18 H4 Q2 18 2 16 V6 Q2 4 4 4 Z M8 21 H16 M10 8 L15 11 L10 14 Z",
        "Light" => "M9 16 C9 13 5.5 13 5.5 8.5 A6.5 6.5 0 0 1 18.5 8.5 C18.5 13 15 13 15 16 Z M9.5 19 H14.5 M11 22 H13",
        "Switch / outlet" => "M8 3 V9 M16 3 V9 M5 9 H19 V11 A7 7 0 0 1 5 11 Z M12 18 V22",
        "Fan" => "M14 12 A2 2 0 1 1 10 12 A2 2 0 1 1 14 12 Z M10 11 C4 2 15 0 15 5 C15 7 12 8 12 10 M13 10 C22 4 24 15 19 15 C17 15 16 12 14 12 M14 13 C20 22 9 24 9 19 C9 17 12 16 12 14 M11 14 C2 20 0 9 5 9 C7 9 8 12 10 12",
        "Climate" => "M8 13 V5 A3 3 0 0 1 14 5 V13 A5 5 0 1 1 8 13 Z M11 9 V17 M17 6 H20 M17 10 H19",
        "Blind / cover" => "M4 3 H20 V21 H4 Z M4 7 H20 M4 11 H20 M4 15 H20 M16 7 V17",
        "Vacuum" => "M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 Z M14 8 A2 2 0 1 1 10 8 A2 2 0 1 1 14 8 Z M4 17 H20 M10 14 H14",
        "Sensor" => "M14 12 A2 2 0 1 1 10 12 A2 2 0 1 1 14 12 Z M7.5 7.5 Q3 12 7.5 16.5 M16.5 7.5 Q21 12 16.5 16.5 M5 5 Q-1 12 5 19 M19 5 Q25 12 19 19",
        "Camera" => "M4 7 H7 L9 4 H15 L17 7 H20 Q22 7 22 9 V18 Q22 20 20 20 H4 Q2 20 2 18 V9 Q2 7 4 7 Z M16 13 A4 4 0 1 1 8 13 A4 4 0 1 1 16 13 Z",
        "Lock" => "M7 10 V7 A5 5 0 0 1 17 7 V10 M6 10 H18 Q20 10 20 12 V19 Q20 21 18 21 H6 Q4 21 4 19 V12 Q4 10 6 10 Z M12 14 V17",
        "Scene" => "M8 4 Q6 3 6 6 V18 Q6 21 8 20 L20 13 Q22 12 20 11 Z",
        "Smart accessory" => "M10 5 Q10 13 2 13 Q10 13 10 21 Q10 13 18 13 Q10 13 10 5 Z M18 2 V8 M15 5 H21",
        _ => "M7 3 H17 Q19 3 19 5 V19 Q19 21 17 21 H7 Q5 21 5 19 V5 Q5 3 7 3 Z M10 17 H14"
    });

    internal DeviceRow(Device device, Label label, bool online)
    {
        Device = device;
        Label = label;
        var entity = device.Entity;
        State = entity == null ? device.Host : (online ? "" : "Last known · ") + entity.State;
        // Keep all commands in Details. Put a pair of compact commands directly on the tile.
        if (online && entity != null)
        {
            var commands = entity.Controls.Where(c => c.Setting == null).ToArray();
            Quick = commands.FirstOrDefault();
            if (commands.Length == 2 && commands.Sum(c => c.Label.Length) <= 21) Alternate = commands[1];
        }
        Action = Quick?.Label ?? (device.IsCast ? "Connect" : device.Page != null ? "Manage" : "Details");
    }

    public bool Matches(string query) => string.Join(" ", Name, Room, Kind, Detail, State, Device.Name, Device.Host, Device.Entity?.Id)
        .Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}
