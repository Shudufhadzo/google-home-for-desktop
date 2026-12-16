using System.Diagnostics;
using System.Text.Json;

namespace HomeManager.WindowsApp.Casting;

// Volume is the receiver's level, independent of the active app's stream gain.
internal sealed record CastStatus(double? Volume, bool Muted, string? App, string? Title, string? Artist,
    string? Album, string? ArtworkUrl, string? PlayerState, double? Position, double? Duration, double Rate)
{
    public double? PositionAfter(TimeSpan elapsed)
    {
        if (Position is not double seconds) return null;
        if (PlayerState == "PLAYING" && Rate > 0 && elapsed > TimeSpan.Zero)
            seconds += elapsed.TotalSeconds * Rate;
        return Math.Min(seconds, Duration ?? TimeSpan.MaxValue.TotalSeconds - 1);
    }
}

// A receiver can report only the changed part of its status. Keep metadata on this
// connection, scoped to one app transport, media session and queue item.
internal sealed class CastStatusReader
{
    private string? appSession, contentId, metadataItem;
    private long? mediaSession, itemId;
    private long sampledAt, lastPositionAt;
    public string? Transport { get; private set; }
    public CastStatus Current { get; private set; } = new(null, false, null, null, null, null, null, "IDLE", null, null, 0);

    private static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;

    private static string? Text(JsonElement value, string key)
    {
        var child = Field(value, key);
        return child.ValueKind == JsonValueKind.String && child.GetString()?.Trim() is { Length: > 0 } text ? text : null;
    }

    private static double? Number(JsonElement value, string key)
    {
        var child = Field(value, key);
        return child.ValueKind == JsonValueKind.Number && child.TryGetDouble(out double n) &&
            n >= 0 && n < TimeSpan.MaxValue.TotalSeconds - 1 ? n : null;
    }

    private static long? Id(JsonElement value, string key)
    {
        var child = Field(value, key);
        return child.ValueKind == JsonValueKind.Number && child.TryGetInt64(out long n) ? n : null;
    }

    private static IEnumerable<JsonElement> Objects(JsonElement list)
    {
        if (list.ValueKind == JsonValueKind.Array)
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object) yield return item;
    }

    private static bool HasMedia(JsonElement app) =>
        Objects(Field(app, "namespaces")).Any(ns => Text(ns, "name") == "urn:x-cast:com.google.cast.media");

    private static string? Artwork(JsonElement metadata)
    {
        foreach (var image in Objects(Field(metadata, "images")))
        {
            var url = Text(image, "url");
            if (ArtworkLoader.ParseUrl(url) != null) return url;
        }
        return null;
    }

    private void ClearMedia()
    {
        contentId = metadataItem = null;
        itemId = mediaSession = null;
        sampledAt = lastPositionAt = 0;
        Current = new(Current.Volume, Current.Muted, Current.App, null, null, null, null, "IDLE", null, null, 0);
    }

    public void ReadReceiver(JsonElement receiver)
    {
        var volume = Field(receiver, "volume");
        var level = Number(volume, "level");
        // Prefer an advertised media transport, but allow older speakers that omit namespaces.
        var app = Objects(Field(receiver, "applications"))
            .Where(a => Field(a, "isIdleScreen").ValueKind != JsonValueKind.True && Text(a, "transportId") != null)
            .OrderByDescending(HasMedia)
            .ThenBy(a => Objects(Field(a, "namespaces")).Any())
            .FirstOrDefault();
        string? transport = HasMedia(app) || !Objects(Field(app, "namespaces")).Any() ? Text(app, "transportId") : null;
        string? session = Text(app, "sessionId");
        if (transport == null || transport != Transport ||
            (appSession != null && session != null && appSession != session)) ClearMedia();
        appSession = transport == Transport ? session ?? appSession : session;
        Transport = transport;
        Current = Current with
        {
            Volume = level <= 1 ? level : null,
            Muted = Field(volume, "muted").ValueKind == JsonValueKind.True,
            App = Text(app, "displayName")
        };
    }

    public CastStatus ReadMedia(JsonElement statuses)
    {
        var media = Objects(statuses).OrderByDescending(s => Text(s, "playerState") switch
        {
            "PLAYING" => 3, "BUFFERING" or "PAUSED" or "LOADING" => 2, "IDLE" => 0, _ => 1
        }).FirstOrDefault();
        var state = Text(media, "playerState");
        if (media.ValueKind == JsonValueKind.Undefined || state == "IDLE")
        {
            ClearMedia();
            return Current;
        }

        var info = Field(media, "media");
        var session = Id(media, "mediaSessionId");
        var item = Id(media, "currentItemId");
        if (info.ValueKind != JsonValueKind.Object && item != null)
        {
            var queued = Objects(Field(media, "items")).FirstOrDefault(entry => Id(entry, "itemId") == item);
            info = Field(queued, "media");
        }
        var content = Text(info, "contentId") ?? Text(info, "entity");
        var metadata = Field(info, "metadata");
        var title = Text(metadata, "title") ?? Text(metadata, "songName");
        // Apple Music can reuse a transport and a media session across queue changes.
        var track = Text(metadata, "itemId") ?? Id(metadata, "itemId")?.ToString() ??
            Text(metadata, "trackNumber") ?? Id(metadata, "trackNumber")?.ToString();
        // Broadcasts and poll replies may supply different subsets of the same song.
        if ((session != null && mediaSession != null && mediaSession != session) ||
            (item != null && itemId != null && itemId != item) ||
            (content != null && contentId != null && contentId != content) ||
            (track != null && metadataItem != null && track != metadataItem) ||
            (title != null && Current.Title != null && title != Current.Title))
            ClearMedia();
        mediaSession = session ?? mediaSession;
        itemId = item ?? itemId;
        contentId = content ?? contentId;
        metadataItem = track ?? metadataItem;

        if (metadata.ValueKind == JsonValueKind.Object)
            Current = Current with
            {
                Title = title ?? Current.Title,
                Artist = Text(metadata, "artist") ?? Text(metadata, "artistName") ?? Text(metadata, "albumArtist") ??
                    Text(metadata, "subtitle") ?? Current.Artist,
                Album = Text(metadata, "albumName") ?? Text(metadata, "album") ?? Current.Album,
                ArtworkUrl = metadata.TryGetProperty("images", out _) ? Artwork(metadata) : Current.ArtworkUrl
            };
        var duration = Number(info, "duration") ?? Current.Duration;
        if (Text(info, "streamType") == "LIVE" || duration == 0) duration = null;
        var now = Stopwatch.GetTimestamp();
        var position = Number(media, "currentTime");
        if (position != null) lastPositionAt = now;
        else if (lastPositionAt != 0 && Stopwatch.GetElapsedTime(lastPositionAt, now) <= TimeSpan.FromSeconds(8))
            position = Current.PositionAfter(Stopwatch.GetElapsedTime(sampledAt, now));
        sampledAt = now;
        if (position > duration) position = duration;
        state ??= Current.PlayerState;
        var rate = Number(media, "playbackRate") ?? (state == Current.PlayerState ? Current.Rate : 1);
        Current = Current with { PlayerState = state, Duration = duration, Position = position, Rate = rate };
        return Current;
    }
}
