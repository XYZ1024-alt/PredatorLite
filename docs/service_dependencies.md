# Acer Service Dependencies

PredatorLite uses Acer components already installed on the target machine. It does not bundle Acer services, drivers, firmware, or installers.

## Runtime components

| Component | Role in PredatorLite | Requirement |
| --- | --- | --- |
| `AASSvc` | Acer Agent Service (`AcerCentralService.exe` / `AcerAgentService.exe`); owns localhost TCP `46933` for operating modes, fan control, GPU routing, lighting, and device settings on PredatorSense/NitroSense 5.x | Required for the corresponding service controls |
| `AcerServiceSvc` | Acer Service Component Service (serves vendor cloud telemetry/inventory/updates on localhost TCP `15152` on 5.x installations; retained in service inventory for compatibility) | Tracked in service inventory |
| `AcerLightingService` | Routes keyboard/logo lighting and related lighting service commands | Required for lighting controls |
| `ASMSvc` | Ordinary-user CPU/GPU temperature, frequency, load, memory, and fan telemetry on localhost TCP `46753` | Recommended for complete primary telemetry; limited fallbacks remain available |
| `AcerCCAgentSvis` | Local Acer Care Center WebSocket (`wss://localhost:4343/`) for ordinary-user 80% battery charge limit fallback (`BatteryHealthy`) and EC charge-cap maintenance | Required for battery charge limit when `BatteryControl` WMI is denied or absent |
| `AcerQAAgentSvis` | Local Quick Access WebSocket (`wss://localhost:5141/`) notifications for the physical performance Mode key | Optional; not needed for UI controls, standard shortcuts, or the PredatorSense launch key |
| `AcerApplicationBaseDriver_Device` | Acer ACPI/WMI bridge used by installed Acer services and WMI fallbacks | Required for Acer WMI functionality |

Missing components are treated as capability failures. PredatorLite keeps the affected controls read-only or unavailable instead of installing, starting, or replacing vendor components automatically.

## Explicit conflict management

The Settings page can explicitly disable and later restore the fixed conflict list. It does not grant hardware-write authorization; hardware writes still require a live backend capability probe.

`disable` targets only these components:

- `AcerDIAgentSvis`
- `AcerDeviceEnablingServiceV2`
- `PredatorService` (legacy service name; not installed on PredatorSense 5.x systems that ship `AASSvc`)
- the `\PredatorSenseLauncher` scheduled task

`AcerCCAgentSvis` is **not** disabled by default because it owns the ordinary-user Care Center battery-limit channel (`wss://localhost:4343/`) and maintains the 80% EC limit watchdog on models without accessible `BatteryControl` WMI. To preserve backward compatibility for users who previously disabled conflicts with an earlier release, `PredatorLite.ElevatedHelper` retains `AcerCCAgentSvis` in its fixed **restore** allowlist so existing `%ProgramData%\PredatorLite\service-backup.json` backups remain valid and restorable.

This action requires administrator approval. Before making changes, `PredatorLite.ElevatedHelper` records the original service start modes, running states, and launcher-task state in `%ProgramData%\PredatorLite\service-backup.json`. Restore uses only that backup and the fixed restore allowlist.

PredatorLite does not silently disable services during startup. The ordinary application process remains unelevated.

## Failure behavior

- If `AASSvc` (`127.0.0.1:46933`) is unavailable, service-only controls such as lighting and GPU routing remain unavailable.
- If `root\WMI` is unavailable or returns `AccessDenied` under `asInvoker`, battery charge limit falls back to `AcerCCAgentSvis` (`wss://localhost:4343/`), and keyboard backlight timeout falls back to `AASSvc` (`BACKLIGHT_30S`); controls with no working backend remain unavailable.
- If `ASMSvc` is unavailable, Windows counters and the restricted LibreHardwareMonitor reader may provide partial telemetry; missing Acer-only fields remain unavailable.
- If `AcerQAAgentSvis` is unavailable, the physical performance Mode key is disabled, but UI mode selection and `Ctrl+Alt+F12` continue to work.

No fixed RAM, CPU, temperature, or battery-life savings are claimed. Resource impact depends on the installed Acer software version, enabled PredatorLite features, polling sources, and hardware. Measure it on the target system when comparing configurations.
