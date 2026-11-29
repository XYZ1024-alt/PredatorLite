# Acer Platform Interfaces

This document describes the `AASSvc` / AcerService, Acer system-monitor, Acer Care Center, Quick Access, WMI, and input interfaces currently used by PredatorLite. Hardware writes are gated by live backend capability probes and bounded policies in [`hardware-safety.md`](hardware-safety.md); interoperability provenance is recorded in [`protocol-provenance.md`](protocol-provenance.md).

## Code references

Protocol identifiers and clients are centralized in:

- `src/PredatorLite.Platform.Windows/Acer/AcerProtocol.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerServiceClient.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerAgentAuth.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerAesConfig.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerSystemMonitorClient.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerCareCenterClient.cs`
- `src/PredatorLite.Platform.Windows/Acer/AcerWmiClient.cs`
- `src/PredatorLite.Platform.Windows/Acer/LightingPayloadFactory.cs`

Do not scatter raw packet IDs, service function names, WMI methods, sensor IDs, or power-overlay GUIDs through UI code.

## Installed Acer components

| Component | PredatorLite use |
| --- | --- |
| `AASSvc` | Acer Agent Service (`AcerCentralService.exe` / `AcerAgentService.exe`); owns the localhost command socket on TCP `127.0.0.1:46933` for operating modes, fan control, GPU routing, lighting, and device settings on PredatorSense/NitroSense 5.x |
| `AcerServiceSvc` | Acer Service Component Service (serves vendor cloud telemetry/inventory/updates on TCP `127.0.0.1:15152` on 5.x stacks; tracked in service inventory for compatibility) |
| `AcerLightingService` | Keyboard/logo lighting and related service routing |
| `ASMSvc` | Ordinary-user primary telemetry on TCP `46753` |
| `AcerCCAgentSvis` | Local Acer Care Center WebSocket (`wss://localhost:4343/`) for ordinary-user 80% battery charge limit fallback when `root\WMI` `BatteryControl` is unavailable or denied |
| `AcerQAAgentSvis` | Optional physical performance Mode-key notification channel (`wss://localhost:5141/`) |
| `AcerApplicationBaseDriver_Device` | Acer ACPI/WMI bridge used by installed services and WMI fallbacks |

The fixed conflict list and explicit administrator workflow are documented in [`service_dependencies.md`](service_dependencies.md). No service or scheduled task is changed during normal startup.

## `AASSvc` / AcerService TCP

Host: `127.0.0.1`

| Port | Owner | Purpose |
| --- | --- | --- |
| `46933` | `AASSvc` | Hardware command & dynamic capability socket |
| `46753` | `ASMSvc` | Acer system-monitor telemetry socket |
| `4343` | `AcerCCAgentSvis` | Care Center WebSocket (`wss://localhost:4343/`) for `BatteryHealthy` charge limit |
| `5141` | `AcerQAAgentSvis` | Quick Access WebSocket (`wss://localhost:5141/`) for physical performance Mode key |

Note: TCP `15152` (`AcerServiceSvc`) is Acer's vendor cloud/inventory endpoint on 5.x installations and is not a hardware-control channel.

Command packets on port `46933` use this frame:

```text
0..3   ASCII "ACER"
4..7   uint32 little-endian packet ID
8..n   JSON payload, optionally AES-ECB (PKCS7) encrypted
```

### Persistent session and unsolicited events

`AcerServiceClient` maintains a persistent TCP connection to `127.0.0.1:46933` serialized by its command gate. Because `AASSvc` can emit unsolicited event JSON objects (`{"Function":"...","Parameter":{...}}` without `"request"`/`"result"`) on an open stream, incoming frames are parsed as individual top-level JSON objects by brace depth: unsolicited events are drained, responses are matched case-insensitively on `"request"` (accepting `"request": null` on packet `40` when `"result"` is present), and timeouts or I/O errors reset the socket.

### AES configuration precedence and fallback

Transport AES applies uniformly across all port `46933` packet IDs (`0`, `10`, `20`, `30`, `40`, `100`):

1. Read `HKLM\SOFTWARE\OEM\AcerAgentService` (64-bit registry view first, then 32-bit `WOW6432Node`):
   - `SupportAES` (`0`) -> start in plaintext.
   - `SupportAES` (non-zero) -> use adjacent `AESkey` (16/24/32 ASCII bytes), falling back to `HKCU\Software\Acer\XSense\AESkey` if absent.
2. If `HKLM\...\SupportAES` is absent -> check legacy `HKCU\Software\Acer\XSense\AESkey` (preserving `PHN16-71` behavior); if absent, start in plaintext.
3. Runtime fallback: if an AES request is rejected or fails decryption/JSON parsing because the service speaks plaintext, reset the socket, retry once in plaintext, and latch plaintext for the session on success.

Key values are read only at runtime and are never committed, logged, or included in diagnostic exports.

### Per-connection `PacketId = 0` authentication (PredatorSense 5.1+)

Newer `AASSvc` builds reject unauthenticated commands on port `46933` with `result = "5"` and bind authentication to the open TCP connection:

1. Start unauthenticated so legacy non-auth builds (such as `PHN16-71` V1.20) incur zero extra handshakes.
2. When a request returns `result = 5`, perform the `PacketId = 0` challenge handshake on the persistent socket:
   - Send `{"Function":"Request_Challenge"}` -> receive top-level `Nonce` and `Expire` (positive integer seconds).
   - Derive an 18-character HS256 signing key from unmodified `HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemProductName` (fallback `Win32_ComputerSystem.Model`) and local wall-clock `((Hour + 21) * Day)`, then sign JWT claims `{iat, exp, nonce}`.
   - Send `{"Function":"Challenge","Nonce":"...","Token":"..."}` -> verify `{"request":"Challenge","result":"0"}`.
3. Latch authenticated mode for the client session, replay the rejected request once on that socket, and renew before `Expire` or on reconnect.

### Packet IDs and functions

Packet IDs used by PredatorLite:

| ID | Purpose |
| ---: | --- |
| `0` | Initialization: `Request_Challenge` / `Challenge` auth and `SUPPORT_*` capability queries |
| `10` | `GET_MONITOR_DATA` telemetry |
| `20` | `GET_UPDATED_DATA` state queries |
| `30` | `GET_CONNECTED_DEVICE` lighting device enumeration |
| `40` | `GET_LIGHTING_EFFECT_CAPABILITY` lighting effect capabilities |
| `100` | `SET_DEVICE_DATA` bounded hardware writes |

Dynamic capability queries (`PacketId = 0`/`30`/`40`):

`SUPPORT_OPERATING_MODE_CAPABILITY`, `SUPPORT_FAN_CONTROL`, `SUPPORT_GPU_MODE_CAPABILITY`, `SUPPORT_LCD_OVERDRIVE`, `SUPPORT_KEYBOARD_INFO`, `SUPPORT_AUDIO_MODE`, `GET_CONNECTED_DEVICE`, `GET_LIGHTING_EFFECT_CAPABILITY` (`VERSION` is optional and never gates availability because some `AASSvc` builds ignore it).

Set functions used by the platform layer:

`LIGHTING`, `OPERATING_MODE`, `FAN_CONTROL`, `WIN_KEY`, `STICKY_KEY`, `BOOT_SOUND`, `LCD_OVERDRIVE`, `GPU_MODE`, `PANEL_DFR_MODE`, `SOUND_MODE`, `BACKLIGHT_30S`

Query functions include:

`OPERATING_MODE`, `FAN_CONTROL`, `LIGHTING`, `GPU_MODE`, `WIN_KEY`, `STICKY_KEY`, `BOOT_SOUND`, `LCD_OVERDRIVE`, `PANEL_DFR_MODE`, `SOUND_MODE`, `BATTERY_BOOST`, `BACKLIGHT_30S`

`BACKLIGHT_30S` provides an ordinary-user `AASSvc` fallback for keyboard backlight timeout when `APGeAction` WMI returns `AccessDenied`. Every write passes the live backend capability gate and uses read-back verification where the endpoint exposes a query.

## Acer WMI

Namespace: `root\WMI`

| Class | PredatorLite use |
| --- | --- |
| `AcerGamingFunction` | Operating-mode fallback, fan behavior/speed fallback, sensor reads, and LCD-overdrive fallback |
| `APGeAction` | Keyboard-backlight timeout query/write |
| `BatteryControl` | Battery charge-limit query/write |

Primary methods are defined in `AcerProtocol` and invoked through `AcerWmiClient`. On Windows 11 with modern Acer DCH drivers, `root\WMI` dynamic data-block ACLs commonly deny ordinary-user (`asInvoker`) enumeration with `AccessDenied` (`0x80041003`). PredatorLite never requests elevation for WMI; it records per-class probe results in diagnostics and falls back to ordinary-user service endpoints (`AASSvc` on `46933` and `AcerCCAgentSvis` on `4343`) where supported.

## Operating modes

| Mode | Acer value |
| --- | ---: |
| Silent | `0x00` |
| Balanced | `0x01` |
| Performance | `0x04` |
| Turbo | `0x05` |
| Eco | `0x06` |

`AASSvc` is attempted first. `AcerGamingFunction.SetGamingMiscSetting` is the documented fallback when WMI is accessible. Successful changes also select the matching Windows efficiency, balanced, or performance overlay.

## GPU routing

| Wire value | Bitmask bit (`SUPPORT_GPU_MODE_CAPABILITY`) | UI mode | Notes |
| ---: | ---: | --- | --- |
| `0` | Bit 0 (`1`) | Hybrid | Optimus / hybrid path (used on models without bit 2) |
| `1` | Bit 1 (`2`) | Discrete | Direct discrete GPU path; requires restart |
| `2` | Bit 2 (`4`) | Hybrid | Automatic / Advanced Optimus (preferred Hybrid write value when bit 2 is set or capability mask is unavailable, preserving `PHN16-71` behavior) |

Read-back accepts `0` or `2` as `Hybrid` and `1` as `Discrete`, and verifies writes against the exact wire integer sent. PredatorLite does not expose iGPU-only/Endurance routing, disable a Windows display adapter, or perform NVAPI writes.

## Battery charge limit (`AcerCCAgentSvis` fallback)

When `root\WMI` `BatteryControl` is unavailable or denied under `asInvoker`, PredatorLite probes and controls the 80% battery charge limit through `AcerCCAgentSvis` over `wss://localhost:4343/` (`AcerCareCenterClient`):

- Uses the same self-signed localhost TLS validation and AES-128-ECB handshake family as Quick Access, with `Question = "AcerCareCenterFunctionalityTests_HandshakingQuestion"`.
- Queries state with `{"PacketType":2,"Version":1,"Session":"<guid>","Command":"BatteryHealthy","Action":"Get"}` and reads `PacketType = 3` `Result.Value`: `0` = Optimized 80% (`true`), `1` = Full 100% (`false`), `2` = Adaptive (`false`).
- Updates state with `Action = "Set"` and inverted `Param1` (`0` = enable 80% limit, `1` = disable limit / Full), then verifies via `Get` read-back. Unsolicited frames with non-matching `Session` IDs are skipped, and `PacketType = 9` error replies fail cleanly.

## Persistence

Application settings are stored in `%LocalAppData%\PredatorLite\settings.json` using temporary-file replacement and a `.bak` backup. On each primary-instance launch, PredatorLite restores only the saved non-Eco operating mode, or Eco when battery automation requires it, after the live backend capability probe succeeds. Fan, lighting, GPU-routing, charge-limit and device-setting selections are not replayed.

Service-conflict backups are stored separately at `%ProgramData%\PredatorLite\service-backup.json` and are accessible only through the fixed elevated-helper command surface.

## Physical performance Mode key

The performance Mode key uses Acer Quick Access over `wss://localhost:5141/`. `QuickAccessModeKeySource` authenticates with fixed localhost protocol constants and subscribes to `FunctionQuery` / `KeyEvent` notifications. These constants are interoperability values, not user credentials.

This channel requires `AcerQAAgentSvis`. If it is unavailable, users can still select modes through the UI or `Ctrl+Alt+F12`.

## PredatorSense launch key

The separate PredatorSense launch key is a keyboard input, not a Quick Access notification. On the current PHN16-71 profile it arrives with scan code `0x75`. While PredatorLite is running, its low-level keyboard listener consumes physical transitions and toggles the main window once on key release. Injected and Unicode packet events are deliberately ignored.

PredatorLite does not install a system launcher for this key and does not modify `PredatorSenseLauncher` automatically. The key cannot cold-start PredatorLite after the process exits. The explicit conflict-management action remains available if an Acer software version launches PredatorSense through a separate channel.
