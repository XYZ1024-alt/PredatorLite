using System.Text.Json;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerControlStateParserTests
{
    [Theory]
    [InlineData(0, OperatingMode.Silent)]
    [InlineData(1, OperatingMode.Balanced)]
    [InlineData(4, OperatingMode.Performance)]
    [InlineData(5, OperatingMode.Turbo)]
    [InlineData(6, OperatingMode.Eco)]
    public void OperatingModeAcceptsDefinedByteValues(int value, OperatingMode expected)
    {
        Assert.True(AcerControlStateParser.TryReadOperatingMode(CreateResponse(value), out OperatingMode mode));
        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(255)]
    [InlineData(260)]
    public void OperatingModeRejectsOutOfRangeAndUnknownValues(int value)
    {
        Assert.False(AcerControlStateParser.TryReadOperatingMode(CreateResponse(value), out _));
    }

    [Theory]
    [InlineData(0, FanMode.Auto)]
    [InlineData(1, FanMode.Max)]
    [InlineData(2, FanMode.Custom)]
    public void FanModeAcceptsDefinedValues(int value, FanMode expected)
    {
        Assert.True(AcerControlStateParser.TryReadFanMode(CreateResponse(value), out FanMode mode));
        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData(0, GpuMuxMode.Hybrid)]
    [InlineData(1, GpuMuxMode.Discrete)]
    [InlineData(2, GpuMuxMode.Hybrid)]
    public void GpuMuxModeAcceptsOptimusDiscreteAndAutoHybridValues(int value, GpuMuxMode expected)
    {
        AcerResponse response = CreateResponse(value);

        Assert.True(AcerControlStateParser.TryReadGpuMuxMode(response, out GpuMuxMode mode));
        Assert.Equal(expected, mode);

        Assert.True(AcerControlStateParser.TryReadGpuMuxMode(response, out GpuMuxMode modeWithRaw, out int rawWireMode));
        Assert.Equal(expected, modeWithRaw);
        Assert.Equal(value, rawWireMode);

        Assert.True(AcerControlStateParser.TryReadGpuMuxMode(response.Data!.Value, out GpuMuxMode elementMode, out int elementRaw));
        Assert.Equal(expected, elementMode);
        Assert.Equal(value, elementRaw);
    }

    [Fact]
    public void MissingModeFieldIsRejected()
    {
        AcerResponse response = CreateResponseJson("{}");

        Assert.False(AcerControlStateParser.TryReadOperatingMode(response, out _));
        Assert.False(AcerControlStateParser.TryReadFanMode(response, out _));
        Assert.False(AcerControlStateParser.TryReadGpuMuxMode(response, out _));
        Assert.False(AcerControlStateParser.TryReadGpuMuxMode(response, out _, out _));
    }

    [Fact]
    public void FailedResponseIsRejectedEvenWithValidModeData()
    {
        AcerResponse response = CreateResponse(4) with { Result = 1 };

        Assert.False(AcerControlStateParser.TryReadOperatingMode(response, out _));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(260)]
    public void FanModeRejectsUnknownValues(int value)
    {
        Assert.False(AcerControlStateParser.TryReadFanMode(CreateResponse(value), out _));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(260)]
    public void GpuMuxModeRejectsIgpuOnlyAndUnknownValues(int value)
    {
        AcerResponse response = CreateResponse(value);

        Assert.False(AcerControlStateParser.TryReadGpuMuxMode(response, out _));
        Assert.False(AcerControlStateParser.TryReadGpuMuxMode(response, out _, out _));
        Assert.False(AcerControlStateParser.TryReadGpuMuxMode(response.Data!.Value, out _, out _));
    }

    [Theory]
    [InlineData(null, null, 2)]
    [InlineData(null, 1, 2)]
    [InlineData(null, 2, 2)]
    [InlineData(null, 0, 0)]
    [InlineData(7, null, 2)]
    [InlineData(7, 0, 2)]
    [InlineData(6, 1, 2)]
    [InlineData(4, null, 2)]
    [InlineData(3, null, 0)]
    [InlineData(3, 1, 0)]
    [InlineData(1, null, 0)]
    [InlineData(2, null, 2)]
    public void ResolveHybridGpuWireModeSelectsAutoOrOptimusFromCapabilityMask(
        int? capabilityMask,
        int? observedRawMode,
        int expectedWireMode)
    {
        Assert.Equal(
            expectedWireMode,
            AcerControlStateParser.ResolveHybridGpuWireMode(capabilityMask, observedRawMode));
        Assert.Equal(
            1,
            AcerControlStateParser.ResolveGpuWireMode(GpuMuxMode.Discrete, capabilityMask, observedRawMode));
    }

    [Fact]
    public void TryReadSupportedOperatingModesParsesKnownValuesAndDropsUnknowns()
    {
        AcerResponse response = CreateResponseJson("""[0, "1", 2, 4, 5, "6", 99, 1]""");
        OperatingMode[] expected =
        [
            OperatingMode.Silent,
            OperatingMode.Balanced,
            OperatingMode.Performance,
            OperatingMode.Turbo,
            OperatingMode.Eco
        ];

        Assert.True(AcerControlStateParser.TryReadSupportedOperatingModes(
            response,
            out IReadOnlyList<OperatingMode> modes));
        Assert.Equal(expected, modes);
    }

    [Fact]
    public void TryReadVersionAndAudioModesParseValidResponses()
    {
        Assert.True(AcerControlStateParser.TryReadVersion(CreateResponseJson(""" "5.2.1000" """), out string? direct));
        Assert.Equal("5.2.1000", direct);
        Assert.True(AcerControlStateParser.TryReadVersion(CreateResponseJson("""{"version":"5.2.1001"}"""), out string? fromObject));
        Assert.Equal("5.2.1001", fromObject);

        int[] expectedAudio = [0, 1, 2, 3, 4, 5, 6, 10];
        Assert.True(AcerControlStateParser.TryReadSupportedAudioModes(
            CreateResponseJson("""[0, "1", 2, 3, 4, 5, 6, 10, 1]"""),
            out IReadOnlyList<int> audioModes));
        Assert.Equal(expectedAudio, audioModes);
        Assert.False(AcerControlStateParser.TryReadSupportedAudioModes(
            CreateResponseJson("[0]") with { Result = 1 },
            out _));
    }

    [Fact]
    public void TryReadSupportedFansParsesNumbersAndNumericStringsAndKeysOnNameAndIndex()
    {
        const string json = """
            [
              {"fan_index": 0, "fan_name": "CPU", "fan_custom_min_speed": 0, "fan_custom_max_speed": 100},
              {"fan_index": "0", "fan_name": "GPU", "fan_custom_min_speed": "10", "fan_custom_max_speed": "100"},
              {"fan_index": 1, "fan_name": "GPU2", "fan_custom_min_speed": 20, "fan_custom_max_speed": 95},
              {"fan_index": 0, "fan_name": "cpu", "fan_custom_min_speed": 15, "fan_custom_max_speed": 80}
            ]
            """;
        AcerResponse response = CreateResponseJson(json);

        Assert.True(AcerControlStateParser.TryReadSupportedFans(
            response,
            out IReadOnlyList<AcerFanDescriptor> fans));
        Assert.Equal(3, fans.Count);
        Assert.Equal(new AcerFanDescriptor("CPU", 0, 0, 100), fans[0]);
        Assert.Equal(new AcerFanDescriptor("GPU", 0, 10, 100), fans[1]);
        Assert.Equal(new AcerFanDescriptor("GPU2", 1, 20, 95), fans[2]);
    }

    [Theory]
    [InlineData("[7]", 7)]
    [InlineData("""["3"]""", 3)]
    [InlineData("[6]", 6)]
    [InlineData("1", 1)]
    public void TryReadGpuModeCapabilityMaskAcceptsValidRange(string dataJson, int expectedMask)
    {
        AcerResponse response = CreateResponseJson(dataJson);

        Assert.True(AcerControlStateParser.TryReadGpuModeCapabilityMask(response, out int mask));
        Assert.Equal(expectedMask, mask);
    }

    [Fact]
    public void TryReadGpuModeCapabilityMaskAcceptsLegacyTopLevelShapeAndRejectsOutOfRange()
    {
        const string legacyRaw = """{"result":"0","SUPPORT_GPU_MODE_CAPABILITY":[3]}""";
        AcerResponse legacy = new(0, string.Empty, null, legacyRaw);

        Assert.True(AcerControlStateParser.TryReadGpuModeCapabilityMask(legacy, out int mask));
        Assert.Equal(3, mask);

        Assert.False(AcerControlStateParser.TryReadGpuModeCapabilityMask(CreateResponseJson("[0]"), out _));
        Assert.False(AcerControlStateParser.TryReadGpuModeCapabilityMask(CreateResponseJson("[8]"), out _));
    }

    [Theory]
    [InlineData("[1]", true)]
    [InlineData("""["1"]""", true)]
    [InlineData("[0]", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    public void TryReadSupportFlagParsesLcdOverdriveAndGpuSupportResponses(string dataJson, bool expected)
    {
        Assert.True(AcerControlStateParser.TryReadSupportFlag(CreateResponseJson(dataJson), out bool supported));
        Assert.Equal(expected, supported);
    }

    [Fact]
    public void TryReadKeyboardInfoSupportsBothBacklightPropertySpellings()
    {
        AcerResponse primary = CreateResponseJson(
            """{"keyboard_backlight_color_control":2,"keyboard_led_type":4,"keyboard_language":"US","lightbar_type":1}""");
        AcerResponse alternate = CreateResponseJson(
            """{"backlight_color_control":"2","keyboard_led_type":"0"}""");

        Assert.True(AcerControlStateParser.TryReadKeyboardInfo(primary, out AcerKeyboardInfo? primaryInfo));
        Assert.NotNull(primaryInfo);
        Assert.Equal(2, primaryInfo.BacklightColorControl);
        Assert.Equal(4, primaryInfo.KeyboardLedType);
        Assert.Equal("US", primaryInfo.KeyboardLanguage);
        Assert.Equal(1, primaryInfo.LightbarType);
        Assert.False(primaryInfo.IsPerKeyRgb);
        Assert.True(primaryInfo.SupportsColorControl);

        Assert.True(AcerControlStateParser.TryReadKeyboardInfo(alternate, out AcerKeyboardInfo? alternateInfo));
        Assert.NotNull(alternateInfo);
        Assert.Equal(2, alternateInfo.BacklightColorControl);
        Assert.Equal(0, alternateInfo.KeyboardLedType);
        Assert.True(alternateInfo.IsPerKeyRgb);

        Assert.False(AcerControlStateParser.TryReadKeyboardInfo(CreateResponseJson("{}"), out _));
    }

    [Fact]
    public void TryReadConnectedDevicesDetectsZoneCountPerKeyAndLogoCandidates()
    {
        const string fourZoneAndLogoJson = """
            [
              {
                "device_index": 0,
                "device_name": "Predator Keyboard",
                "device_type": 5,
                "brightness": 5,
                "active_mode_index": 0,
                "vector_of_modes": [
                  {"mode_name": "STATIC", "mode_value": 1, "maximum_number_of_colors": 1},
                  {"mode_name": "DIRECT", "mode_value": 2, "maximum_number_of_colors": 4}
                ]
              },
              {
                "device_index": 1,
                "device_name": "Predator Logo",
                "device_type": 4,
                "brightness": 5,
                "active_mode_index": 0,
                "vector_of_modes": [
                  {"mode_name": "STATIC", "mode_value": 1, "maximum_number_of_colors": 1}
                ]
              }
            ]
            """;

        Assert.True(AcerControlStateParser.TryReadConnectedDevices(
            CreateResponseJson(fourZoneAndLogoJson),
            out IReadOnlyList<AcerConnectedDeviceInfo> devices));
        Assert.Equal(2, devices.Count);
        Assert.True(devices[0].IsKeyboard);
        Assert.Equal(4, devices[0].KeyboardZoneCount);
        Assert.False(devices[0].IsPerKeyKeyboard);
        Assert.True(devices[1].IsLogoCandidate);
        Assert.True(AcerControlStateParser.HasLogoConnectedDevice(devices));

        const string perKeyKeyboardOnlyJson = """
            [
              {
                "device_index": 0,
                "device_name": "USB Per-Key Keyboard",
                "device_type": 5,
                "brightness": 5,
                "active_mode_index": 0,
                "vector_of_modes": [
                  {"mode_name": "DIRECT", "mode_value": 2, "maximum_number_of_colors": 102}
                ]
              }
            ]
            """;

        Assert.True(AcerControlStateParser.TryReadConnectedDevices(
            CreateResponseJson(perKeyKeyboardOnlyJson),
            out IReadOnlyList<AcerConnectedDeviceInfo> perKeyDevices));
        AcerConnectedDeviceInfo keyboard = Assert.Single(perKeyDevices);
        Assert.True(keyboard.IsKeyboard);
        Assert.True(keyboard.IsPerKeyKeyboard);
        Assert.Equal(102, keyboard.KeyboardZoneCount);
        Assert.False(AcerControlStateParser.HasLogoConnectedDevice(perKeyDevices));

        const string singleZoneAndNoModesJson = """
            [
              {
                "device_index": 0,
                "device_name": "Single Zone KB",
                "device_type": 5,
                "vector_of_modes": [
                  {"mode_name": "STATIC", "mode_value": 1, "maximum_number_of_colors": 1}
                ]
              },
              {
                "device_index": 1,
                "device_name": "Unlit KB",
                "device_type": 5,
                "vector_of_modes": []
              }
            ]
            """;

        Assert.True(AcerControlStateParser.TryReadConnectedDevices(
            CreateResponseJson(singleZoneAndNoModesJson),
            out IReadOnlyList<AcerConnectedDeviceInfo> fallbackDevices));
        Assert.Equal(2, fallbackDevices.Count);
        Assert.Equal(1, fallbackDevices[0].KeyboardZoneCount);
        Assert.Null(fallbackDevices[1].KeyboardZoneCount);
    }

    private static AcerResponse CreateResponse(int mode) =>
        CreateResponseJson($"{{\"mode\":{mode}}}");

    private static AcerResponse CreateResponseJson(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return new AcerResponse(0, "test", document.RootElement.Clone(), json);
    }
}
