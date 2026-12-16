using DesktopShared;
using HomeManager.WindowsApp.Casting;
using HomeManager.WindowsApp.Models;
using HomeManager.WindowsApp.Services;
using HomeManager.WindowsApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Net;
using System.Net.Http;
using Windows.System;
using HubControl = HomeManager.WindowsApp.Services.Control;

namespace HomeManager.WindowsApp;

public sealed partial class MainWindow : Window
{
    const string Preferences = "home.json";
    readonly CancellationTokenSource lifetime = new();
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly CastView cast = new();
    readonly SemaphoreSlim requests = new(1, 1);
    Settings settings = new();
    HomeAssistant? hub;
    List<Device> network = [];
    string section = "Home";
    string room = "";
    readonly HashSet<string> busy = [];
    string? issue;
    Action? refreshDetails;
    bool initialized, scanning, changingRooms, closing, readyToClose, dialogOpen, preferencesUnavailable;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Chrome);
        Music.Content = cast;
        cast.SharingChanged += active => Sharing.IsOpen = active;
        cast.DisplayName = (id, name) => settings.Labels.GetValueOrDefault("cast:" + id)?.Name is { Length: > 0 } alias ? alias : name;
        cast.DevicesChanged += () => DispatcherQueue.TryEnqueue(() => Render());
        AppWindow.Closing += async (_, args) =>
        {
            if (readyToClose) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            cast.SetPageActive(false);
            poll.Stop();
            lifetime.Cancel();
            hub?.Dispose();
            try { await cast.StopAsync(); }
            finally
            {
                readyToClose = true;
                DispatcherQueue.TryEnqueue(Close);
            }
        };
        poll.Tick += async (_, _) => await UpdateHub();
        Nav.SelectedItem = Home;
    }

    void TogglePane(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    void OnWindowSize(object sender, SizeChangedEventArgs args)
    {
        double width = args.NewSize.Width;
        bool compact = width < 720;
        double inset = compact ? 16 : 28;
        Commands.Margin = new(inset, compact ? 14 : 22, inset, 0);
        InventoryBody.Padding = ConnectionBody.Padding = new(inset, compact ? 14 : 18, inset, 24);
        InventoryBody.Spacing = compact ? 14 : 20;
        House.Width = Math.Clamp(width * .35, 144, 320);
        House.Visibility = Show(width >= 560);
        SearchField.Width = Math.Clamp(Root.ActualWidth - 440, 112, 460);
        Query.PlaceholderText = Root.ActualWidth < 780 ? "Search" : "Search devices, rooms and types";
        Heading.FontSize = compact ? 24 : 28;
    }

    void OnLinkSize(object sender, SizeChangedEventArgs args)
    {
        var links = (StackPanel)sender;
        links.Orientation = args.NewSize.Width < 550 ? Orientation.Vertical : Orientation.Horizontal;
        links.Spacing = args.NewSize.Width < 550 ? 4 : 16;
    }

    readonly UniformGridLayout tileLayout = new()
    {
        MinItemWidth = 250, MinItemHeight = 176, MinColumnSpacing = 12, MinRowSpacing = 12,
        ItemsStretch = UniformGridLayoutItemsStretch.Fill
    };
    readonly StackLayout listLayout = new() { Spacing = 6 };

    void OnViewMode(object sender, RoutedEventArgs args)
    {
        settings.ListView = ReferenceEquals(sender, ListButton);
        ApplyViewMode(settings.ListView.Value);
        Save();
    }

    void ApplyViewMode(bool list)
    {
        TilesButton.IsChecked = !list;
        ListButton.IsChecked = list;
        Cards.Layout = list ? listLayout : tileLayout;
    }

    // One template keeps the same keyboard and command targets in both layouts.
    void OnTileSize(object sender, SizeChangedEventArgs args)
    {
        var grid = (Grid)sender;
        var identity = (FrameworkElement)grid.FindName("Identity");
        var detail = (FrameworkElement)grid.FindName("DeviceState");
        var actions = (FrameworkElement)grid.FindName("DeviceActions");
        bool wide = args.NewSize.Width >= 610;
        bool medium = !wide && args.NewSize.Width >= 405;
        Grid.SetColumnSpan(identity, medium ? 2 : 1);
        Grid.SetRow(detail, wide ? 0 : 1);
        Grid.SetColumn(detail, wide ? 1 : 0);
        Grid.SetRow(actions, wide ? 0 : medium ? 1 : 2);
        Grid.SetColumn(actions, wide ? 2 : medium ? 1 : 0);
        grid.RowSpacing = wide ? 0 : 12;
        grid.ColumnSpacing = wide ? 24 : medium ? 10 : 0;
        detail.Width = wide ? Math.Min(245, args.NewSize.Width * .29) : double.NaN;
    }

    void FindDevice(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (dialogOpen) return;
        if (Inventory.Visibility != Visibility.Visible) Nav.SelectedItem = Home;
        Query.Focus(FocusState.Keyboard);
        Query.SelectAll();
        args.Handled = true;
    }

    void OnSearchKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || Query.Text.Length == 0) return;
        Query.Text = "";
        args.Handled = true;
    }

    void AddDeviceShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (dialogOpen) return;
        args.Handled = true;
        OnAddDevice(this, new RoutedEventArgs());
    }

    async void RefreshShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (dialogOpen) return;
        args.Handled = true;
        await Reload();
    }

    async void StopSharing(object sender, RoutedEventArgs e) => await cast.StopAsync();

    async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (initialized) return;
        initialized = true;
        try
        {
            settings = LocalStore.Load(Preferences, new Settings());
            if (settings.Saved == null || settings.Labels == null || settings.Saved.Any(s => s?.Address == null || s.Id == null) ||
                settings.Labels.Values.Any(l => l == null)) throw new InvalidDataException();
        }
        catch
        {
            preferencesUnavailable = true;
            settings = new();
            Warn("Saved preferences could not be read. Changes will only apply until you close this window.");
        }
        Render();
        try
        {
            if (await HubCredentials.LoadAsync() is { } saved) hub = new(saved.Address, saved.Token);
        }
        catch { Warn("The saved connection could not be opened. Reconnect in Connections."); }
        if (closing) return;
        poll.Start();
        await Reload();
    }

    void Save()
    {
        if (preferencesUnavailable) { Warn("Changes will only apply until you close this window."); return; }
        try { LocalStore.Save(Preferences, settings); }
        catch { Warn("Could not save changes to this PC. Check your storage and permissions."); }
    }

    void Warn(string text)
    {
        if (closing) return;
        Message.Message = text;
        Message.IsOpen = true;
    }

    void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == About) OnAbout();
        if (args.InvokedItemContainer == HubItem) Nav.SelectedItem = ConnectionsItem;
    }

    void OnNavigation(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (changingRooms || args.SelectedItem is not NavigationViewItem { Tag: string target } item) return;
        section = target;
        Heading.Text = item.Content.ToString() ?? "";
        ToolTipService.SetToolTip(Heading, Heading.Text);
        if (target == "Rooms") room = Heading.Text;
        Inventory.Visibility = Show(target is "Home" or "Network" or "Favourites" or "Rooms");
        NetworkTips.Visibility = Show(target == "Network");
        Commands.Visibility = Show(target != "Music");
        Connections.Visibility = Show(target == "Connections");
        Music.Visibility = Show(target == "Music");
        cast.SetPageActive(target == "Music");
        if (searchFromOtherPage && target == "Home") searchFromOtherPage = false;
        else Query.Text = "";
        Inventory.ChangeView(null, 0, null, true);
        Render();
    }

    static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    bool searchFromOtherPage;

    void OnSearch(object sender, TextChangedEventArgs args)
    {
        if (!initialized) return;
        if (Inventory.Visibility != Visibility.Visible && Query.Text.Length > 0)
        {
            searchFromOtherPage = true;
            Nav.SelectedItem = Home;
        }
        Inventory.ChangeView(null, 0, null, true);
        Render();
    }

    string[] rooms = [];
    void UpdateRooms(DeviceRow[] rows)
    {
        var names = rows.Select(r => r.Room).Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (names.SequenceEqual(rooms)) return;
        changingRooms = true;
        var firstRoom = Nav.MenuItems.IndexOf(RoomsBlock) + 1;
        while (Nav.MenuItems.Count > firstRoom) Nav.MenuItems.RemoveAt(firstRoom);
        rooms = names;
        RoomsBlock.Visibility = Show(names.Length > 0);
        NavigationViewItem? selected = null;
        foreach (var name in names)
        {
            var door = new PathIcon
            {
                Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                    typeof(Microsoft.UI.Xaml.Media.Geometry), "M2,16 H4 V1 H16 V16 H18 V17.5 H2 Z M5.5,16 H14.5 V2.5 H5.5 Z M11,9 H13 V10.5 H11 Z")
            };
            var item = new NavigationViewItem { Content = name, Tag = "Rooms", Icon = door };
            Nav.MenuItems.Add(item);
            if (name.Equals(room, StringComparison.OrdinalIgnoreCase)) selected = item;
        }
        changingRooms = false;
        if (section == "Rooms") Nav.SelectedItem = selected ?? Home;
    }

    void Render()
    {
        if (!initialized || closing) return;
        refreshDetails?.Invoke();
        bool online = hub?.Online == true;
        HubItem.Content = online ? "Home hub connected" : hub == null ? "Local discovery" : "Home hub offline";
        SidebarIcon.Glyph = online ? "\uE73E" : hub == null ? "\uE968" : "\uE7BA";
        HubStatus.Text = hub == null
            ? "Connect your server to control compatible lights, switches, thermostats and other devices."
            : $"{hub.Address.Authority}  ·  {(online ? $"{hub.Entities.Count} entities · refreshes every 10 seconds" : "Offline · controls paused")}";
        Disconnect.Visibility = Show(hub != null || File.Exists(Path.Combine(LocalStore.DirectoryPath, "connection.json")));
        ConnectButton.Content = hub != null ? "Reconnect" : "Connect Home Assistant";
        DashboardLink.Visibility = IntegrationsLink.Visibility = Show(hub != null);
        if (hub != null)
        {
            DashboardLink.NavigateUri = hub.Address;
            IntegrationsLink.NavigateUri = new Uri(hub.Address, "config/integrations");
        }
        bool searching = !string.IsNullOrWhiteSpace(Query.Text);
        Metrics.Visibility = Show(section == "Home" && !searching);
        Banner.Visibility = Show(!online && (section == "Home" && !searching || hub != null && section != "Network"));
        BannerTitle.Text = hub == null ? "Bring more devices into your home" : "Home Assistant is offline";
        BannerMessage.Text = hub == null
            ? "Control lights, plugs, blinds and more with Home Assistant."
            : "Last known states are shown. Controls will resume when the hub reconnects.";
        BannerConnect.Content = hub == null ? "Connect Home Assistant" : "Reconnect";

        var receivers = cast.Devices.Select(d => new Device("cast:" + d.Id, d.Name,
            d.Group ? "Google Home group" : "Google Cast", d.Host, Group: d.Group)).ToList();
        var items = network.Concat(settings.SavedDevices()).Concat(receivers);
        if (hub != null)
            items = items.Concat(hub.Entities.Select(e => new Device($"hub:{hub.Address}:{e.Id}", e.Name, "Home Assistant", hub.Address.Host, Entity: e)));
        var rows = Device.Merge(items).Select(d => new DeviceRow(d, settings.Find(d), online) { Busy = busy.Contains(d.Id) }).ToArray();
        UpdateRooms(rows);
        CastStatus.Text = $"Direct discovery, playback, volume and Windows audio on compatible Cast receivers. {receivers.Count} found.";
        CastCount.Text = receivers.Count.ToString();
        NetworkCount.Text = rows.Count(r => r.Device.Entity == null && !r.Device.IsCast).ToString();
        EntityCount.Text = (hub?.Entities.Count ?? 0).ToString();
        Summary.Text = ConnectionSummary.Text = (scanning ? "Looking for local devices…" :
            $"Local discovery complete   ·   {rows.Length} {(rows.Length == 1 ? "device" : "devices")}") +
            (hub == null ? "" : online ? "   ·   Home Assistant connected" : "   ·   Home Assistant offline") +
            (issue == null ? "" : "   ·   " + issue);
        if (Inventory.Visibility != Visibility.Visible) return;
        var visible = rows.Where(r => r.Matches(Query.Text) &&
            (section != "Network" || (r.Device.Entity == null && !r.Device.IsCast)) &&
            (section != "Favourites" || r.Label.Starred) &&
            (section != "Rooms" || r.Room.Equals(room, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Label.Starred).ThenBy(r => r.Name).ToList();
        // A single entry uses the full row until the user chooses a layout.
        ApplyViewMode(settings.ListView ?? (visible.Count == 1));
        // Preserve scroll position and focused actions through unchanged polls.
        if (Cards.ItemsSource is not List<DeviceRow> prior || !visible.Select(Key).SequenceEqual(prior.Select(Key)))
            Cards.ItemsSource = visible;
        else
            foreach (var row in prior) row.Busy = busy.Contains(row.Device.Id);
        DeviceHeading.Text = (searching ? "Results" : section == "Home" ? "All devices" : "Devices") + $" ({visible.Count})";
        DeviceHeading.Visibility = ViewButtons.Visibility = Cards.Visibility = Show(visible.Count > 0);
        Empty.Visibility = Show(visible.Count == 0);
        (EmptyTitle.Text, EmptyText.Text, EmptyIcon.Glyph) = searching
            ? ("No matching devices", "Try another device name, room, or type.", "\uE721")
            : section == "Favourites"
            ? ("Your favourites will appear here", "Select the star beside a device in Your home to pin it here.", "\uE734")
            : scanning
            ? ("Looking for devices", "Checking your network for compatible devices.", "\uE701")
            : ("No devices found", "Try Refresh or add a device using its local management address.", "\uE80F");
        EmptyActions.Visibility = Show(section == "Favourites" && !searching);

        static object Key(DeviceRow row) => (row.Device.Id, row.Device.Page, row.Device.Name, row.Label, row.Kind, row.Detail,
            row.State, row.Action, row.Secondary, row.Device.SavedId, string.Join("|", row.Device.Entity?.Controls.Select(c => c.ToString()) ?? []));
    }

    async void OnRefresh(object sender, RoutedEventArgs args) => await Reload();

    async Task Reload()
    {
        if (scanning || closing) return;
        scanning = true;
        Refresh.IsEnabled = false;
        Progress.IsActive = true;
        Progress.Visibility = Visibility.Visible;
        issue = null;
        Render();
        await Task.WhenAll(ScanNetwork(), ScanCast(), UpdateHub());
        if (closing) return;
        scanning = false;
        Refresh.IsEnabled = true;
        Progress.IsActive = false;
        Progress.Visibility = Visibility.Collapsed;
        Render();
    }

    async Task ScanCast()
    {
        try { await cast.RefreshAsync(); }
        catch { Warn("Cast discovery is unavailable. Check your network and try again."); }
    }

    async Task ScanNetwork()
    {
        try
        {
            var found = await Task.Run(() => Discovery.Gateways().ToList(), lifetime.Token);
            // Don't remove the selected room while its advertisements are still arriving.
            if (network.Count == 0)
            {
                network = [.. found];
                Render();
            }
            var devices = await Task.Run(() => Discovery.SearchAsync(lifetime.Token), lifetime.Token);
            found.AddRange(devices);
            network = found;
        }
        catch { issue = "Local discovery is limited. Check your network connection."; }
    }

    async Task UpdateHub(Device? device = null, HubControl? action = null, double? value = null)
    {
        if (hub == null || closing || (device == null && requests.CurrentCount == 0)) return;
        var client = hub;
        await requests.WaitAsync();
        try
        {
            if (client != hub || closing) return;
            if (device?.Entity != null && action != null)
            {
                if (device.Id != $"hub:{client.Address}:{device.Entity.Id}") return;
                await client.SendAsync(device.Entity.Id, action, value, lifetime.Token);
            }
            else await client.RefreshAsync(lifetime.Token);
        }
        catch (Exception error)
        {
            if (client == hub && (action != null || error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }))
                Warn(action == null ? "Home Assistant refused access. Reconnect in Connections." :
                    "Could not verify the change. Refresh the device state before retrying.");
        }
        finally { requests.Release(); Render(); }
    }

    void OnStar(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: DeviceRow row }) return;
        ToggleFavourite(row);
    }

    void ToggleFavourite(DeviceRow row)
    {
        settings.Set(row.Device, row.Label with { Starred = !row.Label.Starred });
        Save();
        Render();
    }

    void OnDeviceMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: DeviceRow row } target) return;
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "Rename device…", Icon = new SymbolIcon(Symbol.Rename) };
        rename.Click += (_, _) => OpenDetails(row, true);
        var star = new MenuFlyoutItem { Text = row.Label.Starred ? "Remove from favourites" : "Add to favourites",
            Icon = new SymbolIcon(Symbol.Favorite) };
        star.Click += (_, _) => ToggleFavourite(row);
        menu.Items.Add(rename);
        menu.Items.Add(star);
        if (args.TryGetPosition(target, out var point)) menu.ShowAt(target, point);
        else menu.ShowAt(target);
        args.Handled = true;
    }

    void BrowseDevices(object sender, RoutedEventArgs args) => Nav.SelectedItem = Home;
    void GoToMusic() => Nav.SelectedItem = MusicItem;

    async Task Manage(Device device)
    {
        if (device.Page == null) return;
        try
        {
            var url = AddressPolicy.Check(device.Page.AbsoluteUri, false);
            if (await Launcher.LaunchUriAsync(url)) return;
        }
        catch { }
        Warn("Could not open the management page. Check the saved address.");
    }

    void OpenMusic(object sender, RoutedEventArgs args) => GoToMusic();

    void OnDetails(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: DeviceRow row }) OpenDetails(row);
    }

    async void OnAction(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: DeviceRow row }) return;
        if (row.Quick != null) await SendCommand(row, row.Quick);
        else if (row.Device.IsCast)
        {
            GoToMusic();
            cast.SelectDevice(row.Device.Id["cast:".Length..]);
        }
        else if (row.Device.Page != null) await Manage(row.Device);
        else OpenDetails(row);
    }

    async void OnSecondary(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: DeviceRow row }) return;
        if (row.Alternate != null) await SendCommand(row, row.Alternate);
        else OpenDetails(row);
    }

    async Task SendCommand(DeviceRow row, HubControl command)
    {
        if (!busy.Add(row.Device.Id)) return;
        row.Busy = true;
        try { await UpdateHub(row.Device, command); }
        finally { busy.Remove(row.Device.Id); Render(); }
    }

    Style LocalStyle(string key) => (Style)Root.Resources[key];

    ContentDialog Dialog(string title, StackPanel panel, string primary) => new()
    {
        XamlRoot = Root.XamlRoot,
        Title = title,
        Content = new ScrollViewer { Content = panel, MaxHeight = Math.Clamp(Root.ActualHeight - 220, 300, 470) },
        PrimaryButtonText = primary,
        DefaultButton = primary.Length > 0 ? ContentDialogButton.Primary : ContentDialogButton.Close,
        CloseButtonText = "Cancel"
    };

    async Task<ContentDialogResult> ShowDialog(ContentDialog dialog)
    {
        if (dialogOpen || closing) return ContentDialogResult.None;
        dialogOpen = true;
        try { return await dialog.ShowAsync(); }
        finally { dialogOpen = false; }
    }

    TextBlock Note(string text, string style = "BodyNote") => new() { Text = text, Style = LocalStyle(style) };
    static StackPanel Form() => new() { Spacing = 14, MinWidth = 360, Margin = new Thickness(0, 4, 13, 4) };
    static Button Command(string label) => new() { Content = label };

    async void OnAbout()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        var panel = Form();
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Margin = new Thickness(0, 10, 0, 10);
        panel.MaxWidth = 380;
        panel.Spacing = 9;
        panel.Children.Add(new Image
        {
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/HomeSpeakerIconSource.png")),
            Width = 80, Height = 80, HorizontalAlignment = HorizontalAlignment.Center
        });
        void Center(string message, string style)
        {
            var text = Note(message, style);
            text.TextAlignment = TextAlignment.Center;
            text.IsTextSelectionEnabled = true;
            panel.Children.Add(text);
        }
        void Link(string value, string uri) => panel.Children.Add(new HyperlinkButton
        {
            Content = value, NavigateUri = new Uri(uri), Style = LocalStyle("Link"), HorizontalAlignment = HorizontalAlignment.Center
        });
        Center("Home Manager", "SectionTitle");
        Center($"Version {version} for Windows", "Caption");
        Center("Created by Shudufhadzo Nemulalate", "BodyNote");
        Link("him@shudufhadzo.com", "mailto:him@shudufhadzo.com");
        Link("shudufhadzo.com", "https://shudufhadzo.com/");
        Link("Project and MIT licence", "https://github.com/Shudufhadzo/google-home-for-macos");
        Center("An independent, open-source project. No affiliation with Google.", "Caption");
        var dialog = Dialog("", panel, "");
        dialog.CloseButtonText = "Done";
        await ShowDialog(dialog);
    }

    TextBlock Field(StackPanel panel, string label, string value)
    {
        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new() { Width = new GridLength(104) });
        line.ColumnDefinitions.Add(new());
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(text, 1);
        line.Children.Add(Note(label));
        line.Children.Add(text);
        panel.Children.Add(line);
        return text;
    }

    async void OpenDetails(DeviceRow row, bool rename = false)
    {
        if (dialogOpen) return;
        var device = row.Device;
        var panel = Form();
        var dialog = Dialog(row.Name, panel, "Save");
        var facts = new StackPanel { Spacing = 7 };
        panel.Children.Add(facts);
        Field(facts, "Type", row.Kind);
        Field(facts, "Connection", row.Detail);
        var state = Field(facts, device.Entity == null ? "Address" : "State", row.DisplayState);
        if (device.Entity != null) Field(facts, "Entity", device.Entity.Id);
        if (device.Entity != null) Field(facts, "Address", device.Host);

        if (device.Entity is { } entity)
        {
            var actions = new StackPanel { Spacing = 8 };
            panel.Children.Add(actions);
            var status = Note("", "Caption");
            var controls = new List<(Button Button, HubControl Command)>();
            void CheckState()
            {
                var current = hub?.Entities.FirstOrDefault(e => e.Id == entity.Id);
                var online = hub?.Online == true && current != null;
                state.Text = online ? DeviceRow.FormatState(current!.State) : "Last known · " + (current?.State ?? entity.State);
                foreach (var pair in controls)
                    pair.Button.IsEnabled = online && !busy.Contains(device.Id) && current!.Controls.Any(c =>
                        c.Service == pair.Command.Service && c.Setting?.Key == pair.Command.Setting?.Key);
                status.Text = !online ? "Offline. Controls will resume when the hub reconnects."
                    : busy.Contains(device.Id) ? "Sending command…"
                    : controls.Count == 0 ? "Further controls and device settings are in Home Assistant."
                    : "Device controls apply immediately. Save only changes your local preferences.";
            }
            async Task Apply(HubControl command, double? value)
            {
                if (!busy.Add(device.Id)) return;
                CheckState();
                try { await UpdateHub(device, command, value); }
                finally { busy.Remove(device.Id); Render(); }
            }
            foreach (var command in entity.Controls)
            {
                if (command.Setting is { } adjustment)
                {
                    var input = new NumberBox { Header = $"{command.Label} ({adjustment.Unit})",
                        Minimum = adjustment.Min, Maximum = adjustment.Max, SmallChange = adjustment.Step,
                        Value = Math.Clamp(adjustment.Value, adjustment.Min, adjustment.Max),
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
                    var slider = new Slider { Minimum = input.Minimum, Maximum = input.Maximum, Value = input.Value,
                        StepFrequency = adjustment.Step, HorizontalAlignment = HorizontalAlignment.Stretch };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, command.Label);
                    slider.ValueChanged += (_, e) => input.Value = e.NewValue;
                    input.ValueChanged += (_, e) => { if (double.IsFinite(e.NewValue)) slider.Value = e.NewValue; };
                    var apply = Command($"Apply {command.Label.ToLowerInvariant()}");
                    apply.Click += async (_, _) => { if (double.IsFinite(input.Value)) await Apply(command, input.Value); };
                    controls.Add((apply, command));
                    actions.Children.Add(input);
                    actions.Children.Add(slider);
                    actions.Children.Add(apply);
                }
                else
                {
                    var trigger = Command(command.Label);
                    trigger.HorizontalAlignment = HorizontalAlignment.Stretch;
                    trigger.Click += async (_, _) => await Apply(command, null);
                    controls.Add((trigger, command));
                    actions.Children.Add(trigger);
                }
            }
            panel.Children.Add(status);
            CheckState();
            refreshDetails = CheckState;
            dialog.Closed += (_, _) => refreshDetails = null;
            if (hub != null) panel.Children.Add(new HyperlinkButton
            {
                Content = "Open Home Assistant dashboard", NavigateUri = hub.Address, Style = LocalStyle("Link")
            });
        }
        if (device.IsCast)
        {
            var open = Command("Music & speakers");
            open.Click += (_, _) => { dialog.Hide(); GoToMusic(); cast.SelectDevice(device.Id["cast:".Length..]); };
            panel.Children.Add(open);
        }
        if (device.Page != null)
        {
            var manage = Command("Open management page");
            manage.Click += async (_, _) => await Manage(device);
            panel.Children.Add(manage);
            var url = Note(device.Page.AbsoluteUri, "Caption");
            url.IsTextSelectionEnabled = true;
            panel.Children.Add(url);
        }
        var alias = new TextBox { Header = "Display name", PlaceholderText = device.Name, Text = row.Label.Name, MaxLength = 100 };
        var roomName = new TextBox { Header = "Room", Text = row.Label.Room, PlaceholderText = "Assign a room", MaxLength = 60 };
        var star = new ToggleSwitch { Header = "Favourite", IsOn = row.Label.Starred };
        var preferences = new StackPanel { Spacing = 10 };
        var options = new Expander
        {
            Header = "Display name, room and favourite",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = preferences, IsExpanded = rename || device.Entity == null
        };
        panel.Children.Add(options);
        preferences.Children.Add(alias);
        if (rename)
            dialog.Opened += (_, _) =>
            {
                alias.Focus(FocusState.Keyboard);
                alias.SelectAll();
                alias.StartBringIntoView();
            };
        var reset = new HyperlinkButton { Content = "Use device name", Style = LocalStyle("Link"),
            Visibility = Show(alias.Text.Length > 0) };
        ToolTipService.SetToolTip(reset, device.Name);
        reset.Click += (_, _) => alias.Text = "";
        alias.TextChanged += (_, _) => reset.Visibility = Show(alias.Text.Length > 0);
        preferences.Children.Add(reset);
        preferences.Children.Add(roomName);
        preferences.Children.Add(star);
        preferences.Children.Add(Note("Saved on this PC. Leave the display name blank to use the device name.", "Caption"));
        if (device.SavedId != null) dialog.SecondaryButtonText = "Forget address";
        var result = await ShowDialog(dialog);
        if (result == ContentDialogResult.Secondary && device.SavedId is { } key)
        {
            settings.Saved.RemoveAll(d => d.Id == key);
            settings.Labels.Remove(key);
        }
        else if (result == ContentDialogResult.Primary)
            settings.Set(device, new(alias.Text.Trim(), roomName.Text.Trim(), star.IsOn));
        else return;
        Save();
        cast.UpdateAliases();
        Render();
    }

    async void OnAddDevice(object sender, RoutedEventArgs args)
    {
        var panel = Form();
        var name = new TextBox { Header = "Name", PlaceholderText = "Living room router", MaxLength = 100 };
        var kind = new ComboBox { Header = "Type", ItemsSource = DeviceRow.Types, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var address = new TextBox { Header = "Management address", PlaceholderText = "http://192.168.1.1", MaxLength = 2048 };
        var roomName = new TextBox { Header = "Room", PlaceholderText = "Optional", MaxLength = 60 };
        var error = Note("");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(Note("Save the local management address of a router, Wi-Fi extender, or another home device."));
        panel.Children.Add(name);
        panel.Children.Add(kind);
        panel.Children.Add(address);
        panel.Children.Add(roomName);
        panel.Children.Add(Note("Use the device’s IP address or .local hostname. Sign in and configure the device in your browser.", "Caption"));
        panel.Children.Add(error);
        var dialog = Dialog("Add a device", panel, "Add device");
        dialog.IsPrimaryButtonEnabled = false;
        void Validate(object o, TextChangedEventArgs a) =>
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(address.Text);
        name.TextChanged += Validate;
        address.TextChanged += Validate;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                var uri = AddressPolicy.Check(address.Text, false);
                if (settings.Saved.Any(d => d.Address == uri.AbsoluteUri)) throw new ArgumentException("This address is already saved.");
                var id = "saved:" + Guid.NewGuid();
                settings.Saved.Add(new(id, name.Text.Trim(), uri.AbsoluteUri, kind.SelectedItem as string));
                if (!string.IsNullOrWhiteSpace(roomName.Text)) settings.Labels[id] = new(Room: roomName.Text.Trim());
            }
            catch (ArgumentException ex) { e.Cancel = true; error.Text = ex.Message; }
        };
        if (await ShowDialog(dialog) != ContentDialogResult.Primary) return;
        Save();
        Nav.SelectedItem = Home;
        Query.Text = "";
        Render();
    }

    async void OnConnect(object sender, RoutedEventArgs args)
    {
        var panel = Form();
        var address = new TextBox { Header = "Server address", Text = hub?.Address.AbsoluteUri ?? "",
            PlaceholderText = "http://homeassistant.local:8123", MaxLength = 2048 };
        var token = new PasswordBox { Header = "Long-lived access token", MaxLength = 8192 };
        var error = Note("");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(Note("Bring devices from your existing Home Assistant server into Home Manager. Pair integrations in Home Assistant first."));
        panel.Children.Add(address);
        panel.Children.Add(token);
        panel.Children.Add(Note("In Home Assistant, open Profile → Security → Long-lived access tokens. Create a token for Home Manager."));
        panel.Children.Add(Note("The token is encrypted for your Windows account. Remote servers require HTTPS. Local HTTP sends your token without encryption.", "Caption"));
        var profile = Command("Open Home Assistant profile");
        profile.Click += async (_, _) =>
        {
            try { await Launcher.LaunchUriAsync(new Uri(AddressPolicy.Check(address.Text, true), "profile/security")); }
            catch { error.Text = "Enter a valid Home Assistant server address first."; }
        };
        panel.Children.Add(profile);
        panel.Children.Add(error);
        var dialog = Dialog("Connect Home Assistant", panel, "Connect");
        void Validate() => dialog.IsPrimaryButtonEnabled = address.IsEnabled &&
            !string.IsNullOrWhiteSpace(address.Text) && !string.IsNullOrWhiteSpace(token.Password);
        address.TextChanged += (_, _) => Validate();
        token.PasswordChanged += (_, _) => Validate();
        Validate();
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            address.IsEnabled = token.IsEnabled = profile.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            HomeAssistant? candidate = null;
            try
            {
                var credentials = new HubCredentials(address.Text.Trim(), token.Password.Trim());
                candidate = new(credentials.Address, credentials.Token);
                error.Text = "Checking access…";
                await candidate.RefreshAsync(lifetime.Token);
                await credentials.SaveAsync();
                hub?.Dispose();
                hub = candidate;
                candidate = null;
                token.Password = "";
                Message.IsOpen = false;
            }
            catch (Exception ex)
            {
                e.Cancel = true;
                error.Text = ex switch
                {
                    ArgumentException validation when candidate == null => validation.Message,
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
                        "Access refused. Check the token and account permissions.",
                    _ => "Could not connect and save credentials. Check the address, certificate, network and Windows account."
                };
            }
            finally
            {
                candidate?.Dispose();
                address.IsEnabled = token.IsEnabled = profile.IsEnabled = true;
                Validate();
                deferral.Complete();
            }
        };
        if (await ShowDialog(dialog) != ContentDialogResult.Primary) return;
        Nav.SelectedItem = Home;
        Query.Text = "";
        Render();
    }

    void OnDisconnect(object sender, RoutedEventArgs args)
    {
        hub?.Dispose();
        hub = null;
        try { HubCredentials.Clear(); Message.IsOpen = false; }
        catch { Warn("The connection stopped, but Windows could not remove its encrypted credentials. Retry disconnecting."); }
        Render();
    }
}
