# Hardware Safety Boundary

## Backend-based write authorization

PredatorLite is an independent, unofficial PredatorSense alternative. Hardware writes are authorized by a live backend capability probe on the current device, not by a Predator marketing-family match.

A write requires all of the following:

- the corresponding `AASSvc`/AcerService, Acer WMI, Acer Care Center (`wss://localhost:4343/`), or Windows display capability has been probed successfully;
- the operation remains within the profile's bounded values and transport policy.

The catalog contains the fully validated reference profile:

| Profile | Manufacturer aliases | Model | BIOS | Authorized controls |
| --- | --- | --- | --- | --- |
| `acer-predator-phn16-71-v1.20` | `Acer`, `Acer Incorporated` | `Predator PHN16-71` | `V1.20` | operating mode, fan, GPU MUX, battery health, lighting, individually probed device settings, advertised display rates |

Every other identity resolves to the generic `acer-generic-unverified` profile, which authorizes the same control surface with the same transports, read-back and FanGuard requirements. A matching Acer service or WMI class alone never creates write authorization: the probe must succeed on the current device.

Read-only CPU/GPU telemetry uses the ordinary-user Acer system monitor socket on `127.0.0.1:46753`. LibreHardwareMonitor is restricted to GPU and memory sensors. Its CPU backend remains disabled, so telemetry does not require a PawnIO ACL change, an elevated broker or a new privileged service.

## Allowed controls

| Control | Allowed values | Primary transport | Verification and recovery |
| --- | --- | --- | --- |
| Operating mode | Silent, Balanced, Performance, Turbo, Eco | `AASSvc`/AcerService, verified WMI fallback | AcerService/WMI read-back; matching startup state sends no Acer write |
| Fan mode | Auto, Max, Custom 20-100% | `AASSvc`/AcerService, documented WMI fallback | FanGuard lease for Max/Custom; mode read-back where available; failed bounded writes restore Auto |
| Graphics routing | Discrete direct `1`, Hybrid `2` (Advanced Optimus) or `0` (Optimus, per `SUPPORT_GPU_MODE_CAPABILITY` bitmask) | `AASSvc`/AcerService only | wire-value read-back; change reports reboot required |
| Battery health | 80% limit on/off | Acer battery WMI, `AcerCareCenter` (`wss://localhost:4343/`) fallback | status read-back (WMI or Care Center `BatteryHealthy` `Get`) |
| Keyboard/logo lighting | documented effects, colors, brightness | `AASSvc`/AcerService | keyboard write required; optional `device:4` logo write gated by live capability probe (both required when logo is supported, as on `PHN16-71`) |
| Device switches | only profile-authorized and individually probed writable functions | `AASSvc`/AcerService (including `BACKLIGHT_30S` fallback) or documented WMI | function-specific read-back where available; unsupported functions remain read-only |
| Refresh rate | modes enumerated by the active display | Windows display API | current-rate read-back; Overdrive failure attempts refresh-rate rollback |

Profile authorization does not replace live capability probing. A control is unavailable when its backend, function probe or read-back requirement is not satisfied.

## Automatic operating-mode restoration

Each primary-instance launch, AC/battery automation transition, and registered Windows resume may restore one operating mode after the target profile, identity, BIOS, current power state and a usable control backend have been read. The target is the last successfully selected non-Eco mode, except that enabled battery automation selects Eco while on battery. Unknown power with battery automation enabled causes no write.

A freshly read matching mode sends no Acer write and only synchronizes the Windows power overlay. A changed mode uses the same serialized setter and read-back verification as an interactive request. Resume notifications are coalesced and consumed once by the next fresh telemetry snapshot; a simultaneous power transition cannot trigger a second operating-mode attempt or replace the saved AC intent with firmware-reset state. A missing backend or an invalid saved enum value cannot bypass the write gate.

No fan, lighting, GPU-routing, battery or device setting is replayed by automatic restoration. The existing Silent/Eco safety transition may restore an active Custom fan mode to Auto before applying the operating mode; failure to verify Auto blocks the mode change.

## Explicitly excluded

- iGPU-only or Endurance modes
- disabling a display adapter in Windows
- user CPU/GPU overclocking
- PL1/PL2 or other power-limit modification
- undervolting
- PawnIO, IntelMSR or arbitrary EC access
- NVAPI writes
- BIOS or vBIOS writes and flashing tools
- firmware/ROM distribution

## Custom fan invariants

- Curve temperatures must increase.
- Fan speed cannot decrease as temperature rises.
- Speed is clamped to 20-100%.
- Both curves must reach 100% at 95 C.
- Runtime evaluation always forces 100% at or above 95 C.
- A missing temperature sensor is treated as 95 C while Custom mode is active.
- Max and Custom cannot be applied unless the current process has an active FanGuard lease.
- If the lease or heartbeat is lost, no further Custom write is allowed; FanGuard restores Auto within the five-second recovery window.

## Privilege and recovery boundaries

The main app remains ordinary-user and `asInvoker`. ElevatedHelper accepts only `disable|restore`, the fixed `\PredatorSenseLauncher` task, and the fixed `%ProgramData%\PredatorLite\service-backup.json` path. Its service allowlist is split into two compile-time sets: `disable` targets only `AcerDIAgentSvis`, `AcerDeviceEnablingServiceV2`, and `PredatorService` (never disabling `AcerCCAgentSvis`, which supplies the ordinary-user battery-limit fallback), while `restore` and backup validation accept those three plus legacy `AcerCCAgentSvis` entries so existing backups remain valid and restorable. Backup entries are revalidated before any elevated service operation. The helper has no hardware-protocol dependency.

Runtime `AESkey` values, derived `PacketId = 0` JWT signing keys, and challenge tokens are never logged or exported in diagnostic archives (`control-interfaces.json` exports metadata only).

FanGuard uses AcerService or WMI for Auto recovery without a profile check. Recovery failures are logged and never reported as verified success.

GPU routing remains AcerService-only and reboot-confirmed. No profile may add arbitrary EC/MSR/NVAPI, BIOS, vBIOS, firmware or ROM write paths.

## Validating a reference profile

A reference profile documents hardware that has been fully validated. It is used for diagnostics, regression coverage and the documented "fully tested" claim, not as a write gate. Recording a reference profile requires:

- exact manufacturer aliases, model and BIOS identity;
- OS/build and architecture metadata from the validation machine;
- independently authored protocol capture or observation evidence for every control;
- exact value mappings, capability probes and transport fallback rules;
- read-back behavior where supported;
- failure, partial-write and FanGuard recovery tests;
- manual validation on the exact model and BIOS;
- redacted evidence and an independent review record.

A target without this evidence is not recorded as a reference profile; devices outside the catalog fall back to the generic profile and remain usable through the same backend probe.
