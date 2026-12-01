<p align="right">
  <b>English</b> | <a href="README.zh-CN.md">简体中文</a>
</p>

<div align="center">
  <img src="src/PredatorLite.App/Assets/PredatorLiteFluent.png" alt="PredatorLite icon" width="96" height="96" />
  <h1>PredatorLite</h1>
  <p><strong>A lightweight, ordinary-user, safety-first PredatorSense alternative for Acer Predator laptops.</strong></p>
  <p>
    <a href="https://github.com/XYZ1024-alt/PredatorLite/releases"><img src="https://img.shields.io/badge/release-v1.3.1-0284C7" alt="Release v1.3.1" /></a>
    <a href="https://github.com/XYZ1024-alt/PredatorLite/actions/workflows/build.yml"><img src="https://github.com/XYZ1024-alt/PredatorLite/actions/workflows/build.yml/badge.svg" alt="Build CI" /></a>
    <img src="https://img.shields.io/badge/Windows%2011-24H2%20x64-0078D4" alt="Windows 11 24H2 x64" />
    <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License" /></a>
  </p>
  <p>
    <a href="#download-and-installation">Download</a> ·
    <a href="#features">Features</a> ·
    <a href="#compatibility">Compatibility</a> ·
    <a href="#safety-model">Safety Model</a> ·
    <a href="#acer-service-dependencies">Dependencies</a> ·
    <a href="#building-from-source">Build</a>
  </p>
</div>

<p align="center">
  <img src="docs/images/readme-en.png" alt="PredatorLite screenshot (English UI)" width="840" />
</p>

PredatorLite is an independent, unofficial Windows 11 control utility for Acer Predator devices. Built with WinUI 3 and Fluent 2 styling on .NET 10, it delivers operating modes, fan curves, RGB lighting, GPU routing, display and battery controls, and live hardware monitoring using standard user privileges—authorizing hardware writes through live backend capability probes rather than blind firmware writes.

> [!NOTE]
> PredatorLite is not an official Acer product and is not affiliated with or endorsed by Acer. Hardware control carries inherent risk; review the [hardware safety boundaries](docs/hardware-safety.md) before use.

## Download and Installation

PredatorLite is distributed through two alternative channels built from the same version and source commit for every Stable release:

| | [GitHub Releases](https://github.com/XYZ1024-alt/PredatorLite/releases) | [Microsoft Store (`9PBFRHTRXL2Q`)](https://apps.microsoft.com/detail/9PBFRHTRXL2Q) |
| --- | --- | --- |
| **Release channels** | Stable, RC, and Beta | Stable only |
| **Package format** | Inno Setup installer (`.exe`) and Portable ReadyToRun `.zip` (with `.sha256` sidecars) | MSIX package (`.NET 10` self-contained) |
| **Runtime prerequisites** | Requires [.NET 10 Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0) and [Windows App Runtime 2.3 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) | Managed automatically by Microsoft Store |
| **Updates** | Manual in-app Stable check with SHA-256 verified Setup download | Automatic via Microsoft Store |
| **Conflict-service management** | Included (`PredatorLite.ElevatedHelper`, requires installation in a protected folder such as `%ProgramFiles%\PredatorLite`) | Removed (no elevated helper packaged) |
| **FanGuard safety watchdog** | Included (`PredatorLite.FanGuard.exe`) | Included (`PredatorLite.FanGuard.exe`) |
| **Startup integration** | `HKCU\...\Run\PredatorLite` | Packaged `PredatorLiteStartup` StartupTask |

**Installation notes:**

- **Operating system:** Native x64 **Windows 11 24H2 (build 26100+)** is required. ARM64 and x86 systems are not supported.
- **Installer vs. portable ZIP:** The GitHub Inno Setup installer requests administrator approval to install into `%ProgramFiles%\PredatorLite` so an unprivileged process cannot substitute `PredatorLite.ElevatedHelper.exe`; once installed, **PredatorLite itself always runs as an ordinary user (`asInvoker`)**. For the portable ZIP, keep the entire extracted folder intact (do not copy only `PredatorLite.exe`); elevated conflict management is intentionally blocked from user-writable directories.
- **SmartScreen & SHA-256 verification:** Windows may show a SmartScreen reputation prompt on the first launch of a newly published GitHub release. Always verify the downloaded `.exe` or `.zip` against its matching `.sha256` sidecar file before running (`Get-FileHash <file> -Algorithm SHA256`).
- **Channel isolation:** Microsoft Store certification can take up to three business days, so a Stable GitHub release and Store listing may publish separately. Simultaneous execution across channels is blocked, and settings do not migrate between them. See the [privacy policy](PRIVACY.md) and [Microsoft Store submission guide](docs/store-submission.md).

## Features

| Area | Capabilities |
| --- | --- |
| **Fluent 2 WinUI 3 UI** | Layered Fluent 2 cards over Mica BaseAlt (Desktop Acrylic fallback) with adaptive Dark, Light, and High Contrast themes, updated Fluent 2 app icon, 5-tab bottom navigation (`Home`, `Cooling`, `Lighting`, `Monitor`, `Settings`), and live Simplified Chinese / English switching. |
| **Operating Modes & Automation** | `Silent`, `Balanced`, `Performance`, and `Turbo` mode tiles on Home, plus automatic `Eco` mode on battery and automatic AC/battery refresh-rate switching. Restores only the saved operating mode on startup and Windows resume. |
| **Thermal & Fan Control** | `Auto`, `Max`, and `Custom` fan modes with a live vector CPU/GPU fan curve chart (displaying a real-time temperature marker), inline monotonicity/range validation (`20–95 °C`, `20–100%`, locked `95 °C / 100%` safety endpoint), and `FanGuard` watchdog recovery. |
| **Graphics, Display & Battery** | `Hybrid graphics` / `Discrete GPU direct` MUX switching with restart confirmation (`Discrete = 1`; `Hybrid = 2` Advanced Optimus or `0` Optimus per `SUPPORT_GPU_MODE_CAPABILITY` bitmask with exact wire-value read-back), active display refresh-rate selector, **LCD Overdrive** toggle (with automatic refresh-rate rollback on failure), and **80% battery charge limit**. |
| **Keyboard & Logo Lighting** | Interactive four-zone static keyboard deck and unified primary-color preview across 8 effects (`Static`, `Breathing`, `Neon`, `Wave`, `Ripple`, `Zoom`, `Meteor`, `Twinkling`), brightness (`1–5`), dynamic animation speed (`1–5`), direction (`1–4`), and dynamically probed optional chassis logo lighting (`device: 4`). |
| **Live Telemetry & OSD** | Grouped CPU (temperature, load, clock, fan RPM), GPU (temperature, load, power, clock, fan RPM), and System (RAM, VRAM, battery, power source, refresh rate, active modes) cards with stale-data detection, plus an optional topmost click-through performance OSD. Works as an ordinary user under Windows Memory Integrity (HVCI). |
| **Window, Tray & Hotkeys** | Auto-docks to the bottom-right corner of the monitor containing the cursor whenever summoned, closes to the system tray, single-instance activation, global hotkeys (`Ctrl+Alt+F11` show/dock window, `Ctrl+Alt+F12` cycle modes), dedicated **PredatorSense key** takeover while running, and optional physical **Mode key** support. |
| **Services & Diagnostics** | Read-only Acer service inventory, GitHub-only explicit conflicting-service backup/disable/restore, local log folder shortcut, and redacted diagnostics ZIP export. |

> [!IMPORTANT]
> **Explicitly out of scope:** PredatorLite does **not** provide CPU/GPU overclocking, undervolting, PL1/PL2 power-limit modification, iGPU-only / Endurance mode, Windows display-adapter disabling, PawnIO/IntelMSR/arbitrary EC access, NVAPI writes, BIOS/vBIOS flashing, or vendor firmware/ROM distribution. It contains no ads, analytics, accounts, cloud sync, or automatic diagnostic uploads.

## Compatibility

Hardware writes are authorized per control by a **live backend capability probe** (`AASSvc`/AcerService, Acer WMI, Acer Care Center `wss://localhost:4343/`, or Windows display API) on the current device—never by a marketing-name match alone.

- **Fully validated reference profile (`acer-predator-phn16-71-v1.20`):**
  - **Device:** Acer Predator PHN16-71
  - **BIOS:** V1.20
  - **OS:** Windows 11 24H2 (build 26100+) x64
- **Other Acer Predator models & BIOS versions (`acer-generic-unverified`):**
  - Other devices automatically resolve to the generic profile with the same control surface, PredatorSense 5.x `AASSvc` (`127.0.0.1:46933`) challenge-JWT/AES support, dynamic capability probes (such as optional `device: 4` logo lighting and `SUPPORT_GPU_MODE_CAPABILITY` bitmasks), read-back checks, and FanGuard safety requirements.
  - Because Acer service interfaces and firmware behavior can differ across models and BIOS versions, individual controls may behave differently or remain unavailable on unvalidated hardware. If you encounter an issue, open a report with your model, BIOS version, and a redacted diagnostic export.

See [hardware safety boundaries](docs/hardware-safety.md) and the [hardware profile template](docs/hardware-profile-template.md) for reference-profile validation criteria.

## Safety Model

- **Capability-gated writes:** Controls open only after their corresponding live backend capability probe succeeds; unreachable or unsupported controls stay disabled/read-only.
- **Minimal startup & resume restore:** Only the last saved non-Eco operating mode (or `Eco` on battery when battery automation is enabled) is restored on main-instance startup and Windows resume (`PBT_APMRESUMEAUTOMATIC`). If hardware is already in the target mode, no Acer write is sent (only the Windows power overlay is synchronized). Fan, lighting, GPU routing, charge-limit, and display settings are never replayed.
- **Explicit writes & verified read-back:** Every hardware write originates from an explicit user action, user-enabled power automation, or the operating-mode restore above. Commands are serialized, read-back verified where endpoints support querying, and partial multi-step failures are never reported as full success.
- **Bounded GPU routing:** AcerService-only with an explicit restart confirmation; supports only `Discrete = 1` and `Hybrid = 2` (Advanced Optimus) or `0` (Optimus) per `SUPPORT_GPU_MODE_CAPABILITY` bitmask, verified via exact wire-value read-back. There is no iGPU-only path and no path that disables Windows display adapters.
- **FanGuard watchdog & curve invariants:** Enabling `Max` or `Custom` fan modes requires launching the independent current-user `PredatorLite.FanGuard.exe` and establishing an active named-pipe lease first. If the main app loses contact for 5 seconds or exits abnormally, FanGuard restores EC automatic fan control. Curves enforce increasing temperatures, non-decreasing speeds (`20–100%`), a locked `95 °C / 100%` endpoint, and treat missing temperature sensors as `95 °C` (`100%`) rather than silently dropping speed.
- **Least-privilege boundary:** The main application runs as an ordinary user (`asInvoker`). `PredatorLite.ElevatedHelper.exe` (GitHub builds only, validated to reside in a protected directory) has no hardware-protocol dependency and accepts only `disable` or `restore` against a fixed allowlist and `%ProgramData%\PredatorLite\service-backup.json`.
- **Secret hygiene:** Machine-local AES registry keys, derived `PacketId = 0` JWT signing keys, and challenge tokens are never logged, committed, or exported in diagnostics.

See [architecture](docs/architecture.md) and [hardware safety boundaries](docs/hardware-safety.md) for implementation details.

## Acer Service Dependencies

PredatorLite reuses Acer's installed drivers and services and never bundles, installs, or replaces vendor software or firmware:

| Component | Endpoint / Role | Requirement |
| --- | --- | --- |
| `AASSvc` | Acer Agent Service (`127.0.0.1:46933`); operating modes, fan control, GPU routing, lighting, and PredatorSense/NitroSense 5.x controls (supports `PacketId = 0` HS256 JWT challenge auth and optional registry AES) | Required for AcerService controls |
| `AcerLightingService` | Routes keyboard and chassis logo lighting commands | Required for lighting controls |
| `ASMSvc` | Acer System Monitor (`127.0.0.1:46753`); ordinary-user CPU/GPU temperature, clock, load, memory, and fan RPM telemetry | Recommended for full telemetry |
| `AcerCCAgentSvis` | Acer Care Center (`wss://localhost:4343/`); ordinary-user fallback for **80% battery charge limit** (`BatteryHealthy` with `Get` read-back) | Required for charge limit when `BatteryControl` WMI is denied or absent |
| `AcerApplicationBaseDriver_Device` | Acer ACPI/WMI bridge driver used by Acer services and WMI fallbacks | Required for Acer WMI functionality |
| `AcerQAAgentSvis` | Quick Access (`wss://localhost:5141/`); physical performance **Mode key** notifications (UI controls, `Ctrl+Alt+F12`, and the PredatorSense key do not need it) | Optional |
| `AcerServiceSvc` | Vendor cloud/inventory component tracked in service inventory for compatibility | Tracked (never disabled) |

- **WMI ACL & telemetry fallback:** Some `root\WMI` methods may be denied by the driver ACL under `asInvoker`. PredatorLite never requests elevation for telemetry or battery polling: the **80% battery charge limit** automatically falls back to ordinary-user `AcerCCAgentSvis` (`wss://localhost:4343/`), primary telemetry is served by `ASMSvc` (`127.0.0.1:46753`), and Windows CPU counters plus restricted GPU/memory `LibreHardwareMonitorLib` (CPU/PawnIO/MSR disabled) provide partial fallbacks. Controls or sensors with no available backend are shown as unavailable, and Custom fan mode treats missing temperatures as `95 °C` (`100%` speed).
- **Explicit conflict management (GitHub builds only):** PredatorLite never disables the required components above and never modifies services silently at startup. From Settings, you can explicitly disable or restore known PredatorSense conflict services via `PredatorLite.ElevatedHelper.exe`, which saves original startup modes and task state to `%ProgramData%\PredatorLite\service-backup.json`:
  - `disable` targets only `AcerDIAgentSvis`, `AcerDeviceEnablingServiceV2`, `PredatorService` (legacy), and the `\PredatorSenseLauncher` scheduled task.
  - `AcerCCAgentSvis` is **never disabled** so ordinary-user battery-limit fallback stays available; `restore` retains legacy `AcerCCAgentSvis` allowlist support so backups from earlier releases remain restorable.

See [Acer service dependencies](docs/service_dependencies.md) for details.

## Building from Source

Requires native x64 **Windows 11 24H2 (build 26100+)** and **.NET SDK `10.0.302`** pinned by [`global.json`](global.json). All Windows projects target `net10.0-windows10.0.26100.0` with stable **Microsoft Windows App SDK `2.3.1`**.

```powershell
dotnet restore PredatorLite.slnx
dotnet build PredatorLite.slnx -c Release --no-restore
dotnet test PredatorLite.slnx -c Release --no-build
$env:Configuration = "Release"
dotnet format PredatorLite.slnx --verify-no-changes --no-restore
```

Run the UI locally as an ordinary user:

```powershell
dotnet run --project src\PredatorLite.App\PredatorLite.App.csproj
```

For startup benchmarks and full pre-release verification, see [performance evidence](docs/performance.md) and the [manual testing checklist](docs/manual-testing.md).

<details>
<summary><strong>Release Packaging, Publishing Layout &amp; Code Signing Gates</strong></summary>

### Balanced ReadyToRun Publish

```powershell
.\build\publish.ps1
```

Output is written to `publish\win-x64` containing the main app, `PredatorLite.FanGuard`, and `PredatorLite.ElevatedHelper`. The publish directory is a portable, framework-dependent x64 layout (not MSIX) and must be kept intact—target machines require both **.NET 10 Runtime x64** and **Windows App Runtime 2.3 x64**.

The publish script builds each executable separately and merges only owned outputs into the validated balanced ReadyToRun layout: startup-critical assemblies use R2R while deferred telemetry and unused AI/ML/Widgets managed projections remain IL. It rejects non-AMD64 native PEs, 32-bit managed assemblies, ARM/x86 subdirectories, TraceEvent leftovers, and local Windows ML native runtimes, enforcing an **80 MiB** R2R budget. Use `.\build\publish.ps1 -ReadyToRun:$false` for an IL comparison layout (**65 MiB** budget); release assets always use ReadyToRun.

[`Directory.Build.props`](Directory.Build.props) holds the three-component base version (`1.3.1`); the release tooling generates `1.3.1-beta.1`, `1.3.1-rc.1`, or `1.3.1` from the `Beta`, `RC`, or `Stable` channel (validated by `.\build\test-release-version.ps1`).

### Local Release Asset Preparation

```powershell
.\build\prepare-release.ps1 -Version 1.3.1 -Channel Stable
.\build\prepare-release.ps1 -Version 1.3.1 -Channel RC -Iteration 1
.\build\prepare-release.ps1 -Version 1.3.1 -Channel Beta -Iteration 1
```

Each run writes exactly four assets to `publish\release` (example for `1.3.1-rc.1`):

- `PredatorLite-1.3.1-rc.1-win-x64-portable.zip`
- `PredatorLite-1.3.1-rc.1-win-x64-portable.zip.sha256`
- `PredatorLite-Setup-1.3.1-rc.1-win-x64.exe`
- `PredatorLite-Setup-1.3.1-rc.1-win-x64.exe.sha256`

### Local Unsigned Installer Test Package

```powershell
.\build\build-installer.ps1 -SkipSigning
```

Writes `artifacts\installer\unsigned\PredatorLite-Setup-1.3.1-win-x64-unsigned.exe` under the ignored `artifacts` directory without reading or modifying `publish`. This path is strictly for local testing and signing gates—never publish it as a release asset. Public CI ([`.github/workflows/build.yml`](.github/workflows/build.yml)) verifies the build and RC installer without uploading downloadable artifacts.

### GitHub Release Workflow

[`.github/workflows/release.yml`](.github/workflows/release.yml) runs only manually via `workflow_dispatch` and never overwrites an existing complete release tag (cut Stable releases from `main`):

- **`beta`**: requires `iteration` (`1–9999`) and `confirm_public=false`; creates an internal Draft Pre-release visible only to users with repository push access. If Beta testers should not have push access, distribute through a separate private repository or private storage.
- **`rc`**: requires `iteration` (`1–9999`) and `confirm_public=true`; creates a public GitHub Pre-release.
- **`stable`**: requires empty `iteration` and `confirm_public=true`; creates a public GitHub Release and builds/validates the Microsoft Store `.msixupload` Actions artifact.

### Signing Integration Tests & Optional Authenticode Builds

Run `.\build\test-installer-signing.ps1` locally before a release (or trigger the manual [`.github/workflows/installer-signing-gates.yml`](.github/workflows/installer-signing-gates.yml) workflow on GitHub Actions, which uploads no artifacts, touches no Releases, and deletes temporary `-test-signed` output on completion).

Optional certificate-signed builds require an Authenticode certificate with a private key and Code Signing EKU issued by a publicly trusted CA, imported into `CurrentUser\My`, chaining to Windows `LocalMachine\AuthRoot`:

```powershell
$env:PREDATORLITE_SIGNING_THUMBPRINT = "<certificate SHA-1 thumbprint>"
.\build\build-installer.ps1
```

Signed builds never mutate `publish\win-x64`. Each run signs the 8 PredatorLite-owned EXE/DLL files in an isolated `artifacts` workspace, verifies SHA-256 signatures and RFC 3161 timestamps pinned to the expected certificate via SignTool, signs Setup and the embedded uninstaller through Inno Setup, and promotes Setup plus `.sha256` into `publish\installer` via same-parent-directory moves only after all checks pass. Failures before promotion preserve prior installers; failures after promotion begins remove candidates and incomplete targets. Self-signed, privately rooted, revoked, expired, missing-key, or wrong-EKU certificates fail the build, and third-party DLL signatures remain untouched.

</details>

## Project Structure

```text
src/PredatorLite.App                 WinUI 3 UI, Fluent 2 theme, tray, OSD, and app orchestration
src/PredatorLite.Core                Platform-neutral models, abstractions, settings, and fan-curve safety logic
src/PredatorLite.Platform.Windows    AcerService/AASSvc, Care Center, WMI, and Windows read-only telemetry
src/PredatorLite.FanGuard            Current-user fan failure-recovery watchdog
src/PredatorLite.ElevatedHelper      Fixed-allowlist conflicting-service management helper
src/PredatorLite.Package             Microsoft Store WAP/MSIX packaging project
tests/PredatorLite.Tests             Protocol, curve, settings, companion, and capability-boundary tests
benchmarks/PredatorLite.Benchmarks   Packet codec, fan-curve, and telemetry microbenchmarks
build/                               Publish, installer, signing-gate, Store, UI test, and startup scripts
docs/                                Architecture, safety, provenance, service dependencies, and QA checklists
```

## Provenance and Boundaries

PredatorLite is an independently implemented interoperability project and does not distribute Acer source code, decompiled output, drivers, firmware, ROMs, or vendor assets. Observable protocol facts, open-source interoperability citations, validation methodology, and contribution requirements are documented in [protocol provenance](docs/protocol-provenance.md). Locally ignored research directories are excluded from the repository and Git history and may never serve as a source for code or assets.

PredatorLite is not an official Acer product and is not affiliated with or endorsed by Acer. Acer, Predator, and PredatorSense are trademarks of their respective owners and are referenced solely to describe compatibility.

## Contributing and Security

- Read the [contribution guide](CONTRIBUTING.md) and [manual testing checklist](docs/manual-testing.md) before submitting pull requests.
- Report security issues privately under the [security policy](SECURITY.md)—never disclose vulnerabilities, machine AES keys, or unredacted diagnostics in public issues.
- Data handling and local-only privacy commitments are detailed in the [privacy policy](PRIVACY.md).

## License

PredatorLite source code and original project artwork are licensed under the [MIT License](LICENSE). Artwork scope is described in [ASSET-LICENSE.md](ASSET-LICENSE.md), and third-party dependencies and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
