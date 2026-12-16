using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace HomeManager.WindowsApp.Casting;

public sealed partial class CastView : UserControl
{
    private Receiver[] receivers = [];
    private readonly HashSet<Receiver> selected = [];
    private readonly Dictionary<Receiver, ToggleButton> choices = [];
    private readonly List<Button> removals = [];
    private readonly List<Button> transports = [];
    private readonly StackPanel root = new() { Spacing = 24 };
    private readonly Grid sections = TwoColumns();
    private readonly StackPanel destinations = new() { Spacing = 10 };
    private readonly StackPanel audio = new() { Spacing = 10 };
    private readonly StackPanel player = new() { Spacing = 10 };
    private readonly Grid tiles = new() { ColumnSpacing = 8, RowSpacing = 8 };
    private readonly StackPanel individualLevels = new() { Spacing = 12 };
    private readonly TextBlock selection = Caption();
    private readonly TextBlock targets = Caption();
    private readonly TextBlock discovery = Text("Looking for Cast destinations", 15, true);
    private readonly TextBlock hint = Caption("Keep this PC and your receivers on the same Wi-Fi network.", 13);
    private readonly TextBlock activity = Caption("Choose a destination to start.", 14);
    private readonly ProgressRing scanProgress = new() { IsActive = false, Width = 16, Height = 16 };
    private readonly FontIcon scanIcon = Icon("\uE72C", 16);
    private readonly Button scan = new();
    private readonly Button share = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 36 };
    private readonly Grid playerLayout = TwoColumns();
    private readonly StackPanel nowPlaying = new() { Spacing = 10 };
    private readonly StackPanel transport = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
    private readonly Button playPause, separatePause;
    private bool showPause;
    private readonly TextBlock title = Text("Cast playback", 22, true);
    private readonly TextBlock subtitle = Caption("", 14);
    private readonly FontIcon note = Icon("\uEC4F", 42);
    private readonly Viewbox art = new();
    private readonly Border empty, playerCard, individualCard;
    private readonly Grid allLevels;
    private bool scanning, commanding, streaming;
    private CancellationTokenSource? sharing;
    private Task? stream;

    public event Action? DevicesChanged;
    public event Action<bool>? SharingChanged;
    public Func<string, string, string>? DisplayName { get; set; }
    public IEnumerable<(string Id, string Name, string Host, bool Group)> Devices =>
        receivers.Select(r => (r.Id, r.Name, r.Address.ToString(), r.Group));

    public CastView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        scan.Content = Row(8, new Grid { Children = { scanProgress, scanIcon } }, Text("Scan", 14));
        scan.Click += async (_, _) => await RefreshAsync();
        Accessible(scan, "Scan for Cast destinations");
        var name = Text("Music & speakers", 28, true);
        AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level1);
        AutomationProperties.SetLiveSetting(activity, AutomationLiveSetting.Polite);
        root.Children.Add(Column(4, Line(12, 0, name, scan), activity));

        var wifi = Icon("\uE701", 22);
        Tint(wifi, "AccentTextFillColorPrimaryBrush");
        empty = Card(Line(16, 1, wifi, Column(4, discovery, hint)));
        individualCard = Card(individualLevels);
        destinations.Children.Add(Heading("Destinations", selection));
        destinations.Children.Add(empty);
        destinations.Children.Add(tiles);
        destinations.Children.Add(individualCard);
        tiles.SizeChanged += (_, _) => ArrangeTiles();

        InitializePlayback();
        Button AddTransport(string label, string command, string glyph, bool primary = false)
        {
            var button = new Button
            {
                Width = primary ? 48 : 36, Height = primary ? 48 : 36,
                CornerRadius = new(24), Padding = new(0),
                Style = ButtonStyle(primary ? "AccentButtonStyle" : "SubtleButtonStyle"),
                Content = Icon(glyph, primary ? 20 : 16)
            };
            Accessible(button, label);
            button.Click += async (_, _) => await CommandAsync(selected.ToArray(), primary && showPause ? "PAUSE" : command);
            transports.Add(button);
            transport.Children.Add(button);
            return button;
        }
        AddTransport("Previous track", "PREVIOUS", "\uE892");
        playPause = AddTransport("Play", "PLAY", "\uF5B0", primary: true);
        separatePause = AddTransport("Pause", "PAUSE", "\uE769");
        AddTransport("Next track", "NEXT", "\uE893");
        AddTransport("Stop", "STOP", "\uE71A");
        nowPlaying.Children.Add(Column(4, title, subtitle, playbackState));
        nowPlaying.Children.Add(timeline);
        nowPlaying.Children.Add(transport);
        nowPlaying.VerticalAlignment = VerticalAlignment.Center;
        playerLayout.Children.Add(art);
        playerLayout.Children.Add(nowPlaying);
        playerLayout.VerticalAlignment = VerticalAlignment.Center;
        allLevels = Volume(null);
        var divider = new Border { Height = 1, Background = Ink("DividerStrokeColorDefaultBrush") };
        divider.ActualThemeChanged += (_, _) => divider.Background = Ink("DividerStrokeColorDefaultBrush");
        playerCard = Card(Column(16, playerLayout, divider, Column(2, masterCaption, allLevels)));
        player.Children.Add(Heading("Now playing", targets));
        player.Children.Add(playerCard);

        share.Style = ButtonStyle("AccentButtonStyle");
        share.Click += async (_, _) =>
        {
            if (sharing != null) await StopAsync();
            else if (!commanding && !scanning && selected.Count > 0) stream = ShareAsync(selected.ToArray());
        };
        var signal = Icon("\uE767", 20);
        Tint(signal, "AccentTextFillColorPrimaryBrush");
        audio.Children.Add(Heading("Windows audio"));
        audio.Children.Add(Card(Column(12,
            Line(12, 1, signal, Text("Share sound from this PC", 15, true)),
            Caption("All audio, including notifications, replaces playback on the selected devices. Sound stays on here too.", 14),
            Caption("Use only trusted receivers on a private network. Audio is sent without encryption.", 13),
            share)));

        sections.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var section in new[] { destinations, player, audio })
        {
            section.VerticalAlignment = VerticalAlignment.Top;
            sections.Children.Add(section);
        }
        root.Children.Add(sections);
        Content = root;
        SizeChanged += (_, _) => ArrangeSections();
        ArrangeSections();
        UpdateState();
    }

    private static Grid TwoColumns()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        return grid;
    }

    private void ArrangeSections()
    {
        bool expanded = ActualWidth >= 800;
        bool stacked = expanded || ActualWidth < 510;
        double left = expanded ? Math.Clamp((ActualWidth - 72) * .42, 320, 460) : 0;
        root.Padding = new(ActualWidth < 640 ? 16 : 28, 20, ActualWidth < 640 ? 16 : 28, 24);
        sections.ColumnSpacing = expanded ? 24 : 0;
        sections.RowSpacing = 20;
        sections.ColumnDefinitions[0].Width = new GridLength(left);
        Grid.SetColumn(destinations, expanded ? 0 : 1);
        Grid.SetColumn(audio, expanded ? 0 : 1);
        Grid.SetRow(audio, expanded ? 1 : 2);
        Grid.SetColumn(player, 1);
        Grid.SetRow(player, expanded ? 0 : 1);
        Grid.SetRowSpan(player, expanded ? 2 : 1);
        playerCard.Padding = new(expanded ? 20 : 16);
        art.Width = art.Height = expanded ? Math.Clamp(ActualWidth * .19, 156, 216) : stacked ? 128 : 112;
        playerLayout.ColumnDefinitions[0].Width = stacked ? new GridLength(0) : GridLength.Auto;
        playerLayout.ColumnSpacing = stacked ? 0 : 20;
        playerLayout.RowSpacing = stacked ? 16 : 0;
        Grid.SetColumn(art, stacked ? 1 : 0);
        Grid.SetColumn(nowPlaying, 1);
        Grid.SetRow(nowPlaying, stacked ? 1 : 0);
        nowPlaying.Spacing = expanded ? 12 : 8;
        title.FontSize = expanded ? 24 : 20;
        title.TextAlignment = subtitle.TextAlignment = playbackState.TextAlignment = stacked ? TextAlignment.Center : TextAlignment.Left;
        transport.HorizontalAlignment = stacked ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        transport.Spacing = stacked ? 16 : 10;
    }

    private static Style ButtonStyle(string name) => (Style)Application.Current.Resources[name];
    private static Brush Ink(string name) => (Brush)Application.Current.Resources[name];
    private static Color Rgb(int value) => Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static SolidColorBrush Paint(int value) => new(Rgb(value));
    private static LinearGradientBrush Gradient(int first, int last) => new()
    {
        StartPoint = new(0, 0), EndPoint = new(1, 1),
        GradientStops = { new GradientStop { Color = Rgb(first) }, new GradientStop { Color = Rgb(last), Offset = 1 } }
    };

    // Decorative artwork only. A vector sleeve stays sharp at Windows display scales.
    private static Grid RecordSleeve(FontIcon note)
    {
        var sleeve = new Grid
        {
            Width = 240, Height = 240, CornerRadius = new(12),
            Background = Gradient(0x47D6E9, 0x654AD1),
            HighContrastAdjustment = ElementHighContrastAdjustment.None
        };
        var vinyl = Gradient(0x071D41, 0x101D41);
        vinyl.GradientStops.Insert(1, new GradientStop { Color = Rgb(0x405B91), Offset = .25 });
        vinyl.GradientStops.Insert(2, new GradientStop { Color = Rgb(0x112244), Offset = .5 });
        vinyl.GradientStops.Insert(3, new GradientStop { Color = Rgb(0x354471), Offset = .75 });
        sleeve.Children.Add(new Ellipse { Width = 210, Height = 210, Fill = vinyl });
        var groove = new SolidColorBrush(Color.FromArgb(40, 206, 232, 255));
        for (int size = 104; size <= 200; size += 8)
            sleeve.Children.Add(new Ellipse { Width = size, Height = size, Stroke = groove });
        sleeve.Children.Add(new Ellipse { Width = 88, Height = 88, Fill = Gradient(0x2189DE, 0x5F41C0) });
        note.Foreground = Paint(0xFFFFFF);
        sleeve.Children.Add(note);
        return sleeve;
    }

    private static void Tint(FontIcon icon, string key)
    {
        icon.Foreground = Ink(key);
        icon.ActualThemeChanged += (_, _) => icon.Foreground = Ink(key);
    }

    private static FontIcon Icon(string glyph, double size) => new() { Glyph = glyph, FontSize = size };

    private static TextBlock Text(string value, double size, bool strong = false) => new()
    {
        Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal
    };

    private static TextBlock Caption(string value = "", double size = 12)
    {
        var label = Text(value, size);
        label.Foreground = Ink("TextFillColorSecondaryBrush");
        label.ActualThemeChanged += (_, _) => label.Foreground = Ink("TextFillColorSecondaryBrush");
        return label;
    }

    private static void Accessible(ButtonBase button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }

    private static Border Card(UIElement child)
    {
        var border = new Border { Padding = new(16), CornerRadius = new(8), Child = child, BorderThickness = new(1) };
        void ApplyTheme()
        {
            border.Background = Ink("CardBackgroundFillColorDefaultBrush");
            border.BorderBrush = Ink("CardStrokeColorDefaultBrush");
        }
        ApplyTheme();
        border.ActualThemeChanged += (_, _) => ApplyTheme();
        return border;
    }

    private static StackPanel Column(double spacing, params UIElement[] items)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    private static StackPanel Row(double spacing, params UIElement[] items)
    {
        var panel = Column(spacing, items);
        panel.Orientation = Orientation.Horizontal;
        return panel;
    }

    // Keep one column flexible for long aliases, translations and status messages.
    private static Grid Line(double spacing, int stretch, params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = spacing };
        for (int i = 0; i < items.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
                { Width = i == stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(items[i], i);
            if (items[i].VerticalAlignment == VerticalAlignment.Stretch) items[i].VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(items[i]);
        }
        return grid;
    }

    private static FrameworkElement Heading(string label, TextBlock? detail = null)
    {
        var heading = Text(label, 16, true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        if (detail == null) return heading;
        detail.TextAlignment = TextAlignment.Right;
        detail.MaxLines = 2;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        return Line(10, 1, heading, detail);
    }

    private string NameOf(Receiver device) => DisplayName?.Invoke(device.Id, device.Name) ?? device.Name;

    private ToggleButton CreateTile(Receiver device)
    {
        var name = NameOf(device);
        var symbol = Icon(device.Group ? "\uE902"
            : device.Name.Contains("TV", StringComparison.OrdinalIgnoreCase) ? "\uE7F4" : "\uE7F5", 20);
        var check = Icon("\uE73E", 16);
        var label = Text(name, 14, true);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxLines = 1;
        // Both labels inherit the native checked/disabled foreground for contrast.
        var address = Text($"{(device.Group ? "Group" : "Cast")} · {device.Address}", 12);
        var tile = new ToggleButton
        {
            CornerRadius = new(8), Padding = new(14, 10, 14, 10), MinHeight = 64,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Line(12, 1, symbol, Column(2, label, address), check)
        };
        Accessible(tile, $"{name}, {(device.Group ? "Google Home group" : "Cast device")}, {device.Address}");
        tile.IsChecked = selected.Contains(device);
        check.Opacity = tile.IsChecked == true ? 1 : 0;
        tile.Checked += (_, _) => check.Opacity = 1;
        tile.Unchecked += (_, _) => check.Opacity = 0;
        tile.Click += (_, _) =>
        {
            if (tile.IsChecked == true) SelectDevice(device.Id);
            else Remove(device);
            // Restore the actual state when the group or receiver limit rejects a selection.
            tile.IsChecked = selected.Contains(device);
        };
        return tile;
    }

    private void ArrangeTiles()
    {
        int columns = Math.Max(1, (int)((tiles.ActualWidth + tiles.ColumnSpacing) / (244 + tiles.ColumnSpacing)));
        int rows = (tiles.Children.Count + columns - 1) / columns;
        if (tiles.ColumnDefinitions.Count == columns && tiles.RowDefinitions.Count == rows) return;
        tiles.ColumnDefinitions.Clear();
        tiles.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) tiles.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < rows; i++) tiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            var tile = (ToggleButton)tiles.Children[i];
            Grid.SetRow(tile, i / columns);
            Grid.SetColumn(tile, i % columns);
        }
    }

    public void SelectDevice(string id)
    {
        if (sharing != null || commanding || scanning) return;
        var device = receivers.FirstOrDefault(r => r.Id == id);
        if (device == null || selected.Contains(device)) return;
        if (!Receiver.CanAdd(selected, device))
        {
            activity.Text = "Clear other selections first. Choose one group or up to eight individual devices.";
            return;
        }
        selected.Add(device);
        SelectionChanged();
    }

    private void Remove(Receiver device)
    {
        if (sharing != null || commanding || scanning || !selected.Remove(device)) return;
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        activity.Text = selected.Count switch
        {
            0 => "Choose a destination to start.",
            1 => "Ready to control the selected destination.",
            _ => "Individual receivers may play with different delays."
        };
        foreach (var (device, tile) in choices) tile.IsChecked = selected.Contains(device);
        ResetSelection();
        RebuildLevels();
    }

    public void UpdateAliases()
    {
        tiles.Children.Clear();
        tiles.ColumnDefinitions.Clear();
        choices.Clear();
        foreach (var device in receivers)
        {
            var tile = CreateTile(device);
            choices[device] = tile;
            tiles.Children.Add(tile);
        }
        ArrangeTiles();
        RebuildLevels();
    }

    private void RebuildLevels()
    {
        individualLevels.Children.Clear();
        individualVolumes.Clear();
        removals.Clear();
        foreach (var device in selected)
        {
            var remove = new Button { Content = Icon("\uE711", 13),
                Width = 32, Height = 32, Padding = new(0), Style = ButtonStyle("SubtleButtonStyle") };
            removals.Add(remove);
            Accessible(remove, "Remove " + NameOf(device));
            remove.Click += (_, _) => Remove(device);
            var heading = Line(8, 0, Text(NameOf(device), 14, true), remove);
            var detail = Caption($"{(device.Group ? "Google Home group" : "Google Cast")} · {device.Address}");
            individualLevels.Children.Add(Column(3, heading, detail, Volume(device)));
        }
        UpdateState();
    }

    public async Task RefreshAsync()
    {
        if (scanning || sharing != null || commanding) return;
        scanning = true;
        discovery.Text = "Looking for Cast destinations";
        hint.Text = "Keep this PC and your receivers on the same Wi-Fi network.";
        activity.Text = "Looking for Cast speakers, groups and TVs…";
        UpdateState();
        try
        {
            receivers = await Task.Run(CastDiscovery.ScanAsync);
            var previous = selected.ToArray();
            selected.Clear();
            foreach (var item in previous)
                if (receivers.FirstOrDefault(r => r.Id == item.Id) is { } match && Receiver.CanAdd(selected, match))
                    selected.Add(match);
            if (!selected.SetEquals(previous)) ResetSelection();
            discovery.Text = "No Cast destinations found";
            hint.Text = "Connect this PC and your speakers or TV to the same Wi-Fi network, then scan again.";
            activity.Text = receivers.Length == 0 ? "Control Cast playback or share sound from this PC."
                : "Choose up to eight devices or one Google Home group.";
            UpdateAliases();
            DevicesChanged?.Invoke();
        }
        catch (Exception error)
        {
            discovery.Text = "Couldn’t scan this network";
            activity.Text = "Discovery failed. " + error.Message;
        }
        finally { scanning = false; UpdateState(); }
    }

    private void UpdateState()
    {
        bool free = !commanding && !scanning;
        bool idle = sharing == null;
        bool ready = free && selected.Count > 0;
        scan.IsEnabled = free && idle;
        scanProgress.IsActive = scanning;
        scanIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        share.Content = idle ? "Cast Windows audio" : "Stop sharing";
        share.IsEnabled = !idle || ready;
        foreach (var tile in choices.Values) tile.IsEnabled = free && idle;
        foreach (var button in transports) button.IsEnabled = ready;
        foreach (var remove in removals) remove.IsEnabled = idle && free;

        empty.Visibility = receivers.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        tiles.Visibility = receivers.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        individualCard.Visibility = selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        selection.Text = selected.Count > 0 ? $"{selected.Count} selected"
            : receivers.Length > 0 ? $"{receivers.Length} available" : "";
        RenderPlayback();
    }

    private async Task CommandAsync(Receiver[] devices, string action, double volume = 0)
    {
        if (commanding || scanning || devices.Length == 0) return;
        if (action == "STOP" && sharing != null) { await StopAsync(); return; }
        commanding = true;
        UpdateState();
        try
        {
            await CastSession.CommandAsync(devices, action, volume);
            if (action == "SET_VOLUME")
            {
                masterVolume.Accept();
                foreach (var target in devices)
                {
                    if (individualVolumes.TryGetValue(target, out var input)) input.Accept();
                    // Keep the acknowledged setting on screen until the immediate
                    // status read supplies the receiver's exact, possibly rounded level.
                    if (readings.TryGetValue(target, out var reading) && reading.Status is { } status)
                        readings[target] = reading with { Status = status with { Volume = volume } };
                }
            }
            activity.Text = sharing == null ? "Controlling playback on the selected destinations." : "Sharing Windows audio.";
        }
        catch (Exception e) { activity.Text = "Could not control all receivers. " + e.Message; }
        finally
        {
            commanding = false;
            RestartObservation();
            UpdateState();
        }
    }

    private async Task ShareAsync(Receiver[] devices)
    {
        sharing = new CancellationTokenSource();
        var token = sharing.Token;
        var queue = DispatcherQueue;
        SharingChanged?.Invoke(true);
        activity.Text = "Connecting and preparing audio…";
        UpdateState();
        try
        {
            await Task.Run(() => CastSession.StreamAsync(devices,
                () => queue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested || sharing?.Token != token) return;
                    streaming = true;
                    activity.Text = "Sharing Windows audio.";
                    UpdateState();
                }), token));
            activity.Text = "Sharing stopped.";
        }
        catch (OperationCanceledException)
        {
            activity.Text = token.IsCancellationRequested ? "Sharing stopped."
                : "Connection timed out. Check the receiver and private network firewall permissions.";
        }
        catch (Exception e) { activity.Text = "Sharing stopped. " + e.Message; }
        finally
        {
            sharing.Dispose();
            sharing = null;
            streaming = false;
            RestartObservation();
            UpdateState();
            SharingChanged?.Invoke(false);
        }
    }

    public async Task StopAsync()
    {
        sharing?.Cancel();
        if (stream != null) await stream;
    }
}
