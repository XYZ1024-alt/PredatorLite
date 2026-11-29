using System.Globalization;
using System.Text.Json;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.Acer;

internal sealed record AcerFanDescriptor(
    string FanName,
    int FanIndex,
    int MinimumCustomSpeed,
    int MaximumCustomSpeed);

internal sealed record AcerKeyboardInfo(
    int? BacklightColorControl,
    int? KeyboardLedType,
    string? KeyboardLanguage = null,
    int? LightbarType = null)
{
    public bool IsPerKeyRgb => KeyboardLedType == 0;

    public bool SupportsColorControl => BacklightColorControl is > 0;
}

internal sealed record AcerConnectedDeviceMode(
    string ModeName,
    int ModeValue,
    int MaximumNumberOfColors);

internal sealed record AcerConnectedDeviceInfo(
    int DeviceIndex,
    string DeviceName,
    int DeviceType,
    int Brightness,
    int ActiveModeIndex,
    IReadOnlyList<AcerConnectedDeviceMode> Modes)
{
    public const int KeyboardDeviceType = 5;

    public bool IsKeyboard => DeviceType == KeyboardDeviceType;

    public bool HasModes => Modes.Count > 0;

    public bool IsLogoCandidate =>
        !IsKeyboard &&
        (HasModes || DeviceName.Contains("Logo", StringComparison.OrdinalIgnoreCase));

    public int? DirectMaximumColors
    {
        get
        {
            foreach (AcerConnectedDeviceMode mode in Modes)
            {
                if (string.Equals(mode.ModeName, "DIRECT", StringComparison.OrdinalIgnoreCase))
                {
                    return mode.MaximumNumberOfColors;
                }
            }

            return null;
        }
    }

    public int? KeyboardZoneCount
    {
        get
        {
            if (!IsKeyboard || !HasModes)
            {
                return null;
            }

            int? directColors = DirectMaximumColors;
            return directColors is > 0 ? directColors : 1;
        }
    }

    public bool IsPerKeyKeyboard => IsKeyboard && DirectMaximumColors is > 4;
}

internal sealed record AcerAgentCapabilities(
    string? Version,
    IReadOnlyList<OperatingMode> SupportedOperatingModes,
    IReadOnlyList<AcerFanDescriptor> SupportedFans,
    bool? SupportGpuModeFlag,
    int? GpuModeCapabilityMask,
    bool? SupportLcdOverdrive,
    IReadOnlyList<int> SupportedAudioModes,
    AcerKeyboardInfo? KeyboardInfo,
    IReadOnlyList<AcerConnectedDeviceInfo> ConnectedDevices,
    bool? LogoDeviceSupported)
{
    public static AcerAgentCapabilities Empty { get; } = new(
        Version: null,
        SupportedOperatingModes: [],
        SupportedFans: [],
        SupportGpuModeFlag: null,
        GpuModeCapabilityMask: null,
        SupportLcdOverdrive: null,
        SupportedAudioModes: [],
        KeyboardInfo: null,
        ConnectedDevices: [],
        LogoDeviceSupported: null);

    public bool IsPerKeyKeyboard =>
        KeyboardInfo?.IsPerKeyRgb == true ||
        ConnectedDevices.Any(device => device.IsPerKeyKeyboard);

    public bool HasAnyKeyboardLightingDevice =>
        ConnectedDevices.Any(device => device.IsKeyboard && device.HasModes);
}

internal static class AcerControlStateParser
{
    public const int OptimusGpuWireMode = 0;
    public const int DiscreteGpuWireMode = 1;
    public const int AutoHybridGpuWireMode = 2;

    private const int GpuCapabilityOptimusBit = 1;
    private const int GpuCapabilityAutoHybridBit = 4;

    private static readonly string[] VersionPropertyNames = ["version", "Version", "VERSION"];
    private static readonly string[] SupportFlagPropertyNames = ["support", "status", "value"];

    public static bool TryReadOperatingMode(AcerResponse? response, out OperatingMode mode)
    {
        mode = default;
        if (!TryReadRawMode(response, out int value) || value is < byte.MinValue or > byte.MaxValue)
        {
            return false;
        }

        OperatingMode candidate = (OperatingMode)(byte)value;
        if (!Enum.IsDefined(candidate))
        {
            return false;
        }

        mode = candidate;
        return true;
    }

    public static bool TryReadFanMode(AcerResponse? response, out FanMode mode)
    {
        mode = default;
        if (!TryReadRawMode(response, out int value) || !Enum.IsDefined(typeof(FanMode), value))
        {
            return false;
        }

        mode = (FanMode)value;
        return true;
    }

    public static bool TryReadGpuMuxMode(AcerResponse? response, out GpuMuxMode mode) =>
        TryReadGpuMuxMode(response, out mode, out _);

    public static bool TryReadGpuMuxMode(
        AcerResponse? response,
        out GpuMuxMode mode,
        out int rawWireMode)
    {
        mode = default;
        rawWireMode = 0;
        if (!TryReadRawMode(response, out int value))
        {
            return false;
        }

        return TryMapGpuMuxWireMode(value, out mode, out rawWireMode);
    }

    public static bool TryReadGpuMuxMode(JsonElement data, out GpuMuxMode mode) =>
        TryReadGpuMuxMode(data, out mode, out _);

    public static bool TryReadGpuMuxMode(
        JsonElement data,
        out GpuMuxMode mode,
        out int rawWireMode)
    {
        mode = default;
        rawWireMode = 0;
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("mode", out JsonElement property) ||
            !TryReadFlexibleInt(property, allowBoolean: false, out int value))
        {
            return false;
        }

        return TryMapGpuMuxWireMode(value, out mode, out rawWireMode);
    }

    public static int ResolveHybridGpuWireMode(int? capabilityMask, int? observedRawMode)
    {
        if (capabilityMask is int mask and >= 1 and <= 7)
        {
            if ((mask & GpuCapabilityAutoHybridBit) != 0)
            {
                return AutoHybridGpuWireMode;
            }

            if ((mask & GpuCapabilityOptimusBit) != 0)
            {
                return OptimusGpuWireMode;
            }

            return AutoHybridGpuWireMode;
        }

        return observedRawMode == OptimusGpuWireMode
            ? OptimusGpuWireMode
            : AutoHybridGpuWireMode;
    }

    public static int ResolveGpuWireMode(
        GpuMuxMode mode,
        int? capabilityMask,
        int? observedRawMode) =>
        mode == GpuMuxMode.Discrete
            ? DiscreteGpuWireMode
            : ResolveHybridGpuWireMode(capabilityMask, observedRawMode);

    public static bool TryReadVersion(AcerResponse? response, out string? version)
    {
        version = null;
        if (response?.IsSuccess != true || response.Data is not JsonElement data)
        {
            return false;
        }

        switch (data.ValueKind)
        {
            case JsonValueKind.String:
                string? direct = data.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    version = direct;
                    return true;
                }

                return false;

            case JsonValueKind.Object:
                foreach (string propertyName in VersionPropertyNames)
                {
                    if (data.TryGetProperty(propertyName, out JsonElement property) &&
                        property.ValueKind == JsonValueKind.String)
                    {
                        string? value = property.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            version = value;
                            return true;
                        }
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (JsonElement item in data.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? value = item.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            version = value;
                            return true;
                        }
                    }
                }

                return false;

            default:
                return false;
        }
    }

    public static bool TryReadSupportedOperatingModes(
        AcerResponse? response,
        out IReadOnlyList<OperatingMode> modes)
    {
        modes = [];
        if (response?.IsSuccess != true || response.Data is not { ValueKind: JsonValueKind.Array } array)
        {
            return false;
        }

        List<OperatingMode> parsed = [];
        HashSet<OperatingMode> seen = [];
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (!TryReadFlexibleInt(item, allowBoolean: false, out int value) ||
                value is < byte.MinValue or > byte.MaxValue)
            {
                continue;
            }

            OperatingMode candidate = (OperatingMode)(byte)value;
            if (Enum.IsDefined(candidate) && seen.Add(candidate))
            {
                parsed.Add(candidate);
            }
        }

        modes = parsed;
        return true;
    }

    public static bool TryReadSupportedFans(
        AcerResponse? response,
        out IReadOnlyList<AcerFanDescriptor> fans)
    {
        fans = [];
        if (response?.IsSuccess != true || response.Data is not { ValueKind: JsonValueKind.Array } array)
        {
            return false;
        }

        List<AcerFanDescriptor> parsed = [];
        HashSet<(string Name, int Index)> seen = [];
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!item.TryGetProperty("fan_name", out JsonElement nameElement) ||
                nameElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string? fanName = nameElement.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(fanName))
            {
                continue;
            }

            int fanIndex = 0;
            if (item.TryGetProperty("fan_index", out JsonElement indexElement))
            {
                if (!TryReadFlexibleInt(indexElement, allowBoolean: false, out fanIndex) || fanIndex < 0)
                {
                    continue;
                }
            }

            int minSpeed = 0;
            if (item.TryGetProperty("fan_custom_min_speed", out JsonElement minElement) &&
                TryReadFlexibleInt(minElement, allowBoolean: false, out int parsedMin))
            {
                minSpeed = Math.Clamp(parsedMin, 0, 100);
            }

            int maxSpeed = 100;
            if (item.TryGetProperty("fan_custom_max_speed", out JsonElement maxElement) &&
                TryReadFlexibleInt(maxElement, allowBoolean: false, out int parsedMax))
            {
                maxSpeed = Math.Clamp(parsedMax, 0, 100);
            }

            if (maxSpeed < minSpeed)
            {
                maxSpeed = minSpeed;
            }

            if (seen.Add((fanName.ToUpperInvariant(), fanIndex)))
            {
                parsed.Add(new AcerFanDescriptor(fanName, fanIndex, minSpeed, maxSpeed));
            }
        }

        if (parsed.Count == 0)
        {
            return false;
        }

        fans = parsed;
        return true;
    }

    public static bool TryReadSupportFlag(AcerResponse? response, out bool supported)
    {
        supported = false;
        if (response?.IsSuccess != true || response.Data is not JsonElement data)
        {
            return false;
        }

        return TryReadSupportFlagElement(data, out supported);
    }

    public static bool TryReadGpuModeCapabilityMask(AcerResponse? response, out int capabilityMask)
    {
        capabilityMask = 0;
        if (response?.IsSuccess != true)
        {
            return false;
        }

        if (response.Data is JsonElement data &&
            TryExtractGpuCapabilityMask(data, out int fromData))
        {
            capabilityMask = fromData;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(response.Raw))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(response.Raw);
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty(AcerProtocol.SupportGpuModeCapability, out JsonElement legacyElement) &&
                    TryExtractGpuCapabilityMask(legacyElement, out int fromLegacy))
                {
                    capabilityMask = fromLegacy;
                    return true;
                }
            }
            catch (JsonException)
            {
            }
        }

        return false;
    }

    public static bool TryReadSupportedAudioModes(
        AcerResponse? response,
        out IReadOnlyList<int> audioModes)
    {
        audioModes = [];
        if (response?.IsSuccess != true || response.Data is not { ValueKind: JsonValueKind.Array } array)
        {
            return false;
        }

        List<int> parsed = [];
        HashSet<int> seen = [];
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (TryReadFlexibleInt(item, allowBoolean: false, out int value) && seen.Add(value))
            {
                parsed.Add(value);
            }
        }

        audioModes = parsed;
        return true;
    }

    public static bool TryReadKeyboardInfo(
        AcerResponse? response,
        out AcerKeyboardInfo? keyboardInfo)
    {
        keyboardInfo = null;
        if (response?.IsSuccess != true || response.Data is not { ValueKind: JsonValueKind.Object } data)
        {
            return false;
        }

        int? colorControl = TryReadNamedInt(data, "keyboard_backlight_color_control")
            ?? TryReadNamedInt(data, "backlight_color_control");
        int? ledType = TryReadNamedInt(data, "keyboard_led_type");
        string? language = TryReadNamedStringOrInt(data, "keyboard_language");
        int? lightbarType = TryReadNamedInt(data, "lightbar_type");

        if (!colorControl.HasValue &&
            !ledType.HasValue &&
            language is null &&
            !lightbarType.HasValue)
        {
            return false;
        }

        keyboardInfo = new AcerKeyboardInfo(colorControl, ledType, language, lightbarType);
        return true;
    }

    public static bool TryReadConnectedDevices(
        AcerResponse? response,
        out IReadOnlyList<AcerConnectedDeviceInfo> devices)
    {
        devices = [];
        if (response?.IsSuccess != true || response.Data is not { ValueKind: JsonValueKind.Array } array)
        {
            return false;
        }

        List<AcerConnectedDeviceInfo> parsed = [];
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!item.TryGetProperty("device_type", out JsonElement typeElement) ||
                !TryReadFlexibleInt(typeElement, allowBoolean: false, out int deviceType))
            {
                continue;
            }

            int deviceIndex = TryReadNamedInt(item, "device_index") ?? 0;
            string deviceName = item.TryGetProperty("device_name", out JsonElement nameElement) &&
                nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            int brightness = TryReadNamedInt(item, "brightness") ?? 0;
            int activeModeIndex = TryReadNamedInt(item, "active_mode_index") ?? 0;

            List<AcerConnectedDeviceMode> modes = [];
            if (item.TryGetProperty("vector_of_modes", out JsonElement modesElement) &&
                modesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement modeElement in modesElement.EnumerateArray())
                {
                    if (modeElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string modeName = modeElement.TryGetProperty("mode_name", out JsonElement modeNameElement) &&
                        modeNameElement.ValueKind == JsonValueKind.String
                        ? modeNameElement.GetString()?.Trim() ?? string.Empty
                        : string.Empty;
                    int modeValue = TryReadNamedInt(modeElement, "mode_value") ?? 0;
                    int maxColors = TryReadNamedInt(modeElement, "maximum_number_of_colors") ?? 0;
                    modes.Add(new AcerConnectedDeviceMode(modeName, modeValue, maxColors));
                }
            }

            parsed.Add(new AcerConnectedDeviceInfo(
                deviceIndex,
                deviceName,
                deviceType,
                brightness,
                activeModeIndex,
                modes));
        }

        devices = parsed;
        return true;
    }

    public static bool HasLogoConnectedDevice(IReadOnlyList<AcerConnectedDeviceInfo> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        foreach (AcerConnectedDeviceInfo device in devices)
        {
            if (device.IsLogoCandidate)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMapGpuMuxWireMode(int value, out GpuMuxMode mode, out int rawWireMode)
    {
        switch (value)
        {
            case OptimusGpuWireMode:
                mode = GpuMuxMode.Hybrid;
                rawWireMode = OptimusGpuWireMode;
                return true;
            case DiscreteGpuWireMode:
                mode = GpuMuxMode.Discrete;
                rawWireMode = DiscreteGpuWireMode;
                return true;
            case AutoHybridGpuWireMode:
                mode = GpuMuxMode.Hybrid;
                rawWireMode = AutoHybridGpuWireMode;
                return true;
            default:
                mode = default;
                rawWireMode = 0;
                return false;
        }
    }

    private static bool TryExtractGpuCapabilityMask(JsonElement element, out int mask)
    {
        mask = 0;
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (TryReadFlexibleInt(item, allowBoolean: false, out int candidate) &&
                        candidate is >= 1 and <= 7)
                    {
                        mask = candidate;
                        return true;
                    }

                    return false;
                }

                return false;

            case JsonValueKind.Number:
            case JsonValueKind.String:
                if (TryReadFlexibleInt(element, allowBoolean: false, out int scalar) &&
                    scalar is >= 1 and <= 7)
                {
                    mask = scalar;
                    return true;
                }

                return false;

            case JsonValueKind.Object:
                if (element.TryGetProperty(AcerProtocol.SupportGpuModeCapability, out JsonElement nested))
                {
                    return TryExtractGpuCapabilityMask(nested, out mask);
                }

                return false;

            default:
                return false;
        }
    }

    private static bool TryReadSupportFlagElement(JsonElement element, out bool supported)
    {
        supported = false;
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (TryReadFlexibleInt(item, allowBoolean: true, out int arrayValue))
                    {
                        supported = arrayValue != 0;
                        return true;
                    }

                    return false;
                }

                return false;

            case JsonValueKind.Number:
            case JsonValueKind.String:
            case JsonValueKind.True:
            case JsonValueKind.False:
                if (TryReadFlexibleInt(element, allowBoolean: true, out int scalar))
                {
                    supported = scalar != 0;
                    return true;
                }

                return false;

            case JsonValueKind.Object:
                foreach (string propertyName in SupportFlagPropertyNames)
                {
                    if (element.TryGetProperty(propertyName, out JsonElement property) &&
                        TryReadFlexibleInt(property, allowBoolean: true, out int propValue))
                    {
                        supported = propValue != 0;
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    private static int? TryReadNamedInt(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement property) &&
        TryReadFlexibleInt(property, allowBoolean: false, out int value)
            ? value
            : null;

    private static string? TryReadNamedStringOrInt(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            string? value = property.GetString()?.Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out int intValue))
        {
            return intValue.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static bool TryReadRawMode(AcerResponse? response, out int value)
    {
        value = 0;
        return response?.IsSuccess == true && response.TryGetInt("mode", out value);
    }

    private static bool TryReadFlexibleInt(JsonElement element, bool allowBoolean, out int value)
    {
        value = 0;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(
                element.GetString()?.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value),
            JsonValueKind.True when allowBoolean => SetIntValue(1, out value),
            JsonValueKind.False when allowBoolean => SetIntValue(0, out value),
            _ => false
        };
    }

    private static bool SetIntValue(int input, out int value)
    {
        value = input;
        return true;
    }
}
