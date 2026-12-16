using System.Text.Json;
using HomeManager.WindowsApp.Casting;

public static class StatusTests
{
    private static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);

    private static void Check(bool condition, string title)
    {
        if (!condition) throw new InvalidOperationException(title);
        Console.WriteLine("PASS " + title);
    }

    public static void Run()
    {
        var reader = new CastStatusReader();
        reader.ReadReceiver(Json("""
            {"volume":{"level":0.42,"muted":true},
             "applications":[{"displayName":"Idle","isIdleScreen":true,"transportId":"backdrop"},
                             {"displayName":"Other","transportId":"other","namespaces":[{"name":"custom"}]},
                             {"displayName":"Spotify","transportId":"spotify-1","sessionId":"abc",
                              "namespaces":[{"name":"urn:x-cast:com.google.cast.media"}]}]}
            """));
        Check(reader.Transport == "spotify-1" && reader.Current.App == "Spotify" &&
            reader.Current.Volume == .42 && reader.Current.Muted, "Select active Cast app and read muted speaker level");
        var song = reader.ReadMedia(Json("""
            [{"playerState":"IDLE"},{"mediaSessionId":9,"currentItemId":4,"playerState":"PLAYING",
              "currentTime":14.25,"playbackRate":1.5,"volume":{"level":0.2},
              "media":{"contentId":"track-a","duration":183.5,"streamType":"BUFFERED",
                       "metadata":{"title":"Track A","artist":"Artist","albumName":"Album","images":[
                         {"url":"file:///invalid"},{"url":"https://images.example/art.jpg"}]}}}]
            """));
        Check(song.Title == "Track A" && song.Artist == "Artist" && song.Album == "Album" &&
            song.ArtworkUrl == "https://images.example/art.jpg" && song.Volume == .42,
            "Phone playback metadata, image and device volume independent of stream gain");
        Check(song.PositionAfter(TimeSpan.FromSeconds(2)) == 17.25 &&
            song.PositionAfter(TimeSpan.FromMinutes(4)) == 183.5, "Media clock follows rate and stops at duration");

        reader.ReadReceiver(Json("""
            {"volume":{"level":0.06},"applications":[{"displayName":"Spotify","transportId":"spotify-1","sessionId":"abc"}]}
            """));
        var paused = reader.ReadMedia(Json("""
            [{"mediaSessionId":9,"currentItemId":4,"playerState":"PAUSED","currentTime":28}]
            """));
        Check(paused.PositionAfter(TimeSpan.FromSeconds(3)) == 28 && paused.Title == "Track A" &&
            paused.ArtworkUrl == song.ArtworkUrl && paused.Volume == .06 && !paused.Muted,
            "Partial updates preserve current song and stop progress while phone is paused");
        var next = reader.ReadMedia(Json("""
            [{"mediaSessionId":9,"currentItemId":5,"playerState":"BUFFERING","currentTime":0,
              "items":[{"itemId":4,"media":{"metadata":{"title":"Old"}}},
                       {"itemId":5,"media":{"metadata":{"title":"Track B","subtitle":"Singer"}}}]}]
            """));
        Check(next.Title == "Track B" && next.Artist == "Singer" && next.Album == null && next.ArtworkUrl == null &&
            next.Duration == null && next.PositionAfter(TimeSpan.FromSeconds(4)) == 0,
            "Changing queue entries clears prior artwork and timing while buffering");
        var live = reader.ReadMedia(Json("""
            [{"mediaSessionId":10,"playerState":"PLAYING","playbackRate":0,"currentTime":51,
              "media":{"streamType":"LIVE","duration":999999,"metadata":{"title":"Live"}}}]
            """));
        Check(live.Duration == null && live.PositionAfter(TimeSpan.FromSeconds(2)) == 51,
            "Live stream has no invented duration and zero rate stops the clock");
        var changed = reader.ReadMedia(Json("""[{"mediaSessionId":11,"playerState":"PLAYING"}]"""));
        Check(changed.Title == null && changed.Position == null && changed.Volume == .06,
            "New session drops old metadata but keeps device volume");
        var idle = reader.ReadMedia(Json("""[]"""));
        Check(idle.PlayerState == "IDLE" && idle.Title == null && idle.Position == null && idle.Volume == .06,
            "No active media still reports volume");
        reader.ReadMedia(Json("""[{"playerState":"PLAYING","media":{"metadata":{"title":"Old"}}}]"""));
        reader.ReadReceiver(Json("""
            {"volume":{"level":0},"applications":[{"displayName":"Player","transportId":"player-2"}]}
            """));
        Check(reader.Transport == "player-2" && reader.Current.Title == null && reader.Current.Volume == 0,
            "Transport change clears the previous app and preserves a real zero volume");
        var bad = reader.ReadMedia(Json("""
            [{"mediaSessionId":42,"currentTime":-3,"playerState":"PLAYING","media":{"duration":1e300,
              "metadata":{"images":[null,{"url":"file:///private"},{"url":"https://user@images.example/"},{"url":4}]}}}]
            """));
        Check(bad.Position == null && bad.Duration == null && bad.ArtworkUrl == null,
            "Malformed timings and invalid artwork URLs are ignored");
        var apple = reader.ReadMedia(Json("""
            [{"mediaSessionId":44,"playerState":"PLAYING","currentTime":37,"currentItemId":1,
              "media":{"contentId":"stable","duration":175,"metadata":{"itemId":"one","trackNumber":1,
              "songName":"First","artistName":"Example","albumName":"Album","images":[{"url":"https://images.example/one"}]}}}]
            """));
        Check(apple.Title == "First" && apple.Artist == "Example" && apple.Album == "Album" &&
            apple.PositionAfter(TimeSpan.FromSeconds(1)) == 38, "Apple Music alternate metadata fields");
        var moved = reader.ReadMedia(Json("""
            [{"mediaSessionId":44,"playerState":"PLAYING","currentItemId":1,
              "media":{"contentId":"stable","metadata":{"itemId":"two","songName":"First","artistName":"Other"}}}]
            """));
        Check(moved.Position == null && moved.Duration == null && moved.ArtworkUrl == null && moved.Artist == "Other",
            "Apple Music item change clears stale timing even with a reused title and content identifier");
        reader.ReadReceiver(Json("""
            {"volume":{"level":12},"applications":[{"transportId":"non-media","namespaces":[{"name":"custom"}]}]}
            """));
        Check(reader.Transport == null && reader.Current.Volume == null,
            "Unsupported receiver app and invalid level do not fabricate playback state");

        reader.ReadReceiver(Json("""{"applications":[{"transportId":"player"}]}"""));
        var broadcast = reader.ReadMedia(Json("""
            [{"playerState":"PLAYING","currentTime":12,"media":{"duration":120,
              "metadata":{"title":"Song","artist":"Artist","images":[{"url":"https://192.168.0.4/a"},
              {"url":"http://images.example/a"},{"url":"https://images.example/b"}]}}}]
            """));
        Check(broadcast.ArtworkUrl == "https://images.example/b", "Skip unsupported artwork before a public HTTPS cover");
        reader.ReadReceiver(Json("""{"applications":[{"transportId":"player","sessionId":"abc"}]}"""));
        var details = reader.ReadMedia(Json("""
            [{"mediaSessionId":77,"currentItemId":3,"media":{"contentId":"song","metadata":{"albumName":"Record"}}}]
            """));
        Check(details.Title == "Song" && details.Artist == "Artist" && details.Album == "Record" &&
            details.ArtworkUrl == broadcast.ArtworkUrl && details.Duration == 120 && details.PlayerState == "PLAYING",
            "Identifiers and partial metadata arriving later preserve the playing track");
        var noCover = reader.ReadMedia(Json("""[{"media":{"metadata":{"images":[]}}}]"""));
        Check(noCover.ArtworkUrl == null && noCover.Title == "Song", "Explicit empty artwork list clears only the cover");
    }
}
