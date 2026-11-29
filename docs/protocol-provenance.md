# Interoperability and Protocol Provenance

PredatorLite is an independent, unofficial PredatorSense alternative. The repository contains factual interface information needed to communicate with Acer components installed on hardware owned and tested by project contributors.

## Profile evidence boundary

Hardware writes open after a successful AcerService, Acer WMI or Windows display capability probe on the current device; the catalog's reference profile is not a write gate. A profile matches exact manufacturer aliases, model and BIOS values after trimming and case-insensitive comparison. A Predator family name, a matching service, or a similar protocol value never authorizes a control on its own: the live backend probe must succeed.

Each reference profile must retain or reference a redacted evidence record containing:

- exact manufacturer, model, BIOS, Windows build and architecture;
- validation date and hardware test owner;
- per-control request/response observations and value mappings;
- transport, capability-probe and fallback behavior;
- read-back samples where supported;
- rejection, partial-write, timeout and recovery results;
- reviewer and redaction notes.

The current reference profile is `acer-predator-phn16-71-v1.20`, validated against an Acer Predator PHN16-71 with BIOS V1.20. It remains the only physically validated reference profile in this repository. New reference mappings require capture evidence, failure testing, read-back verification and recovery coverage. A target with incomplete evidence is not recorded as a reference profile; devices outside the catalog work through the generic `acer-generic-unverified` profile and the same live backend probe, and hardware-write behavior on those models must be validated on-device before promoting any additional reference profile.

## Retained protocol facts

Retained protocol facts are limited to observable interface details such as:

- localhost endpoints, service ownership and packet framing;
- request/response JSON field names, capability bitmasks and numeric packet IDs;
- WMI class and method names exposed by the installed driver;
- value mappings confirmed through read-back or public interoperability documentation;
- physical key scan codes and notification payloads;
- Windows power-overlay identifiers.

## Fixed protocol values

The Quick Access (`wss://localhost:5141/`) and Acer Care Center (`wss://localhost:4343/`) handshake strings and fixed AES-128-ECB keys in `QuickAccessModeKeySource` and `AcerCareCenterClient` are constants required by the localhost vendor WebSocket protocol. They are shared interoperability values, not account credentials and not machine secrets.

For PredatorSense 5.x `AASSvc` (`127.0.0.1:46933`) builds that require per-connection authentication, `AcerAgentAuth` derives a short-lived HS256 JWT at runtime from the machine's `HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemProductName`, local wall-clock time, and the server-issued `Request_Challenge` nonce. Derived keys and JWT tokens are held only in memory, zeroed after signing, and never stored, logged, or included in diagnostics.

Optional `AASSvc` transport AES configuration may exist under `HKLM\SOFTWARE\OEM\AcerAgentService` (`SupportAES` DWORD and `AESkey` string in 64-bit or 32-bit registry views) or at the legacy `HKCU\Software\Acer\XSense\AESkey` path. PredatorLite reads these machine-local values at runtime. Key values are never committed, logged, or included in diagnostics (diagnostics record metadata-only existence, `SupportAES` flag state, and key character length).

## Public open-source interoperability provenance

PredatorSense 5.x cross-model compatibility features implemented for the generic profile (`acer-generic-unverified`) rely strictly on clean-room, observable interface specifications cross-verified across public open-source repositories (no proprietary Acer binaries, drivers, firmware, or decompiled code were copied):

- **`Hadisovic/PredatorControl`** (`https://github.com/Hadisovic/PredatorControl` — `src/AcerAgentAuthentication.cs`, `src/AcerAgentSession.cs`, `src/AcerAgentClient.cs`, `src/AcerAgentProtocol.cs`, `src/VerifiedAcerProtocol.cs`, `tests/Compatibility.Tests/AgentAuthenticationChecks.cs`, `tests/Compatibility.Tests/ProtocolCapabilityChecks.cs`): `AASSvc` (`127.0.0.1:46933`) persistent TCP session lifecycle, `PacketId = 0` `Request_Challenge` / `Challenge` HS256 JWT authentication and synthetic golden vectors, `SUPPORT_OPERATING_MODE_CAPABILITY` / `SUPPORT_FAN_CONTROL` / `SUPPORT_GPU_MODE_CAPABILITY` / `SUPPORT_KEYBOARD_INFO` capability parsing, and `GPU_MODE` `0`/`1`/`2` bitmask (`1`/`2`/`4`) mapping.
- **`canerztk8/NitroLite`** (`https://github.com/canerztk8/NitroLite` — `NitroLite.Windows/Core/AcerAgentClient.cs`, `NitroLite.Windows/Core/CareCenterClient.cs`, `NitroLite.Windows/Core/Hardware/AcerRegistrySnapshot.cs`, `NitroLite.Windows/Core/Hardware/CareCenterProbe.cs`, `NitroLite.Core/Hardware/KeyboardCapability.cs`, `NitroLite.Core/Hardware/BatteryChargeMode.cs`, `NitroLite.Tests/CareCenterClientTests.cs`, `NitroLite.Tests/KeyboardCapabilityTests.cs`, `NitroLite.Tests/AcerChannelEncryptionTests.cs`, `docs/NitroSense-inventory-2026-11-25.md`): `AASSvc` persistent framing and unsolicited-event draining, `PacketId = 0`/`30`/`40` dynamic capability queries, `HKLM\SOFTWARE\OEM\AcerAgentService` (`SupportAES`/`AESkey`) registry layout, `BACKLIGHT_30S` service fallback, `GET_CONNECTED_DEVICE` lighting capabilities, and `AcerCCAgentSvis` (`wss://localhost:4343/`) `BatteryHealthy` non-admin WebSocket protocol and handshake vector.
- **`derenma/acer_control`** (`https://github.com/derenma/acer_control` — `acer-performance-profile.ps1`, `acer-fan-control.ps1`, `SERVICES_AND_TOOLS.md`, `PRIVACY.md`): service and port ownership (`AASSvc` on `127.0.0.1:46933` vs. `AcerServiceSvc` vendor cloud/inventory endpoint on `127.0.0.1:15152`), and `FAN_CONTROL` `custom_fan_data` round-trip semantics.
- **`qzh200/Viper`** (`https://github.com/qzh200/Viper` — `internal/agentservice/agentservice.go`, `internal/machine/machine.go`, `internal/machine/fans.go`, `internal/machine/lighting.go`): `PacketId` constants, result codes (`"0"`/`"3"`/`"4"`), `GPU_MODE` `0`/`1`/`2`, per-device `LIGHTING` queries (`device: 4`), and `GET_CONNECTED_DEVICE` (`device_type = 5`).
- **`0x7375646F/Linuwu-Sense#158`** (`https://github.com/0x7375646F/Linuwu-Sense/pull/158`) and **`PXDiv/Div-Acer-Manager-Max#235`** (`https://github.com/PXDiv/Div-Acer-Manager-Max/issues/235`): community hardware observations on `Predator PH16-73` (BIOS `V1.53`) confirming underlying ACPI/WMI hardware support alongside per-key USB HID lighting devices (`05AF:667A`, `0D62:A20A`, `0D62:A00A`) rather than 4-zone EC WMI.

These generic-profile paths are clean-room interoperability implementations verified by unit tests against documented wire contracts; they do not claim physical hardware validation on unlisted models such as `PH16-73` or `PT14-52T` until confirmed on actual hardware.

## Source boundary

The repository does not distribute Acer source code, decompiled code, executables, drivers, firmware, ROM images, or vendor artwork. The local `PreySense/` directory is explicitly ignored, is not part of the project or its Git history, and must not be used as a source for contributed code or assets.

Contributors must submit independently authored implementations and the profile evidence described above for each new hardware-write path. Do not attach proprietary binaries, firmware, serial numbers or unredacted diagnostics to issues or pull requests.

Acer, Predator and PredatorSense are trademarks of their respective owners. Their names are used only to identify compatible products and interfaces. This project is not affiliated with or endorsed by Acer.
