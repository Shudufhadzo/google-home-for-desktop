# Home Manager for Windows

Home Manager is an independent app. It does not sign in to Google Home or import a Google account's device list.

## Your home

Start the app on the same trusted network as your devices. **Refresh** (F5) checks IPv4 gateways, SSDP/UPnP descriptions and local Google Cast advertisements. A listed device may have no controls. Use **Add device** (Ctrl+N) to save a management address for a router or extender. Opening a page launches your default browser. Check the destination before entering credentials.

The navigation pane collapses to icons when the window narrows. Use the menu button beside the app icon to show or hide the pane. Choose **Grid view** or **List view** above the devices. Home Manager remembers your choice on this PC. Until you choose, a single device uses a full row and larger collections use the grid.

Press Ctrl+F to search and Esc to clear the search. Search filters the open device view. Searching from Music or Connections opens Your home. Right-click a card to rename a device or change its favourite status.

Open a device card to set its display name or room. Clearing the display name restores the advertised name. Assigned rooms appear in the sidebar. Search works with the device name, alias, room, entity ID and address. The star on each card toggles its favourite status. Rooms and favourites belong to this PC.

## Home Assistant

Use **Connections → Connect Home Assistant**. Enter the root server address including its port, and a long-lived access token from the Home Assistant profile. Prefer HTTPS. HTTP works for private IP addresses, loopback or .local hosts and exposes the token to network observers. The app does not follow redirects.

Home Manager encrypts the server address and token together under the current Windows account using Windows Data Protection. **Disconnect** removes the local encrypted credential. Revoke the token in Home Assistant if required. User preferences and management addresses are stored separately as local JSON in `%LOCALAPPDATA%\Shudu\HomeManager`.

The app polls states and available services every ten seconds. A failed refresh preserves the last displayed states and disables commands. Available actions depend on domain, supported features and advertised services. Light brightness, fan speed, volume and thermostat adjustments are available in device details when supported. Actions take effect immediately. **Save** applies only to local preferences.

## Music & speakers

Select up to eight individual Cast receivers or one group. Selecting the same destination as your phone shows the current Cast session and follows changes automatically. **Now playing** displays available title, artist, album, cover, playback state, time and speaker volume. The timeline is read-only. See [Cast playback](Casting/README.md) for details on missing information and how covers are fetched.

**Cast Windows audio** replaces existing music with the default Windows output, including notifications. Start sharing only when you trust the destinations and the network. The local output stays active. Use **Stop sharing** before changing destinations.

Windows audio sharing has no per-song details or artwork. The Windows app also lacks macOS AirPlay routing, per-app Apple Music capture, automatic song-boundary synchronisation and general Bonjour browsing beyond Cast. A receiver's firmware, audio buffering, network configuration and firewall permissions may affect discovery and playback.

## Development checks

From the repository root with .NET 8 and Python 3 on PATH, run `dotnet run --project Windows/Tests/HomeTests.csproj`. This starts the same loopback-only Python fixture used by the macOS project on a temporary port. The tests use synthetic devices and dismiss the child process afterward.

For a manual UI check, start `python Scripts/mock-home-hub.py` in a terminal. Use the printed address and synthetic token in Connections. Toggle the demo desk light, apply a brightness setting, assign a room and check that the offline bulb offers no actions. Stop the fixture and wait for the next poll to confirm stale controls are disabled. Disconnect afterward. This check does not establish compatibility with physical devices.
