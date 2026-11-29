using System.ComponentModel;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Platform.Windows.Acer;

public sealed class AcerWmiClient
{
    private static readonly string[] RelevantWmiClassMarkers =
    [
        "Acer",
        "Predator",
        "APGe",
        "Battery"
    ];

    private readonly object _sync = new();
    private readonly IAppLogger _logger;

    public AcerWmiClient(IAppLogger logger)
    {
        _logger = logger;
    }

    public static Task<bool> IsGamingInterfaceAvailableAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ProbeClassCore(AcerProtocol.GamingClass, logger: null).Available, cancellationToken);

    public static Task<bool> IsBatteryInterfaceAvailableAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ProbeClassCore(AcerProtocol.BatteryClass, logger: null).Available, cancellationToken);

    public WmiClassProbeResult ProbeClass(string className) =>
        ProbeClassCore(className, _logger);

    public Task<WmiClassProbeResult> ProbeClassAsync(
        string className,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ProbeClass(className), cancellationToken);

    public IReadOnlyList<WmiClassProbeResult> ProbeControlClasses() =>
    [
        ProbeClass(AcerProtocol.GamingClass),
        ProbeClass(AcerProtocol.ApgeClass),
        ProbeClass(AcerProtocol.BatteryClass)
    ];

    public Task<IReadOnlyList<WmiClassProbeResult>> ProbeControlClassesAsync(
        CancellationToken cancellationToken = default) =>
        Task.Run(ProbeControlClasses, cancellationToken);

    public IReadOnlyList<string> DiscoverAcerWmiClasses()
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                AcerProtocol.WmiNamespace,
                "SELECT * FROM meta_class");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            List<string?> names = [];
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    names.Add(item["__CLASS"]?.ToString());
                }
            }

            return FilterRelevantWmiClasses(names);
        }
        catch (ManagementException exception)
        {
            WmiClassProbeResult failure = CreateManagementProbeFailure(
                "meta_class",
                exception.ErrorCode,
                exception.HResult,
                exception.Message);
            _logger.Info(
                $"WMI class discovery in {AcerProtocol.WmiNamespace} failed: " +
                $"{failure.ErrorCode} ({failure.Detail}).");
            return [];
        }
        catch (UnauthorizedAccessException exception)
        {
            WmiClassProbeResult failure = CreateProbeFailure("meta_class", exception);
            _logger.Info(
                $"WMI class discovery in {AcerProtocol.WmiNamespace} was denied: " +
                $"{failure.ErrorCode} ({failure.Detail}).");
            return [];
        }
        catch (COMException exception)
        {
            WmiClassProbeResult failure = CreateProbeFailure("meta_class", exception);
            _logger.Info(
                $"WMI class discovery in {AcerProtocol.WmiNamespace} failed: " +
                $"{failure.ErrorCode} ({failure.Detail}).");
            return [];
        }
        catch (Exception exception)
        {
            _logger.LogError($"WMI class discovery in {AcerProtocol.WmiNamespace} failed", exception);
            return [];
        }
    }

    public Task<IReadOnlyList<string>> DiscoverAcerWmiClassesAsync(
        CancellationToken cancellationToken = default) =>
        Task.Run(DiscoverAcerWmiClasses, cancellationToken);

    internal Task<AcerWmiSensorReadings> ReadSensorsAsync(
        AcerWmiSensorRequirements requirements,
        CancellationToken cancellationToken = default)
    {
        if (requirements == AcerWmiSensorRequirements.None)
        {
            return Task.FromResult(new AcerWmiSensorReadings());
        }

        return Task.Run(() =>
        {
            lock (_sync)
            {
                try
                {
                    using ManagementObject? gaming = FindFirst(AcerProtocol.GamingClass);
                    if (gaming is null)
                    {
                        return new AcerWmiSensorReadings();
                    }

                    return new AcerWmiSensorReadings(
                        CpuTemperatureC: ReadSensor(
                            gaming,
                            requirements,
                            AcerWmiSensorRequirements.CpuTemperature,
                            AcerProtocol.CpuTemperatureSensor),
                        GpuTemperatureC: ReadSensor(
                            gaming,
                            requirements,
                            AcerWmiSensorRequirements.GpuTemperature,
                            AcerProtocol.GpuTemperatureSensor),
                        CpuFanRpm: ReadSensor(
                            gaming,
                            requirements,
                            AcerWmiSensorRequirements.CpuFan,
                            AcerProtocol.CpuFanRpmSensor),
                        GpuFanRpm: ReadSensor(
                            gaming,
                            requirements,
                            AcerWmiSensorRequirements.GpuFan,
                            AcerProtocol.GpuFanRpmSensor));
                }
                catch (Exception exception)
                {
                    _logger.LogError("Acer WMI sensor batch failed", exception);
                    return new AcerWmiSensorReadings();
                }
            }
        }, cancellationToken);
    }

    public Task<OperatingMode?> ReadOperatingModeAsync(CancellationToken cancellationToken = default) =>
        Task.Run<OperatingMode?>(() =>
        {
            (bool success, ulong output) = InvokeGaming(AcerProtocol.GetMiscSetting, 0x0B);
            if (!success)
            {
                return null;
            }

            OperatingMode mode = (OperatingMode)((output >> 8) & 0xFF);
            return Enum.IsDefined(mode) ? mode : null;
        }, cancellationToken);

    public Task<bool> SetOperatingModeAsync(OperatingMode mode, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            return Task.FromResult(false);
        }

        return Task.Run(() =>
        {
            ulong input = 0x0Bul | ((ulong)(byte)mode << 8);
            return InvokeGaming(AcerProtocol.SetMiscSetting, input).success;
        }, cancellationToken);
    }

    public Task<bool> SetFanModeAsync(
        FanMode mode,
        int cpuSpeedPercent,
        int gpuSpeedPercent,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            return Task.FromResult(false);
        }

        return Task.Run(() =>
        {
            ulong behavior = mode switch
            {
                FanMode.Auto => 0x410009ul,
                FanMode.Max => 0x820009ul,
                FanMode.Custom => 0xC30009ul,
                _ => 0x410009ul
            };

            if (!InvokeGaming(AcerProtocol.SetFanBehavior, behavior).success)
            {
                return false;
            }

            if (mode != FanMode.Custom)
            {
                return true;
            }

            return SetFanSpeed(channel: 1, cpuSpeedPercent) && SetFanSpeed(channel: 4, gpuSpeedPercent);
        }, cancellationToken);
    }

    public Task<bool> SetChargeLimitAsync(bool limitTo80Percent, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            lock (_sync)
            {
                try
                {
                    using ManagementObject? battery = FindFirst(AcerProtocol.BatteryClass);
                    if (battery is null)
                    {
                        return false;
                    }

                    using ManagementBaseObject input = battery.GetMethodParameters(AcerProtocol.SetBatteryHealth);
                    input["uBatteryNo"] = (byte)1;
                    input["uFunctionMask"] = (byte)1;
                    input["uFunctionStatus"] = (byte)(limitTo80Percent ? 1 : 0);
                    input["uReservedIn"] = new byte[] { 0, 0, 0, 0, 0 };
                    using ManagementBaseObject? _ = battery.InvokeMethod(
                        AcerProtocol.SetBatteryHealth,
                        input,
                        WmiOperationOptions.CreateInvokeMethodOptions());
                    return true;
                }
                catch (Exception exception)
                {
                    _logger.LogError("Battery charge limit WMI request failed", exception);
                    return false;
                }
            }
        }, cancellationToken);

    public Task<bool?> ReadChargeLimitAsync(CancellationToken cancellationToken = default) =>
        Task.Run<bool?>(() =>
        {
            lock (_sync)
            {
                try
                {
                    using ManagementObject? battery = FindFirst(AcerProtocol.BatteryClass);
                    if (battery is null)
                    {
                        return null;
                    }

                    using ManagementBaseObject input = battery.GetMethodParameters(AcerProtocol.GetBatteryHealth);
                    input["uBatteryNo"] = (byte)1;
                    input["uFunctionQuery"] = (byte)1;
                    input["uReserved"] = new byte[] { 0, 0 };
                    using ManagementBaseObject? output = battery.InvokeMethod(
                        AcerProtocol.GetBatteryHealth,
                        input,
                        WmiOperationOptions.CreateInvokeMethodOptions());
                    if (output?["uFunctionStatus"] is byte[] bytes && bytes.Length > 0)
                    {
                        return bytes[0] == 1;
                    }

                    object? status = output?["uFunctionStatus"];
                    return status is null
                        ? null
                        : Convert.ToInt32(status, CultureInfo.InvariantCulture) == 1;
                }
                catch (Exception exception)
                {
                    _logger.LogError("Battery charge limit query failed", exception);
                    return null;
                }
            }
        }, cancellationToken);

    public Task<bool?> ReadKeyboardTimeoutAsync(CancellationToken cancellationToken = default) =>
        Task.Run<bool?>(() =>
        {
            ulong output = InvokeApge(AcerProtocol.ApgeGetFunction, 0x88401ul);
            return output == 0 ? null : output == 0x1E0000080000ul;
        }, cancellationToken);

    public Task<bool> SetKeyboardTimeoutAsync(bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            ulong input = enabled ? 0x1E0000088402ul : 0x88402ul;
            return InvokeApge(AcerProtocol.ApgeSetFunction, input) != 0;
        }, cancellationToken);

    public Task<bool> SetLcdOverdriveAsync(bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => InvokeGaming(AcerProtocol.SetProfile, enabled ? 0x1000000000010ul : 0x10ul).success,
            cancellationToken);

    public void ApplyWindowsPowerOverlay(OperatingMode mode)
    {
        Guid scheme = mode switch
        {
            OperatingMode.Silent or OperatingMode.Eco => AcerProtocol.PowerEfficiency,
            OperatingMode.Performance or OperatingMode.Turbo => AcerProtocol.PowerPerformance,
            _ => AcerProtocol.PowerBalanced
        };

        try
        {
            uint result = PowerSetActiveOverlayScheme(scheme);
            if (result != 0)
            {
                _logger.LogError(
                    "Windows power overlay update failed",
                    new Win32Exception(unchecked((int)result)));
            }
        }
        catch (Exception exception)
        {
            _logger.LogError("Windows power overlay update failed", exception);
        }
    }

    internal static bool IsRelevantWmiClassName(string? className) =>
        !string.IsNullOrWhiteSpace(className) &&
        !className.StartsWith("__", StringComparison.Ordinal) &&
        RelevantWmiClassMarkers.Any(marker =>
            className.Contains(marker, StringComparison.OrdinalIgnoreCase));

    internal static IReadOnlyList<string> FilterRelevantWmiClasses(IEnumerable<string?> classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        HashSet<string> matched = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? name in classNames)
        {
            if (IsRelevantWmiClassName(name))
            {
                matched.Add(name!.Trim());
            }
        }

        return matched.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static WmiClassProbeResult CreateManagementProbeFailure(
        string className,
        ManagementStatus errorCode,
        int hResult,
        string? message)
    {
        string formattedHResult = FormatHResult(hResult);
        string detail = string.IsNullOrWhiteSpace(message)
            ? $"HRESULT {formattedHResult}"
            : $"{message.Trim()} (HRESULT {formattedHResult})";
        return new WmiClassProbeResult(
            className,
            Available: false,
            ErrorCode: errorCode.ToString(),
            Detail: detail);
    }

    internal static WmiClassProbeResult CreateProbeFailure(string className, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is ManagementException managementException)
        {
            return CreateManagementProbeFailure(
                className,
                managementException.ErrorCode,
                managementException.HResult,
                managementException.Message);
        }

        string formattedHResult = FormatHResult(exception.HResult);
        string errorCode = exception switch
        {
            UnauthorizedAccessException => "AccessDenied",
            COMException when unchecked((uint)exception.HResult) is 0x80070005u or 0x80041003u => "AccessDenied",
            COMException => formattedHResult,
            _ => exception.GetType().Name
        };
        string detail = string.IsNullOrWhiteSpace(exception.Message)
            ? $"HRESULT {formattedHResult}"
            : $"{exception.Message.Trim()} (HRESULT {formattedHResult})";
        return new WmiClassProbeResult(
            className,
            Available: false,
            ErrorCode: errorCode,
            Detail: detail);
    }

    private static WmiClassProbeResult ProbeClassCore(string className, IAppLogger? logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        try
        {
            using ManagementObject? instance = FindFirst(className);
            return instance is not null
                ? new WmiClassProbeResult(className, Available: true, ErrorCode: null, Detail: null)
                : new WmiClassProbeResult(
                    className,
                    Available: false,
                    ErrorCode: "NotFound",
                    Detail: "No WMI instance returned.");
        }
        catch (ManagementException exception)
        {
            WmiClassProbeResult result = CreateManagementProbeFailure(
                className,
                exception.ErrorCode,
                exception.HResult,
                exception.Message);
            logger?.Info(
                $"WMI probe for {AcerProtocol.WmiNamespace}\\{className} unavailable: " +
                $"{result.ErrorCode} ({result.Detail}).");
            return result;
        }
        catch (UnauthorizedAccessException exception)
        {
            WmiClassProbeResult result = CreateProbeFailure(className, exception);
            logger?.Info(
                $"WMI probe for {AcerProtocol.WmiNamespace}\\{className} was denied: " +
                $"{result.ErrorCode} ({result.Detail}).");
            return result;
        }
        catch (COMException exception)
        {
            WmiClassProbeResult result = CreateProbeFailure(className, exception);
            logger?.Info(
                $"WMI probe for {AcerProtocol.WmiNamespace}\\{className} failed: " +
                $"{result.ErrorCode} ({result.Detail}).");
            return result;
        }
        catch (Exception exception)
        {
            WmiClassProbeResult result = CreateProbeFailure(className, exception);
            logger?.LogError($"WMI probe for {AcerProtocol.WmiNamespace}\\{className} failed", exception);
            return result;
        }
    }

    private static string FormatHResult(int hResult) =>
        string.Create(CultureInfo.InvariantCulture, $"0x{unchecked((uint)hResult):X8}");

    private static ManagementObject? FindFirst(string className)
    {
        using ManagementObjectSearcher searcher = new(
            AcerProtocol.WmiNamespace,
            $"SELECT * FROM {className}");
        WmiOperationOptions.Configure(searcher);
        using ManagementObjectCollection collection = searcher.Get();
        return collection.Cast<ManagementObject>().FirstOrDefault();
    }

    private (bool success, ulong output) InvokeGaming(string method, ulong inputValue)
    {
        lock (_sync)
        {
            try
            {
                using ManagementObject? gaming = FindFirst(AcerProtocol.GamingClass);
                if (gaming is null)
                {
                    return (false, 0);
                }

                return InvokeGaming(gaming, method, inputValue);
            }
            catch (Exception exception)
            {
                _logger.LogError($"Acer WMI method {method} failed", exception);
                return (false, 0);
            }
        }
    }

    private static (bool success, ulong output) InvokeGaming(
        ManagementObject gaming,
        string method,
        ulong inputValue)
    {
        using ManagementBaseObject input = gaming.GetMethodParameters(method);
        PropertyData? inputProperty = input.Properties.Cast<PropertyData>()
            .FirstOrDefault(property => !property.Name.StartsWith("__", StringComparison.Ordinal));
        if (inputProperty is null)
        {
            return (false, 0);
        }

        input[inputProperty.Name] = ConvertForCimType(inputValue, inputProperty.Type);
        using ManagementBaseObject? output = gaming.InvokeMethod(
            method,
            input,
            WmiOperationOptions.CreateInvokeMethodOptions());
        PropertyData? outputProperty = output?.Properties.Cast<PropertyData>()
            .FirstOrDefault(property =>
                property.Name != "ReturnValue" &&
                !property.Name.StartsWith("__", StringComparison.Ordinal));
        if (outputProperty?.Value is null)
        {
            return (false, 0);
        }

        ulong result = Convert.ToUInt64(outputProperty.Value, CultureInfo.InvariantCulture);
        return ((result & 0xFF) == 0, result);
    }

    private static int? ReadSensor(
        ManagementObject gaming,
        AcerWmiSensorRequirements requirements,
        AcerWmiSensorRequirements requiredSensor,
        ulong sensorId)
    {
        if (!requirements.HasFlag(requiredSensor))
        {
            return null;
        }

        (bool success, ulong output) = InvokeGaming(
            gaming,
            AcerProtocol.GetSystemInfo,
            0x0001ul | (sensorId << 8));
        return success ? (int?)((output >> 8) & 0xFFFF) : null;
    }

    private ulong InvokeApge(string method, ulong inputValue)
    {
        lock (_sync)
        {
            try
            {
                using ManagementObject? apge = FindFirst(AcerProtocol.ApgeClass);
                if (apge is null)
                {
                    return 0;
                }

                using ManagementBaseObject input = apge.GetMethodParameters(method);
                PropertyData? inputProperty = input.Properties.Cast<PropertyData>().FirstOrDefault();
                if (inputProperty is null)
                {
                    return 0;
                }

                input[inputProperty.Name] = ConvertForCimType(inputValue, inputProperty.Type);
                using ManagementBaseObject? output = apge.InvokeMethod(
                    method,
                    input,
                    WmiOperationOptions.CreateInvokeMethodOptions());
                PropertyData? outputProperty = output?.Properties.Cast<PropertyData>()
                    .FirstOrDefault(property => property.Name != "ReturnValue");
                return outputProperty?.Value is null
                    ? 0
                    : Convert.ToUInt64(outputProperty.Value, CultureInfo.InvariantCulture);
            }
            catch (Exception exception)
            {
                _logger.LogError($"APGe WMI method {method} failed", exception);
                return 0;
            }
        }
    }

    private bool SetFanSpeed(int channel, int speedPercent)
    {
        int normalized = Math.Clamp(speedPercent, 0, 100);
        ulong value = (ulong)((((normalized * 25600) / 100) & 0xFF00) + channel);
        return InvokeGaming(AcerProtocol.SetFanSpeed, value).success;
    }

    private static object ConvertForCimType(ulong value, CimType type) => type switch
    {
        CimType.UInt16 => Convert.ToUInt16(value),
        CimType.UInt32 => Convert.ToUInt32(value),
        CimType.SInt32 => Convert.ToInt32(value),
        CimType.SInt64 => Convert.ToInt64(value),
        _ => value
    };

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);
}

[Flags]
internal enum AcerWmiSensorRequirements
{
    None = 0,
    CpuTemperature = 1 << 0,
    GpuTemperature = 1 << 1,
    CpuFan = 1 << 2,
    GpuFan = 1 << 3,
    All = CpuTemperature | GpuTemperature | CpuFan | GpuFan
}

internal sealed record AcerWmiSensorReadings(
    int? CpuTemperatureC = null,
    int? GpuTemperatureC = null,
    int? CpuFanRpm = null,
    int? GpuFanRpm = null);
