using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class PredatorPlatformTests
{
    private static readonly DateTimeOffset FixedLocalNow =
        new(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3));

    [Fact]
    public async Task PredatorSense5FlowSupportsAuthCareCenterGpuOptimusDynamicFansOptionalLogoAndBacklight30s()
    {
        const string model = "Synthetic PH16-73";
        const string nonce = "fixture-nonce-ph16-73";
        const int expireSeconds = 120;
        string expectedToken = AcerAgentAuth.CreateToken(model, nonce, expireSeconds, FixedLocalNow);

        int operatingMode = (int)OperatingMode.Balanced;
        int fanMode = (int)FanMode.Auto;
        int gpuMode = AcerControlStateParser.OptimusGpuWireMode;
        int backlight30sStatus = 1;
        ConcurrentQueue<string> recordedSetFunctions = new();
        ConcurrentQueue<int> recordedLightingDevices = new();
        JsonNode? lastFanSetParameter = null;
        int? lastGpuSetMode = null;

        await using TestAcerAgentServer server = new((packetId, function, parameter, isAuthenticated, authenticate) =>
        {
            if (packetId == AcerProtocol.InitializationPacket &&
                string.Equals(function, AcerProtocol.RequestChallenge, StringComparison.OrdinalIgnoreCase))
            {
                return new ServerReply(
                    $$"""{"request":"Request_Challenge","result":"0","Nonce":"{{nonce}}","Expire":{{expireSeconds}}}""");
            }

            if (packetId == AcerProtocol.InitializationPacket &&
                string.Equals(function, AcerProtocol.Challenge, StringComparison.OrdinalIgnoreCase))
            {
                string? token = parameter?["Token"]?.GetValue<string>();
                if (string.Equals(token, expectedToken, StringComparison.Ordinal))
                {
                    authenticate();
                    return new ServerReply("""{"request":"Challenge","result":"0"}""");
                }

                return new ServerReply("""{"request":"Challenge","result":"5"}""");
            }

            if (!isAuthenticated)
            {
                return new ServerReply($$"""{"request":"{{function}}","result":"5"}""");
            }

            if (packetId == AcerProtocol.InitializationPacket)
            {
                return function switch
                {
                    AcerProtocol.Version => new ServerReply("""{"request":"VERSION","result":"0","data":"5.1.529"}"""),
                    AcerProtocol.SupportOperatingModeCapability =>
                        new ServerReply("""{"request":"SUPPORT_OPERATING_MODE_CAPABILITY","result":"0","data":[0,1,4,5,6]}"""),
                    AcerProtocol.SupportFanControl =>
                        new ServerReply(
                            """
                            {"request":"SUPPORT_FAN_CONTROL","result":"0","data":[
                              {"fan_index":0,"fan_name":"CPU","fan_custom_min_speed":0,"fan_custom_max_speed":100},
                              {"fan_index":0,"fan_name":"GPU","fan_custom_min_speed":0,"fan_custom_max_speed":100},
                              {"fan_index":1,"fan_name":"GPU2","fan_custom_min_speed":0,"fan_custom_max_speed":100}
                            ]}
                            """),
                    AcerProtocol.SupportGpuMode => new ServerReply("""{"request":"SUPPORT_GPU_MODE","result":"0","data":[1]}"""),
                    AcerProtocol.SupportGpuModeCapability =>
                        new ServerReply("""{"request":"SUPPORT_GPU_MODE_CAPABILITY","result":"0","data":[3]}"""),
                    AcerProtocol.SupportLcdOverdrive =>
                        new ServerReply("""{"request":"SUPPORT_LCD_OVERDRIVE","result":"0","data":[1]}"""),
                    AcerProtocol.SupportAudioMode => new ServerReply("""{"request":"SUPPORT_AUDIO_MODE","result":"1"}"""),
                    AcerProtocol.SupportKeyboardInfo =>
                        new ServerReply("""{"request":"SUPPORT_KEYBOARD_INFO","result":"0","data":{"keyboard_backlight_color_control":2,"keyboard_led_type":0}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"3"}""")
                };
            }

            if (packetId == AcerProtocol.ConnectedDevicePacket)
            {
                return new ServerReply(
                    """
                    {"request":"GET_CONNECTED_DEVICE","result":"0","data":[
                      {"device_index":0,"device_name":"Per-Key Keyboard","device_type":5,"brightness":5,"active_mode_index":0,
                       "vector_of_modes":[{"mode_name":"DIRECT","mode_value":1,"maximum_number_of_colors":104}]}
                    ]}
                    """);
            }

            if (packetId == AcerProtocol.QueryPacket)
            {
                if (string.Equals(function, AcerProtocol.Lighting, StringComparison.OrdinalIgnoreCase) &&
                    parameter?["device"]?.GetValue<int>() == 4)
                {
                    return new ServerReply("""{"request":"LIGHTING","result":"3"}""");
                }

                return function switch
                {
                    AcerProtocol.OperatingMode =>
                        new ServerReply($$"""{"request":"OPERATING_MODE","result":"0","data":{"mode":{{operatingMode}} } }"""),
                    AcerProtocol.FanControl =>
                        new ServerReply($$"""{"request":"FAN_CONTROL","result":"0","data":{"mode":{{fanMode}} } }"""),
                    AcerProtocol.Lighting =>
                        new ServerReply("""{"request":"LIGHTING","result":"0","data":{"device":0}}"""),
                    AcerProtocol.GpuMode =>
                        new ServerReply($$"""{"request":"GPU_MODE","result":"0","data":{"mode":{{gpuMode}} } }"""),
                    AcerProtocol.Backlight30s =>
                        new ServerReply($$"""{"request":"BACKLIGHT_30S","result":"0","data":{"status":{{backlight30sStatus}} } }"""),
                    AcerProtocol.WindowsKey =>
                        new ServerReply("""{"request":"WIN_KEY","result":"0","data":{"status":1}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            if (packetId == AcerProtocol.SetPacket)
            {
                recordedSetFunctions.Enqueue(function);
                if (string.Equals(function, AcerProtocol.OperatingMode, StringComparison.OrdinalIgnoreCase))
                {
                    operatingMode = parameter?["mode"]?.GetValue<int>() ?? operatingMode;
                    return new ServerReply("""{"request":"OPERATING_MODE","result":"0"}""");
                }

                if (string.Equals(function, AcerProtocol.FanControl, StringComparison.OrdinalIgnoreCase))
                {
                    lastFanSetParameter = parameter?.DeepClone();
                    fanMode = parameter?["mode"]?.GetValue<int>() ?? fanMode;
                    return new ServerReply("""{"request":"FAN_CONTROL","result":"0"}""");
                }

                if (string.Equals(function, AcerProtocol.GpuMode, StringComparison.OrdinalIgnoreCase))
                {
                    lastGpuSetMode = parameter?["mode"]?.GetValue<int>();
                    gpuMode = lastGpuSetMode ?? gpuMode;
                    return new ServerReply("""{"request":"GPU_MODE","result":"0"}""");
                }

                if (string.Equals(function, AcerProtocol.Lighting, StringComparison.OrdinalIgnoreCase))
                {
                    if (parameter?["device"] is JsonNode deviceNode)
                    {
                        recordedLightingDevices.Enqueue(deviceNode.GetValue<int>());
                    }

                    return new ServerReply("""{"request":"LIGHTING","result":"0"}""");
                }

                if (string.Equals(function, AcerProtocol.Backlight30s, StringComparison.OrdinalIgnoreCase))
                {
                    backlight30sStatus = parameter?["status"]?.GetValue<int>() ?? backlight30sStatus;
                    return new ServerReply(Payload: null); // Silent write; client verifies via read-back.
                }
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"3"}""");
        });

        int careCenterMode = 0; // 0 = 80% limit enabled.
        StubLogger logger = new();
        AcerCareCenterClient careCenter = new(
            logger,
            () => new StatefulCareCenterTransport(() => careCenterMode, value => careCenterMode = value));
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            modelProvider: () => model,
            clockProvider: () => FixedLocalNow,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(2));
        ActiveFanGuardOwnership fanGuard = new();

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            careCenter,
            fanGuard,
            identityReader: () => new DeviceIdentity("Acer", "Predator PH16-73", "V1.53", "Windows 11"),
            powerStatusReader: () => (true, 80),
            refreshRatesReader: () => [60, 144],
            currentRefreshRateReader: () => 144,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        PlatformStartupState startup = await platform.ProbeStartupAsync();
        Assert.True(startup.Capabilities.AcerServiceAvailable);
        Assert.True(startup.Capabilities.OperatingModeAvailable);
        Assert.Equal(OperatingMode.Balanced, startup.OperatingMode);

        DeviceCapabilities capabilities = await platform.ProbeAsync();
        Assert.Equal(HardwareTargetProfileCatalog.GenericProfileId, capabilities.TargetProfileId);
        Assert.False(capabilities.IsValidatedTarget);
        Assert.True(capabilities.CanWriteHardware);
        Assert.True(capabilities.AcerServiceAvailable);
        Assert.False(capabilities.AcerWmiAvailable);
        Assert.False(capabilities.BatteryWmiAvailable);
        Assert.True(capabilities.AcerCareCenterAvailable);
        Assert.True(capabilities.BatteryControlAvailable);
        Assert.True(capabilities.ChargeLimitEnabled);
        Assert.True(capabilities.OperatingModeAvailable);
        Assert.True(capabilities.LightingAvailable);
        Assert.False(capabilities.LogoLightingAvailable);
        Assert.True(capabilities.FanControlAvailable);
        Assert.True(capabilities.GpuMuxAvailable);
        Assert.True(capabilities.DeviceSettings[DeviceSettingId.KeyboardBacklightTimeout].IsSupported);
        Assert.True(capabilities.DeviceSettings[DeviceSettingId.KeyboardBacklightTimeout].IsWritable);
        Assert.Equal(true, capabilities.DeviceSettings[DeviceSettingId.KeyboardBacklightTimeout].Enabled);

        ApplyResult chargeResult = await platform.SetChargeLimitAsync(limitTo80Percent: false);
        Assert.True(chargeResult.IsSuccess);
        Assert.Equal(1, careCenterMode);

        ApplyResult discreteResult = await platform.SetGpuMuxModeAsync(GpuMuxMode.Discrete);
        Assert.True(discreteResult.IsSuccess);
        Assert.Equal(1, lastGpuSetMode);
        Assert.True(discreteResult.RequiresReboot);

        ApplyResult hybridResult = await platform.SetGpuMuxModeAsync(GpuMuxMode.Hybrid);
        Assert.True(hybridResult.IsSuccess);
        Assert.Equal(0, lastGpuSetMode);

        ApplyResult lightingResult = await platform.SetLightingAsync(new LightingProfile
        {
            Effect = LightingEffect.Static,
            LogoEnabled = true
        });
        Assert.True(lightingResult.IsSuccess);
        Assert.DoesNotContain(4, recordedLightingDevices);
        Assert.Contains(1, recordedLightingDevices);

        ApplyResult fanResult = await platform.SetFanModeAsync(FanMode.Custom, cpuSpeedPercent: 35, gpuSpeedPercent: 70);
        Assert.True(fanResult.IsSuccess);
        Assert.NotNull(lastFanSetParameter);
        JsonArray customFans = Assert.IsType<JsonArray>(lastFanSetParameter!["custom_fan_data"]);
        Assert.Equal(3, customFans.Count);
        Assert.Equal("CPU", customFans[0]!["fan_name"]!.GetValue<string>());
        Assert.Equal(0, customFans[0]!["fan_index"]!.GetValue<int>());
        Assert.Equal(35, customFans[0]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal("GPU", customFans[1]!["fan_name"]!.GetValue<string>());
        Assert.Equal(0, customFans[1]!["fan_index"]!.GetValue<int>());
        Assert.Equal(70, customFans[1]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal("GPU2", customFans[2]!["fan_name"]!.GetValue<string>());
        Assert.Equal(1, customFans[2]!["fan_index"]!.GetValue<int>());
        Assert.Equal(70, customFans[2]!["fan_custom_speed"]!.GetValue<int>());

        ApplyResult backlightResult = await platform.SetDeviceSettingAsync(
            DeviceSettingId.KeyboardBacklightTimeout,
            enabled: false);
        Assert.True(backlightResult.IsSuccess);
        Assert.Equal(0, backlight30sStatus);
        Assert.Contains(AcerProtocol.Backlight30s, recordedSetFunctions);

        ControlInterfaceDiagnostics diagnostics = await platform.GetControlInterfaceDiagnosticsAsync();
        Assert.True(diagnostics.AcerServiceProbe.Port46933Listening);
        Assert.Equal(nameof(AcerServiceAuthMode.Required), diagnostics.AcerServiceProbe.AuthMode);
        Assert.False(diagnostics.AcerServiceProbe.UsingAes);
        Assert.Equal("5.1.529", diagnostics.AcerServiceProbe.Version);
        Assert.True(diagnostics.AcerServiceProbe.OperatingModeSupported);
        Assert.Equal(3, diagnostics.AcerServiceProbe.GpuModeCapabilityMask);
        Assert.Equal(0, diagnostics.AcerServiceProbe.KeyboardLedType);
        Assert.False(diagnostics.AcerServiceProbe.LogoDeviceSupported);
        Assert.Equal(1, diagnostics.AcerServiceProbe.ConnectedDeviceCount);
        Assert.Equal(["CPU (0)", "GPU (0)", "GPU2 (1)"], diagnostics.AcerServiceProbe.SupportedFans);
    }

    [Fact]
    public async Task OperatingModeFailureDoesNotShortCircuitOtherAcerServiceProbes()
    {
        await using TestAcerAgentServer server = new((packetId, function, parameter, _, _) =>
        {
            if (packetId == AcerProtocol.QueryPacket)
            {
                return function switch
                {
                    AcerProtocol.OperatingMode => new ServerReply("""{"request":"OPERATING_MODE","result":"3"}"""),
                    AcerProtocol.FanControl => new ServerReply("""{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}"""),
                    AcerProtocol.Lighting => new ServerReply("""{"request":"LIGHTING","result":"0","data":{"device":0}}"""),
                    AcerProtocol.GpuMode => new ServerReply("""{"request":"GPU_MODE","result":"0","data":{"mode":2}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"3"}""");
        });

        StubLogger logger = new();
        AcerCareCenterClient unavailableCareCenter = new(
            logger,
            () => new FailingCareCenterTransport());
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(1));

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PT14-52T", "V1.31", "Windows 11"),
            powerStatusReader: () => (true, 90),
            refreshRatesReader: () => [60, 120],
            currentRefreshRateReader: () => 120,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        DeviceCapabilities capabilities = await platform.ProbeAsync();

        Assert.True(capabilities.AcerServiceAvailable);
        Assert.True(capabilities.CanWriteHardware);
        Assert.False(capabilities.OperatingModeAvailable);
        Assert.True(capabilities.FanControlAvailable);
        Assert.True(capabilities.LightingAvailable);
        Assert.True(capabilities.GpuMuxAvailable);

        ApplyResult modeResult = await platform.SetOperatingModeAsync(OperatingMode.Performance);
        Assert.Equal(ApplyStatus.NotSupported, modeResult.Status);
    }

    [Fact]
    public async Task ValidatedPhn1671PreservesLegacyUnauthenticatedMux2AndLogoVerification()
    {
        int gpuMode = 2;
        ConcurrentQueue<int> recordedLightingDevices = new();
        bool rejectLogo = false;

        await using TestAcerAgentServer server = new((packetId, function, parameter, _, _) =>
        {
            if (packetId == AcerProtocol.QueryPacket)
            {
                return function switch
                {
                    AcerProtocol.OperatingMode =>
                        new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}"""),
                    AcerProtocol.FanControl =>
                        new ServerReply("""{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}"""),
                    AcerProtocol.Lighting =>
                        new ServerReply("""{"request":"LIGHTING","result":"0","data":{"device":1}}"""),
                    AcerProtocol.GpuMode =>
                        new ServerReply($$"""{"request":"GPU_MODE","result":"0","data":{"mode":{{gpuMode}} } }"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            if (packetId == AcerProtocol.SetPacket)
            {
                if (string.Equals(function, AcerProtocol.GpuMode, StringComparison.OrdinalIgnoreCase))
                {
                    gpuMode = parameter?["mode"]?.GetValue<int>() ?? gpuMode;
                    return new ServerReply("""{"request":"GPU_MODE","result":"0"}""");
                }

                if (string.Equals(function, AcerProtocol.Lighting, StringComparison.OrdinalIgnoreCase))
                {
                    int device = parameter?["device"]?.GetValue<int>() ?? -1;
                    recordedLightingDevices.Enqueue(device);
                    if (device == 4 && rejectLogo)
                    {
                        return new ServerReply("""{"request":"LIGHTING","result":"1"}""");
                    }

                    return new ServerReply("""{"request":"LIGHTING","result":"0"}""");
                }
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"3"}""");
        });

        StubLogger logger = new();
        AcerCareCenterClient unavailableCareCenter = new(logger, () => new FailingCareCenterTransport());
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(1));

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 100),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        PlatformStartupState startup = await platform.ProbeStartupAsync();
        Assert.True(startup.Capabilities.IsValidatedTarget);
        Assert.True(startup.Capabilities.OperatingModeAvailable);

        DeviceCapabilities capabilities = await platform.ProbeAsync();
        Assert.Equal(HardwareTargetProfileCatalog.Phn1671V120ProfileId, capabilities.TargetProfileId);
        Assert.True(capabilities.LogoLightingAvailable);
        Assert.Equal(AcerServiceAuthMode.NotRequired, service.CurrentAuthMode);

        ApplyResult muxResult = await platform.SetGpuMuxModeAsync(GpuMuxMode.Hybrid);
        Assert.True(muxResult.IsSuccess);
        Assert.Equal(2, gpuMode);

        ApplyResult okLighting = await platform.SetLightingAsync(new LightingProfile
        {
            Effect = LightingEffect.Static,
            LogoEnabled = true
        });
        Assert.True(okLighting.IsSuccess);
        Assert.Contains(1, recordedLightingDevices);
        Assert.Contains(4, recordedLightingDevices);

        rejectLogo = true;
        ApplyResult failedLogo = await platform.SetLightingAsync(new LightingProfile
        {
            Effect = LightingEffect.Static,
            LogoEnabled = true
        });
        Assert.Equal(ApplyStatus.Failed, failedLogo.Status);
    }

    [Fact]
    public async Task CareCenterOnlyBackendEnablesBatteryChargeLimitWhileKeepingOperatingModeDisabled()
    {
        int careCenterMode = 1; // 1 = 100% (limit disabled).
        StubLogger logger = new();
        AcerCareCenterClient careCenter = new(
            logger,
            () => new StatefulCareCenterTransport(() => careCenterMode, value => careCenterMode = value));

        // Bind and immediately release an ephemeral port so AcerService connection fails cleanly.
        int closedPort = ReserveClosedPort();
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            closedPort,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromMilliseconds(150),
            requestTimeout: TimeSpan.FromMilliseconds(150));

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            careCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PH16-73", "V1.53", "Windows 11"),
            powerStatusReader: () => (true, 75),
            refreshRatesReader: () => [60, 144],
            currentRefreshRateReader: () => 144,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(50));

        DeviceCapabilities capabilities = await platform.ProbeAsync();
        Assert.Equal(HardwareWriteBlockReason.None, capabilities.WriteBlockReason);
        Assert.True(capabilities.CanWriteHardware);
        Assert.False(capabilities.AcerServiceAvailable);
        Assert.False(capabilities.AcerWmiAvailable);
        Assert.False(capabilities.OperatingModeAvailable);
        Assert.True(capabilities.AcerCareCenterAvailable);
        Assert.True(capabilities.BatteryControlAvailable);
        Assert.False(capabilities.ChargeLimitEnabled);

        ApplyResult modeResult = await platform.SetOperatingModeAsync(OperatingMode.Performance);
        Assert.Equal(ApplyStatus.NotSupported, modeResult.Status);

        ApplyResult chargeResult = await platform.SetChargeLimitAsync(limitTo80Percent: true);
        Assert.True(chargeResult.IsSuccess);
        Assert.Equal(0, careCenterMode);
    }

    [Fact]
    public void CreateFanParametersPreservesLegacyPayloadAndEnforcesSafetyFloorForDynamicFans()
    {
        JsonObject legacy = PredatorPlatform.CreateFanParameters(FanMode.Custom, 30, 60);
        JsonArray legacyFans = Assert.IsType<JsonArray>(legacy["custom_fan_data"]);
        Assert.Equal(2, legacyFans.Count);
        Assert.Null(legacyFans[0]!["fan_index"]);
        Assert.Equal("CPU", legacyFans[0]!["fan_name"]!.GetValue<string>());
        Assert.Equal(30, legacyFans[0]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal("GPU", legacyFans[1]!["fan_name"]!.GetValue<string>());
        Assert.Equal(60, legacyFans[1]!["fan_custom_speed"]!.GetValue<int>());

        IReadOnlyList<AcerFanDescriptor> descriptors =
        [
            new("CPU", FanIndex: 0, MinimumCustomSpeed: 0, MaximumCustomSpeed: 100),
            new("GPU", FanIndex: 0, MinimumCustomSpeed: 0, MaximumCustomSpeed: 100),
            new("GPU2", FanIndex: 1, MinimumCustomSpeed: 0, MaximumCustomSpeed: 100)
        ];

        JsonObject floorClamped = PredatorPlatform.CreateFanParameters(FanMode.Custom, 5, 10, descriptors);
        JsonArray floorFans = Assert.IsType<JsonArray>(floorClamped["custom_fan_data"]);
        Assert.Equal(3, floorFans.Count);
        Assert.Equal(20, floorFans[0]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal(20, floorFans[1]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal(20, floorFans[2]!["fan_custom_speed"]!.GetValue<int>());
        Assert.Equal(1, floorFans[2]!["fan_index"]!.GetValue<int>());

        JsonObject safetyEndpoint = PredatorPlatform.CreateFanParameters(FanMode.Custom, 100, 100, descriptors);
        JsonArray safetyFans = Assert.IsType<JsonArray>(safetyEndpoint["custom_fan_data"]);
        Assert.All(safetyFans, node => Assert.Equal(100, node!["fan_custom_speed"]!.GetValue<int>()));
    }

    [Fact]
    public void ResolveLogoAvailabilityDistinguishesValidatedAndGenericModels()
    {
        IReadOnlyList<AcerConnectedDeviceInfo> keyboardOnlyDevices =
        [
            new(0, "Per-Key Keyboard", DeviceType: 5, Brightness: 5, ActiveModeIndex: 0, [])
        ];
        IReadOnlyList<AcerConnectedDeviceInfo> keyboardAndLogoDevices =
        [
            new(0, "Per-Key Keyboard", DeviceType: 5, Brightness: 5, ActiveModeIndex: 0, []),
            new(1, "Chassis Logo", DeviceType: 4, Brightness: 5, ActiveModeIndex: 0, [])
        ];

        bool? unresolvedLogo = PredatorPlatform.ResolveLogoDeviceSupported(
            logoDeviceResponse: null,
            keyboardOnlyDevices,
            connectedDevicesProbed: true);
        Assert.Null(unresolvedLogo);
        Assert.True(PredatorPlatform.ResolveLogoLightingAvailable(
            lightingAvailable: true,
            logoDeviceSupported: unresolvedLogo,
            isValidatedTarget: true));
        Assert.False(PredatorPlatform.ResolveLogoLightingAvailable(
            lightingAvailable: true,
            logoDeviceSupported: unresolvedLogo,
            isValidatedTarget: false));

        AcerResponse explicitRejection = new(3, AcerProtocol.Lighting, Data: null, """{"request":"LIGHTING","result":"3"}""");
        Assert.False(PredatorPlatform.ResolveLogoDeviceSupported(
            explicitRejection,
            keyboardOnlyDevices,
            connectedDevicesProbed: true));
        Assert.False(PredatorPlatform.ResolveLogoLightingAvailable(
            lightingAvailable: true,
            logoDeviceSupported: false,
            isValidatedTarget: true));

        AcerResponse explicitSuccess = new(0, AcerProtocol.Lighting, Data: null, """{"request":"LIGHTING","result":"0"}""");
        Assert.True(PredatorPlatform.ResolveLogoDeviceSupported(
            explicitSuccess,
            [],
            connectedDevicesProbed: false));
        Assert.True(PredatorPlatform.ResolveLogoDeviceSupported(
            logoDeviceResponse: null,
            keyboardAndLogoDevices,
            connectedDevicesProbed: true));
        Assert.True(PredatorPlatform.ResolveLogoLightingAvailable(
            lightingAvailable: true,
            logoDeviceSupported: true,
            isValidatedTarget: false));
    }

    [Fact]
    public async Task SilentVersionRunsLastWithoutResettingSessionAndOptionalProbesAreSingleAttempt()
    {
        ConcurrentQueue<string> receivedFunctions = new();
        await using TestAcerAgentServer server = new((packetId, function, _, _, _) =>
        {
            receivedFunctions.Enqueue(function);
            if (packetId == AcerProtocol.InitializationPacket)
            {
                return function switch
                {
                    AcerProtocol.Version => new ServerReply(Payload: null),
                    AcerProtocol.SupportOperatingModeCapability =>
                        new ServerReply("""{"request":"SUPPORT_OPERATING_MODE_CAPABILITY","result":"0","data":[0,1,4,5]}"""),
                    AcerProtocol.SupportFanControl =>
                        new ServerReply("""{"request":"SUPPORT_FAN_CONTROL","result":"2"}"""),
                    AcerProtocol.SupportGpuMode =>
                        new ServerReply("""{"request":"SUPPORT_GPU_MODE","result":"0","data":[1]}"""),
                    AcerProtocol.SupportGpuModeCapability =>
                        new ServerReply("""{"request":"SUPPORT_GPU_MODE_CAPABILITY","result":"0","data":[5]}"""),
                    AcerProtocol.SupportLcdOverdrive =>
                        new ServerReply("""{"request":"SUPPORT_LCD_OVERDRIVE","result":"0","data":[1]}"""),
                    AcerProtocol.SupportAudioMode =>
                        new ServerReply("""{"request":"SUPPORT_AUDIO_MODE","result":"2"}"""),
                    AcerProtocol.SupportKeyboardInfo =>
                        new ServerReply("""{"request":"SUPPORT_KEYBOARD_INFO","result":"2"}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            if (packetId == AcerProtocol.ConnectedDevicePacket)
            {
                return new ServerReply("""{"request":"GET_CONNECTED_DEVICE","result":"0","data":[]}""");
            }

            if (packetId == AcerProtocol.QueryPacket)
            {
                return function switch
                {
                    AcerProtocol.OperatingMode =>
                        new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}"""),
                    AcerProtocol.FanControl =>
                        new ServerReply("""{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}"""),
                    AcerProtocol.Lighting =>
                        new ServerReply("""{"request":"LIGHTING","result":"0","data":{"device":1}}"""),
                    AcerProtocol.GpuMode =>
                        new ServerReply("""{"request":"GPU_MODE","result":"0","data":{"mode":2}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"2"}""");
        });

        StubLogger logger = new();
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(5));
        AcerCareCenterClient careCenter = new(logger, () => new FailingCareCenterTransport());

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            careCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 80),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        Stopwatch stopwatch = Stopwatch.StartNew();
        DeviceCapabilities capabilities = await platform.ProbeAsync();
        stopwatch.Stop();

        string[] order = [.. receivedFunctions];
        Assert.NotEmpty(order);
        Assert.Equal(AcerProtocol.Version, order[^1]);
        Assert.Equal(1, server.AcceptedConnections);
        Assert.Equal(1, order.Count(item => string.Equals(item, AcerProtocol.Version, StringComparison.OrdinalIgnoreCase)));
        Assert.True(capabilities.AcerServiceAvailable);
        Assert.True(capabilities.OperatingModeAvailable);
        Assert.True(capabilities.FanControlAvailable);
        Assert.True(capabilities.LightingAvailable);
        Assert.True(capabilities.GpuMuxAvailable);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(4),
            $"Expected single-attempt 500ms VERSION timeout without retries; elapsed={stopwatch.Elapsed}.");

        ConcurrentQueue<string> silentOptionalFunctions = new();
        await using TestAcerAgentServer silentOptionalServer = new((packetId, function, _, _, _) =>
        {
            silentOptionalFunctions.Enqueue(function);
            if (packetId == AcerProtocol.InitializationPacket &&
                string.Equals(function, AcerProtocol.SupportAudioMode, StringComparison.OrdinalIgnoreCase))
            {
                return new ServerReply(Payload: null);
            }

            if (packetId == AcerProtocol.ConnectedDevicePacket)
            {
                return new ServerReply(Payload: null);
            }

            if (packetId == AcerProtocol.QueryPacket)
            {
                return function switch
                {
                    AcerProtocol.OperatingMode =>
                        new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}"""),
                    AcerProtocol.FanControl =>
                        new ServerReply("""{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}"""),
                    AcerProtocol.Lighting =>
                        new ServerReply("""{"request":"LIGHTING","result":"0","data":{"device":1}}"""),
                    AcerProtocol.GpuMode =>
                        new ServerReply("""{"request":"GPU_MODE","result":"0","data":{"mode":2}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"2"}""");
        });

        AcerServiceClient silentOptionalService = new(
            logger,
            "127.0.0.1",
            silentOptionalServer.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(5));

        await using PredatorPlatform silentOptionalPlatform = new(
            logger,
            silentOptionalService,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            careCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 80),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        Stopwatch silentStopwatch = Stopwatch.StartNew();
        DeviceCapabilities silentCapabilities = await silentOptionalPlatform.ProbeAsync();
        silentStopwatch.Stop();

        string[] silentOrder = [.. silentOptionalFunctions];
        Assert.Equal(1, silentOrder.Count(item => string.Equals(item, AcerProtocol.SupportAudioMode, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, silentOrder.Count(item => string.Equals(item, AcerProtocol.GetConnectedDevice, StringComparison.OrdinalIgnoreCase)));
        Assert.True(silentCapabilities.AcerServiceAvailable);
        Assert.True(
            silentStopwatch.Elapsed < TimeSpan.FromSeconds(4),
            $"Expected single-attempt 500ms timeouts for silent SUPPORT_* and GET_CONNECTED_DEVICE; elapsed={silentStopwatch.Elapsed}.");
    }

    [Fact]
    public async Task SetDeviceSettingUsesCachedCapabilitiesAndFallsBackWhenUncached()
    {
        int windowsKeyStatus = 1;
        ConcurrentQueue<(uint PacketId, string Function)> requests = new();
        bool recordRequests = false;

        await using TestAcerAgentServer server = new((packetId, function, parameter, _, _) =>
        {
            if (Volatile.Read(ref recordRequests))
            {
                requests.Enqueue((packetId, function));
            }

            if (packetId == AcerProtocol.QueryPacket)
            {
                return function switch
                {
                    AcerProtocol.OperatingMode =>
                        new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}"""),
                    AcerProtocol.WindowsKey =>
                        new ServerReply($$"""{"request":"WIN_KEY","result":"0","data":{"status":{{windowsKeyStatus}} } }"""),
                    AcerProtocol.BatteryBoost =>
                        new ServerReply("""{"request":"BATTERY_BOOST","result":"0","data":{"status":1}}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            if (packetId == AcerProtocol.SetPacket &&
                string.Equals(function, AcerProtocol.WindowsKey, StringComparison.OrdinalIgnoreCase))
            {
                windowsKeyStatus = parameter?["status"]?.GetValue<int>() ?? windowsKeyStatus;
                return new ServerReply("""{"request":"WIN_KEY","result":"0"}""");
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"2"}""");
        });

        StubLogger logger = new();
        AcerCareCenterClient unavailableCareCenter = new(logger, () => new FailingCareCenterTransport());
        AcerServiceClient cachedService = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(2));

        await using PredatorPlatform cachedPlatform = new(
            logger,
            cachedService,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 90),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        await cachedPlatform.ProbeAsync();
        Volatile.Write(ref recordRequests, true);

        ApplyResult readOnlyResult = await cachedPlatform.SetDeviceSettingAsync(
            DeviceSettingId.BatteryBoost,
            enabled: false);
        Assert.Equal(ApplyStatus.NotSupported, readOnlyResult.Status);
        Assert.Empty(requests);

        ApplyResult writeResult = await cachedPlatform.SetDeviceSettingAsync(
            DeviceSettingId.WindowsKey,
            enabled: false);
        Assert.True(writeResult.IsSuccess);
        Assert.Equal(0, windowsKeyStatus);
        (uint PacketId, string Function)[] cachedRequests = [.. requests];
        Assert.Equal(2, cachedRequests.Length);
        Assert.Equal((AcerProtocol.SetPacket, AcerProtocol.WindowsKey), cachedRequests[0]);
        Assert.Equal((AcerProtocol.QueryPacket, AcerProtocol.WindowsKey), cachedRequests[1]);

        // Uncached path (after ProbeStartupAsync only) falls back to ReadDeviceSettingsAsync first.
        Volatile.Write(ref recordRequests, false);
        requests.Clear();
        windowsKeyStatus = 1;
        AcerServiceClient uncachedService = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(2));

        await using PredatorPlatform uncachedPlatform = new(
            logger,
            uncachedService,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 90),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        await uncachedPlatform.ProbeStartupAsync();
        Volatile.Write(ref recordRequests, true);

        ApplyResult fallbackWriteResult = await uncachedPlatform.SetDeviceSettingAsync(
            DeviceSettingId.WindowsKey,
            enabled: false);
        Assert.True(fallbackWriteResult.IsSuccess);
        Assert.Equal(0, windowsKeyStatus);
        (uint PacketId, string Function)[] fallbackRequests = [.. requests];
        Assert.Contains(fallbackRequests, item =>
            item.PacketId == AcerProtocol.QueryPacket &&
            string.Equals(item.Function, AcerProtocol.StickyKeys, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fallbackRequests, item =>
            item.PacketId == AcerProtocol.SetPacket &&
            string.Equals(item.Function, AcerProtocol.WindowsKey, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task QueryDeviceSettingsRunsWmiKeyboardTimeoutInParallelWithTcpQueries()
    {
        TaskCompletionSource wmiStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcpSawWmiRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using TestAcerAgentServer server = new((packetId, function, _, _, _) =>
        {
            if (packetId == AcerProtocol.QueryPacket &&
                string.Equals(function, AcerProtocol.WindowsKey, StringComparison.OrdinalIgnoreCase))
            {
                bool startedInParallel = wmiStarted.Task.Wait(TimeSpan.FromSeconds(2));
                Assert.True(startedInParallel, "Expected WMI keyboard timeout query to run in parallel with TCP queries.");
                tcpSawWmiRunning.TrySetResult();
            }

            return packetId == AcerProtocol.QueryPacket &&
                string.Equals(function, AcerProtocol.OperatingMode, StringComparison.OrdinalIgnoreCase)
                ? new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""")
                : new ServerReply($$$"""{"request":"{{{function}}}","result":"0","data":{"status":1}}""");
        });

        StubLogger logger = new();
        AcerCareCenterClient unavailableCareCenter = new(logger, () => new FailingCareCenterTransport());
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(3));

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 90),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: false,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200),
            keyboardTimeoutReader: async cancellationToken =>
            {
                wmiStarted.TrySetResult();
                await tcpSawWmiRunning.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
                return true;
            });

        IReadOnlyDictionary<DeviceSettingId, DeviceSettingState> states =
            await platform.ReadDeviceSettingsAsync();

        Assert.True(states[DeviceSettingId.KeyboardBacklightTimeout].IsSupported);
        Assert.Equal(true, states[DeviceSettingId.KeyboardBacklightTimeout].Enabled);
        Assert.True(tcpSawWmiRunning.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task DiagnosticsOnlyKeyboardInfoProbeIsDeferredUntilDiagnosticsAndCached()
    {
        ConcurrentQueue<string> receivedFunctions = new();

        await using TestAcerAgentServer server = new((packetId, function, _, _, _) =>
        {
            receivedFunctions.Enqueue(function);
            if (packetId == AcerProtocol.InitializationPacket)
            {
                return function switch
                {
                    AcerProtocol.SupportKeyboardInfo =>
                        new ServerReply("""{"request":"SUPPORT_KEYBOARD_INFO","result":"0","data":{"keyboard_led_type":4}}"""),
                    AcerProtocol.Version =>
                        new ServerReply("""{"request":"VERSION","result":"0","data":"5.1.529"}"""),
                    _ => new ServerReply($$"""{"request":"{{function}}","result":"2"}""")
                };
            }

            if (packetId == AcerProtocol.QueryPacket &&
                string.Equals(function, AcerProtocol.OperatingMode, StringComparison.OrdinalIgnoreCase))
            {
                return new ServerReply("""{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""");
            }

            return new ServerReply($$"""{"request":"{{function}}","result":"2"}""");
        });

        StubLogger logger = new();
        AcerCareCenterClient unavailableCareCenter = new(logger, () => new FailingCareCenterTransport());
        AcerServiceClient service = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            connectTimeout: TimeSpan.FromSeconds(2),
            requestTimeout: TimeSpan.FromSeconds(2));

        await using PredatorPlatform platform = new(
            logger,
            service,
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            unavailableCareCenter,
            identityReader: () => new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            powerStatusReader: () => (true, 90),
            refreshRatesReader: () => [60, 165],
            currentRefreshRateReader: () => 165,
            skipWmiProbes: true,
            skipBatteryWmiProbe: true,
            backendRetryTimeout: TimeSpan.FromMilliseconds(200));

        await platform.ProbeAsync();

        string[] probeFunctions = [.. receivedFunctions];
        Assert.DoesNotContain(AcerProtocol.SupportKeyboardInfo, probeFunctions);
        Assert.DoesNotContain(AcerProtocol.SupportGpuMode, probeFunctions);
        Assert.DoesNotContain(AcerProtocol.SupportLcdOverdrive, probeFunctions);

        ControlInterfaceDiagnostics firstDiagnostics = await platform.GetControlInterfaceDiagnosticsAsync();
        ControlInterfaceDiagnostics secondDiagnostics = await platform.GetControlInterfaceDiagnosticsAsync();

        Assert.Equal(4, firstDiagnostics.AcerServiceProbe.KeyboardLedType);
        Assert.Equal(4, secondDiagnostics.AcerServiceProbe.KeyboardLedType);
        Assert.Equal(
            1,
            receivedFunctions.Count(item =>
                string.Equals(item, AcerProtocol.SupportKeyboardInfo, StringComparison.OrdinalIgnoreCase)));
    }

    private static int ReserveClosedPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed record ServerReply(string? Payload);

    private sealed class StubLogger : IAppLogger
    {
        public string LogDirectory => Path.GetTempPath();

        public void Info(string message)
        {
        }

        public void LogError(string message, Exception? exception = null)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class ActiveFanGuardOwnership : IFanGuardOwnership
    {
        public bool IsActive => true;

        public ValueTask<IFanGuardWriteLease?> AcquireHardwareWriteLeaseAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IFanGuardWriteLease?>(new ActiveLease());

        private sealed class ActiveLease : IFanGuardWriteLease
        {
            public bool IsValid => true;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FailingCareCenterTransport : ICareCenterTransport
    {
        public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("Care Center unavailable."));

        public Task SendTextAsync(string message, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<string> ReceiveTextAsync(CancellationToken cancellationToken) =>
            Task.FromException<string>(new EndOfStreamException());

        public Task CloseAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StatefulCareCenterTransport : ICareCenterTransport
    {
        private readonly Func<int> _getMode;
        private readonly Action<int> _setMode;
        private readonly Queue<string> _responses = new();

        public StatefulCareCenterTransport(Func<int> getMode, Action<int> setMode)
        {
            _getMode = getMode;
            _setMode = setMode;
        }

        public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SendTextAsync(string message, CancellationToken cancellationToken)
        {
            using JsonDocument document = JsonDocument.Parse(message);
            JsonElement root = document.RootElement;
            int packetType = root.GetProperty("PacketType").GetInt32();
            string session = root.GetProperty("Session").GetString() ?? string.Empty;
            if (packetType == 1)
            {
                string handshake = AcerCareCenterClient.ComputeExpectedHandshakeResponse();
                _responses.Enqueue(
                    $$"""{"PacketType":1,"Session":"{{session}}","Data":"{{handshake}}"}""");
                return Task.CompletedTask;
            }

            string action = root.GetProperty("Action").GetString() ?? string.Empty;
            if (string.Equals(action, "Set", StringComparison.OrdinalIgnoreCase))
            {
                int value = root.GetProperty("Param1").GetInt32();
                _setMode(value);
                _responses.Enqueue(
                    $$"""{"PacketType":3,"Session":"{{session}}","Result":{"Value":{{value}} } }""");
            }
            else
            {
                int current = _getMode();
                _responses.Enqueue(
                    $$"""{"PacketType":3,"Session":"{{session}}","Result":{"Value":{{current}} } }""");
            }

            return Task.CompletedTask;
        }

        public Task<string> ReceiveTextAsync(CancellationToken cancellationToken) =>
            _responses.Count > 0
                ? Task.FromResult(_responses.Dequeue())
                : Task.FromException<string>(new EndOfStreamException());

        public Task CloseAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestAcerAgentServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<uint, string, JsonObject?, bool, Action, ServerReply> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _acceptedConnections;

        public TestAcerAgentServer(
            Func<uint, string, JsonObject?, bool, Action, ServerReply> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public int AcceptedConnections => Volatile.Read(ref _acceptedConnections);

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch
            {
            }

            _cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                Interlocked.Increment(ref _acceptedConnections);
                _ = Task.Run(() => HandleClientAsync(client), _cts.Token);
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (NetworkStream stream = client.GetStream())
            {
                bool authenticated = false;
                byte[] buffer = new byte[64 * 1024];
                while (!_cts.IsCancellationRequested)
                {
                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        break;
                    }

                    if (read < 8)
                    {
                        break;
                    }

                    uint packetId = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4, 4));
                    string json = Encoding.UTF8.GetString(buffer, 8, read - 8);
                    JsonNode? node = JsonNode.Parse(json);
                    JsonObject? root = node as JsonObject;
                    string function = root?["Function"]?.GetValue<string>() ?? string.Empty;
                    JsonObject? parameter = root?["Parameter"] as JsonObject;
                    if (parameter is null &&
                        string.Equals(function, AcerProtocol.Challenge, StringComparison.OrdinalIgnoreCase))
                    {
                        parameter = root;
                    }

                    ServerReply reply = _handler(
                        packetId,
                        function,
                        parameter,
                        authenticated,
                        () => authenticated = true);
                    if (reply.Payload is null)
                    {
                        continue;
                    }

                    byte[] payloadBytes = Encoding.UTF8.GetBytes(reply.Payload);
                    await stream.WriteAsync(payloadBytes, _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
            }
        }
    }
}
