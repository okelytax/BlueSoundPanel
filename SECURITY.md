# Security Policy

## Security Model & Design Guarantees

**BlueSoundPanel** is designed to be a minimal-privilege, offline-only native Windows 11 utility:

- **Standard User Privileges (`asInvoker`)**: The application manifest explicitly specifies `asInvoker` and never requests UAC / Administrator elevation.
- **100% Offline & Zero Telemetry**: BlueSoundPanel makes zero outbound network connections, contains no analytics/crash-reporting endpoints, and stores preferences locally in `%LocalAppData%\BlueSoundPanel\settings.json`.
- **Safe Bluetooth Pairing & Re-pairing**:
  - Never silently pairs unsolicited nearby devices.
  - Pairing only occurs on the exact device explicitly selected by the user.
  - Tiered Auto Re-pair and Force Re-pair strictly verify the locked-on device's **normalized Bluetooth MAC address** (never auto-pairing based solely on a spoofable broadcast name).
  - Pairing PINs entered via the inline prompt are cleared immediately upon submission and are never logged or written to disk.
  - Untrusted Bluetooth device names have control characters stripped and length truncated before rendering or logging.
- **Memory-Safe Native Interop**:
  - Compiled with `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`.
  - COM interfaces (`IPolicyConfig`, `IDeviceTopology`, `IConnector`, `IKsControl`) use deterministic `Marshal.ReleaseComObject` cleanup and fixed `KSPROPSETID_BtAudio` properties (`0` reconnect, `1` disconnect) only.
- **Safe Startup Registration**:
  - Optional "Start with Windows" writes a quoted executable path (`"<full_path>.exe" --minimized`) to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` after verifying the file exists and ends with `.exe`.

## Supported Versions

| Version | Supported |
| ------- | --------- |
| `0.1.x` | Yes       |

## Reporting a Vulnerability

If you discover a security vulnerability in BlueSoundPanel, please report it privately using **GitHub Security Advisories** ("Report a vulnerability" under the Security tab of this repository) rather than opening a public issue. Please include reproduction steps, affected Windows 11 build, and potential impact.
