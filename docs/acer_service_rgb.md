# AcerService RGB

PredatorLite controls keyboard and optional chassis logo lighting through the `AASSvc` command endpoint on `127.0.0.1:46933` (routed through `AcerLightingService`). The validated reference lighting profile is `acer-predator-phn16-71-v1.20`; other models use the generic profile gated by live capability probes.

Broader platform behavior and provenance are documented in [`acer_wmi_documentation.md`](acer_wmi_documentation.md) and [`protocol-provenance.md`](protocol-provenance.md).

## Code path

```text
LightingPage / HomePage
  -> MainViewModel.ApplyLightingAsync
  -> IPredatorPlatform.SetLightingAsync
  -> LightingPayloadFactory
  -> AcerServiceClient.SetAsync
  -> AASSvc packet 100, Function="LIGHTING"
```

`AcerLightingService` and `AASSvc` must remain available. If lighting cannot be probed through the service, PredatorLite reports lighting as unsupported and does not attempt a fallback hardware write.

## Protocol

| Item | Value |
| --- | --- |
| Host | `127.0.0.1` |
| Port | `46933` (`AASSvc`) |
| Packet magic | `ACER` |
| Capability packets | `0` (`SUPPORT_KEYBOARD_INFO`), `30` (`GET_CONNECTED_DEVICE`), `40` (`GET_LIGHTING_EFFECT_CAPABILITY`) |
| Query packet | `20` (`LIGHTING`, optionally with `Parameter: {"device": 4}` for logo probing) |
| Set packet | `100` (`LIGHTING`) |
| Authentication | Optional per-connection `PacketId = 0` `Request_Challenge` / `Challenge` HS256 JWT (PredatorSense 5.1+) |
| Encryption | Optional AES-ECB using `HKLM\SOFTWARE\OEM\AcerAgentService` (`SupportAES` / `AESkey`) or legacy `HKCU\Software\Acer\XSense\AESkey` |

Registry AES keys and runtime JWT tokens are never committed, logged, or included in diagnostic exports.

## Dynamic device, logo, and per-key detection

During capability probing, PredatorLite inspects the machine's live lighting topology rather than assuming every chassis matches the `PHN16-71`:

- **Keyboard layout (`PacketId = 0` `SUPPORT_KEYBOARD_INFO` & `PacketId = 30` `GET_CONNECTED_DEVICE`)**:
  - `SUPPORT_KEYBOARD_INFO` reports `keyboard_led_type` (`0` = per-key RGB, `1` = single-zone/monochrome, `3` = 3-zone, `4` = 4-zone RGB) and `keyboard_backlight_color_control` / `backlight_color_control` (`0` = none, `1` = fixed-color, `2` = RGB).
  - `GET_CONNECTED_DEVICE` enumerates connected lighting devices (`device_type = 5` identifies the keyboard) and their `vector_of_modes` (for example, `DIRECT.maximum_number_of_colors == 4` confirms 4-zone RGB, whereas `> 4` or `keyboard_led_type == 0` indicates per-key USB HID keyboards such as `PH16-73` and `PT14-52T`).
- **Optional chassis logo (`device: 4`)**:
  - PredatorLite probes `PacketId = 20` `{"Function":"LIGHTING","Parameter":{"device":4}}` (and non-keyboard entries from `GET_CONNECTED_DEVICE`) to set `LogoLightingAvailable`.
  - On models without a `device: 4` logo LED, the logo toggle is disabled (`LogoLightingAvailable = false`) and `SetLightingAsync` writes only the keyboard payload instead of failing the entire lighting apply. On systems where `device: 4` is supported (such as the reference `PHN16-71`), both keyboard and logo writes are sent and verified.

## Supported keyboard effects

| UI mode | Acer effect | `subindex."1"` | `subindex."2"` |
| --- | --- | --- | --- |
| Static | `STATIC` | `STATIC` | `STATIC` |
| Breathing | `BREATHING` | `BREATHING` | `BREATHING` |
| Neon | `NEON` | `NEON` | `NEON` |
| Wave | `WAVE` | `WAVE` | `NEON` |
| Ripple | `SHIFTING` | `SHIFTING` | `STATIC` |
| Zoom | `ZOOM` | `ZOOM` | `STATIC` |
| Snake | `METEOR` | `METEOR` | `STATIC` |
| Disco | `TWINKLING` | `TWINKLING` | `BREATHING` |

The vendor UI may use different display labels; the values above are the wire identifiers used by PredatorLite.

## Payload rules

Dynamic keyboard effects use `device: 0`, `duration: 3`, `colortype: 1`, brightness `1..5`, speed `1..5`, one normalized `#RRGGBB` primary color, and direction `1..4`.

Four-zone static lighting uses `device: 1` and an `LEDs` array containing exactly four normalized zone colors. Logo lighting uses `device: 4`; disabling the logo sends brightness `0`.

Do not add arbitrary fields or effect identifiers without a captured request/response pair, read-back behavior, failure testing, and a target-specific capability gate.

## Persistence and query behavior

Packet `20` with `{"Function":"LIGHTING"}` is used only to probe/query the service state. PredatorLite preferences are stored in `%LocalAppData%\PredatorLite\settings.json`. Lighting preferences are not replayed as hardware writes during startup; the only automatically restored hardware selection is the separately profile-authorized operating mode.
