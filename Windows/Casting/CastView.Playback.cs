using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace HomeManager.WindowsApp.Casting;

public sealed partial class CastView
{
    private readonly Dictionary<Receiver, CastReading> readings = [];
    private readonly Dictionary<Receiver, VolumeInput> individualVolumes = [];
    private readonly VolumeInput masterVolume = new();
    private readonly TextBlock masterCaption = Caption("Volume for all destinations");
    private readonly TextBlock playbackState = Caption();
    private readonly TextBlock elapsed = Caption(), duration = Caption();
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1 };
    private readonly StackPanel timeline = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CastReading? displayed;
    private CancellationTokenSource? observing, artworkRequest;
    private string? artworkUrl;
    private DateTimeOffset retryArtwork;
    private bool active;

    private void InitializePlayback()
    {
        var sleeve = RecordSleeve(note);
        AutomationProperties.SetAccessibilityView(sleeve, AccessibilityView.Raw);
        AutomationProperties.SetName(cover, "Album artwork");
        sleeve.Children.Add(cover);
        art.Child = sleeve;
        title.MaxLines = subtitle.MaxLines = 2;
        title.TextTrimming = subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(progress, "Playback progress");
        timeline.Children.Add(progress);
        duration.HorizontalAlignment = HorizontalAlignment.Right;
        timeline.Children.Add(Line(8, 0, elapsed, duration));
        clock.Tick += (_, _) => DrawTime();
    }

    // Only the visible Music page observes the user's selection. Audio sharing
    // has a separate lifetime and continues when the user visits another page.
    internal void SetPageActive(bool visible)
    {
        if (active == visible) return;
        active = visible;
        readings.Clear();
        if (!visible)
        {
            masterVolume.Accept();
            foreach (var input in individualVolumes.Values) input.Accept();
        }
        RestartObservation();
        RenderPlayback();
    }

    private void ResetSelection()
    {
        readings.Clear();
        masterVolume.Accept();
        RestartObservation();
    }

    private void RestartObservation()
    {
        observing?.Cancel();
        observing?.Dispose();
        observing = null;
        clock.Stop();
        if (!active || selected.Count == 0) return;
        observing = new CancellationTokenSource();
        var token = observing.Token;
        var queue = DispatcherQueue;
        foreach (var receiver in selected)
        {
            _ = Task.Run(() => CastObserver.ObserveAsync(receiver, reading =>
            {
                if (token.IsCancellationRequested) return;
                queue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested) return;
                    readings[receiver] = reading;
                    RenderPlayback();
                });
            }, token));
        }
    }

    private void RenderPlayback()
    {
        UpdateVolumes();
        // Prefer a playing receiver. A multi-selection can contain unrelated songs.
        var primary = selected.OrderByDescending(r => readings.GetValueOrDefault(r)?.Status?.PlayerState switch
        {
            "PLAYING" => 4, "BUFFERING" or "LOADING" => 3, "PAUSED" => 2, "IDLE" => 1, _ => 0
        }).FirstOrDefault();
        displayed = primary == null || sharing != null ? null : readings.GetValueOrDefault(primary);
        var status = displayed?.Status;
        // Keep explicit Play and Pause commands for mixed or unknown states.
        bool single = selected.Count == 1 && status?.PlayerState is "PLAYING" or "PAUSED";
        separatePause.Visibility = VisibleIf(!single);
        bool pause = single && status!.PlayerState == "PLAYING";
        if (pause != showPause)
        {
            showPause = pause;
            ((FontIcon)playPause.Content).Glyph = pause ? "\uE769" : "\uF5B0";
            Accessible(playPause, pause ? "Pause" : "Play");
        }
        targets.Text = primary == null ? "" : sharing != null ? string.Join(", ", selected.Select(NameOf))
            : selected.Count == 1 ? NameOf(primary) : $"Showing {NameOf(primary)}";
        note.Glyph = streaming ? "\uE9E9" : "\uEC4F";
        playbackState.Text = "";
        if (sharing != null)
        {
            title.Text = "Windows audio";
            subtitle.Text = streaming ? "Sharing the default audio output from this PC" : "Preparing audio…";
        }
        else if (primary == null)
        {
            title.Text = "Cast playback";
            subtitle.Text = "Choose a destination to see what’s playing.";
        }
        else if (displayed == null)
        {
            title.Text = "Checking playback…";
            subtitle.Text = NameOf(primary);
        }
        else if (status?.PlayerState == null)
        {
            title.Text = "Playback status unavailable";
            subtitle.Text = "Trying to reconnect to " + NameOf(primary) + "…";
        }
        else if (status.PlayerState == "IDLE")
        {
            title.Text = "Nothing playing";
            subtitle.Text = status.App == null ? "Start casting from your phone or another device." :
                $"{status.App} isn’t reporting an active track.";
        }
        else
        {
            title.Text = status.Title ?? status.App ?? "Cast playback";
            subtitle.Text = string.Join(" · ", new[] { status.Artist, status.Album }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            var state = status.PlayerState switch
            {
                "PLAYING" => "Playing", "PAUSED" => "Paused", "BUFFERING" => "Buffering",
                "LOADING" => "Loading", _ => "Connected"
            };
            playbackState.Text = status.App != null && status.App != title.Text ? $"{state} · {status.App}" : state;
        }
        subtitle.Visibility = VisibleIf(subtitle.Text.Length > 0);
        playbackState.Visibility = VisibleIf(playbackState.Text.Length > 0);
        SetArtwork(active ? status?.ArtworkUrl : null);
        DrawTime();
        if (active && status is { PlayerState: "PLAYING", Rate: > 0, Position: not null })
        {
            if (!clock.IsEnabled) clock.Start();
        }
        else clock.Stop();
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static string FormatTime(double seconds)
    {
        long total = (long)seconds;
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" :
            $"{total / 60}:{total % 60:00}";
    }

    private void DrawTime()
    {
        if (displayed?.Elapsed is not double current)
        {
            timeline.Visibility = Visibility.Collapsed;
            return;
        }
        timeline.Visibility = Visibility.Visible;
        elapsed.Text = FormatTime(current);
        if (displayed.Status?.Duration is > 0 and double total)
        {
            progress.Visibility = Visibility.Visible;
            progress.Value = Math.Clamp(current / total, 0, 1);
            duration.Text = FormatTime(total);
        }
        else
        {
            progress.Visibility = Visibility.Collapsed;
            duration.Text = "";
        }
    }

    private async void SetArtwork(string? url)
    {
        if (url == artworkUrl && (url == null || cover.Source != null || artworkRequest != null ||
            DateTimeOffset.UtcNow < retryArtwork)) return;
        artworkRequest?.Cancel();
        artworkUrl = url;
        cover.Source = null;
        cover.Visibility = Visibility.Collapsed;
        if (url == null) return;
        using var request = new CancellationTokenSource();
        artworkRequest = request;
        try
        {
            var data = await ArtworkLoader.LoadAsync(url, request.Token);
            if (data == null || request.IsCancellationRequested) return;
            using var stream = new MemoryStream(data, writable: false).AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = 600 };
            await bitmap.SetSourceAsync(stream);
            if (request.IsCancellationRequested) return;
            cover.Source = bitmap;
            cover.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { /* Keep the record sleeve if the host or image decoder fails. */ }
        finally
        {
            if (artworkRequest == request)
            {
                artworkRequest = null;
                retryArtwork = DateTimeOffset.UtcNow.AddSeconds(30);
            }
        }
    }

    // Remote updates and an unapplied edit are separate. An incoming status
    // never triggers SET_VOLUME or steals the thumb during a local adjustment.
    private sealed class VolumeInput
    {
        public readonly Slider Slider = new() { Minimum = 0, Maximum = 100, StepFrequency = 1 };
        public readonly TextBlock Percent = Caption("—");
        public readonly Button Apply = new() { Content = "Apply", IsEnabled = false };
        public readonly FontIcon Sound = Icon("\uE995", 15);
        private bool updating, dirty;
        private int? reported;
        private bool mixed;

        public VolumeInput()
        {
            Percent.MinWidth = 36;
            Percent.TextAlignment = TextAlignment.Right;
            Slider.ValueChanged += (_, _) =>
            {
                if (updating) return;
                dirty = mixed || Slider.Value != reported;
                DisplayValue();
            };
            Slider.KeyDown += (_, args) =>
            {
                if (args.Key != Windows.System.VirtualKey.Escape || !dirty) return;
                Accept();
                DisplayValue();
                args.Handled = true;
            };
        }

        public void Accept() => dirty = false;

        public void Show(int? level, bool muted, bool different, bool enabled)
        {
            reported = level;
            mixed = different;
            Slider.IsEnabled = enabled;
            Sound.Glyph = muted ? "\uE74F" : "\uE995";
            ToolTipService.SetToolTip(Sound, muted ? "Muted" : "Volume");
            if (dirty && !mixed && Slider.Value == reported) dirty = false;
            DisplayValue();
        }

        private void DisplayValue()
        {
            if (!dirty)
            {
                updating = true;
                Slider.Value = reported ?? 0;
                updating = false;
            }
            Percent.Text = dirty ? $"{Slider.Value:0}%" : mixed ? "Mixed" :
                reported is int value ? $"{value}%" : "—";
            Apply.IsEnabled = Slider.IsEnabled && dirty;
            ToolTipService.SetToolTip(Percent, dirty ? "Pending adjustment. Press Esc on the slider to cancel." :
                mixed ? "The slider shows the average of the selected levels." : "Speaker volume");
        }
    }

    private Grid Volume(Receiver? device)
    {
        var input = masterVolume;
        if (device != null) individualVolumes.Add(device, input = new VolumeInput());
        var name = device == null ? "All destinations" : NameOf(device);
        AutomationProperties.SetName(input.Slider, name + " volume to apply");
        Accessible(input.Apply, "Apply volume to " + name);
        input.Apply.Click += async (_, _) => await CommandAsync(device == null ? selected.ToArray() : [device],
            "SET_VOLUME", input.Slider.Value / 100);
        var low = Icon("\uE992", 15);
        Tint(low, "TextFillColorSecondaryBrush");
        Tint(input.Sound, "TextFillColorSecondaryBrush");
        return Line(device == null ? 10 : 6, 1, low, input.Slider, input.Sound, input.Percent, input.Apply);
    }

    private void UpdateVolumes()
    {
        bool enabled = selected.Count > 0 && !scanning && !commanding;
        List<int> levels = [];
        int muted = 0;
        foreach (var receiver in selected)
        {
            var status = readings.GetValueOrDefault(receiver)?.Status;
            int? level = status?.Volume is double value ? (int)Math.Round(value * 100) : null;
            if (level != null) levels.Add(level.Value);
            if (status?.Muted == true) muted++;
            if (individualVolumes.TryGetValue(receiver, out var input))
                input.Show(level, status?.Muted == true, false, enabled);
        }
        bool known = levels.Count > 0 && levels.Count == selected.Count;
        bool mixed = known && levels.Distinct().Count() > 1;
        masterVolume.Show(known ? (int)Math.Round(levels.Average()) : null,
            muted > 0 && muted == selected.Count, mixed, enabled);
        masterCaption.Text = (selected.Count == 1 ? "Speaker volume" : "Volume for all destinations") +
            (muted == 0 ? "" : muted == selected.Count ? " · Muted" : $" · {muted} muted");
    }
}
