# BlueSoundPanel

A lightweight, native **Windows 11 system-tray flyout** for one-click Bluetooth discovery, persistent pairing & tiered auto-re-pairing until you click **Disconnect**, verified **A2DP Stereo** audio switching, and quick Windows sound output & volume control.

## Why BlueSoundPanel?

Windows 11 separates Bluetooth scanning/pairing, stubborn device reconnection, and default audio switching across multiple settings pages—and frequently drops Bluetooth audio or defaults to low-quality Hands-Free (HFP) profiles.

**BlueSoundPanel** combines battle-tested Windows native APIs (`WinRT DeviceInformation.Pairing`, `KSPROPSETID_BtAudio`, and Core Audio `IPolicyConfig`) into a single click-to-open tray flyout:

- **One-Click Bluetooth Scan**: Discovers both **Bluetooth Classic (BR/EDR)** and **Bluetooth LE / LE Audio** devices, merging dual-mode headsets into a single card (`Audio only` filter on by default).
- **Tiered Persistent Watchdog ("Lock On Until Disconnect")**:
  - Automatically pairs unpaired devices (`ConfirmOnly`, `ConfirmPinMatch`, plus inline `ProvidePin` prompt for legacy speakers).
  - Sends `KSPROPERTY_ONESHOT_RECONNECT` directly to the Windows Bluetooth audio driver (`BthA2dp`), with WinRT RFCOMM/GATT link wake fallback.
  - Continuously monitors the connection and retries with bounded backoff (`2s -> 8s`) if it drops—**until you explicitly click Disconnect**.
  - **Tiered Auto Re-pair**: After 3 consecutive reconnect failures, checks whether the exact target MAC address is advertising in pairing mode; if so, unpairs the stale bond and freshly re-pairs without accidentally wiping a valid bond when headphones are simply turned off.
  - **Manual Force Re-pair**: One-click unpair → scan for target MAC → fresh pair → connect.
- **Verified A2DP Stereo Audio Switching**:
  - Maps Bluetooth devices to WASAPI playback endpoints via `PKEY_Device_ContainerId` (with normalized name fallback across re-pairs and deduplication of stale `NOTPRESENT`/`UNPLUGGED` entries).
  - Prefers **A2DP Stereo** over **Hands-Free AG Audio (HFP)**, switches **both** Default Multimedia and Default Communications endpoints via `IPolicyConfig`, and re-verifies against Windows profile-negotiation hijacks.
  - **Clean Disconnect**: Stops the watchdog, sends `KSPROPERTY_ONESHOT_DISCONNECT`, and restores your previous non-Bluetooth playback output (speakers/DAC).
- **Compact Windows 11 Sound Control**:
  - Quick playback output switcher + synchronized Master Volume slider and mute toggle.
  - Pin favorite Bluetooth devices to the top, collapsible live Activity Log, and optional **Start with Windows** (`--minimized`).

## Architecture

```mermaid
flowchart TD
    UI["TrayIconManager + FlyoutWindow (WPF)"] --> VM["FlyoutViewModel"]
    VM --> WD["ConnectionWatchdogService"]
    VM --> BT["BluetoothDiscoveryAndPairingService (WinRT)"]
    VM --> AU["AudioRoutingService (Core Audio + IPolicyConfig)"]
    WD --> BT
    WD --> KS["BtAudioKsInterop (KSPROPSETID_BtAudio)"]
    WD --> AU
```

## Build from Source

Requires Windows 10 (19041+) / Windows 11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/okelytax/BlueSoundPanel.git
cd BlueSoundPanel

# Run unit tests
dotnet test BlueSoundPanel.sln -c Release

# Publish executable
dotnet publish src/BlueSoundPanel/BlueSoundPanel.csproj -c Release -o publish
.\publish\BlueSoundPanel.exe
```

## Privacy & Security

BlueSoundPanel runs with standard user privileges (`asInvoker`), makes **zero** network requests, and performs MAC-verified auto-repairing. See [SECURITY.md](SECURITY.md) for the full security model.

## License

Released under the [MIT License](LICENSE).
