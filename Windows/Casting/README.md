# Music & speakers on Windows

Refresh while connected to the same private network as the Cast devices. Discovery requests IPv4 mDNS replies for `_googlecast._tcp.local` on the default multicast interface. A destination needs a matching service advertisement with an SRV port from its own local IP. Discovery does not sign in to Google or provision speakers.

## Follow playback from a phone

Start casting music on the phone. In **Music & speakers**, select the same device or group. This reads the existing session without interrupting it. While the page is open, Home Manager checks selected receivers roughly every two seconds. The elapsed time advances between readings and holds when playback pauses. The progress bar is read-only.

The Cast app supplies the song title, artist, album, cover and timing. Live streams may have no duration. Home Manager fetches covers into memory directly from public HTTPS image hosts supplied by the session. The image host sees the request from your PC. Missing or unavailable artwork falls back to the record illustration.

Select up to eight individual devices or one advertised group. **Now playing** identifies the displayed receiver, giving priority to one that is playing. Transport controls apply to the selection. Some apps can decline commands. For a single playing or paused destination the central button switches between **Pause** and **Play**.

The sliders follow speaker volume. A dash indicates an unknown level. **Mixed** indicates different levels and the master slider shows their average. To send a change, move a slider and choose **Apply**. Press **Esc** on the slider to discard an adjustment. Leaving the page also discards unapplied changes.

## Share audio from this PC

**Cast Windows audio** replaces existing playback and shares all sound from the default output, including notifications. Use a trusted private network and check the destination addresses first. A compatible mono or stereo output at 32, 44.1 or 48 kHz with 32-bit float or 16-bit PCM audio is required. Local playback continues. Navigation keeps the stream running. **Stop sharing** or closing Home Manager ends capture.

The Cast connection accepts the selected device's self-signed certificate. Discovery does not authenticate device identity. One WASAPI loopback capture feeds a live MP3 encoder. A temporary HTTP listener binds to each selected route's local address with a random port, a unique random path per receiver IP and a peer-IP allowlist. Audio on this local connection is unencrypted. No audio file is written. If Windows asks for firewall access, the receivers need inbound connectivity on the trusted private network. Do not expose the listener to the public internet.

Receiver delays vary. This implementation does not include AirPlay, per-app isolation, automatic local muting, track metadata or cross-device timing calibration. A failed receiver ends the session. After a route change or connection failure, refresh and start again. Groups that fetch from a different IP than the advertising coordinator may fail the allowlist check.

## Local checks

Run from the repository root.

```powershell
dotnet run --project Windows\CastTests
```

The tests check mDNS parsing, destination selection, Cast framing, playback status, track changes, artwork policy, volume, synthetic PCM encoding, URL rejection and a local HTTP stream. They never open a real WASAPI input, send a LAN query or change any receiver. Verification with a physical receiver and a supported Windows audio endpoint remains separate.
