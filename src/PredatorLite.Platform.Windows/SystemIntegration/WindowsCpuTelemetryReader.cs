using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal sealed class WindowsCpuTelemetryReader
{
    internal const int ProcessorPowerInformationSize = 24;
    internal const int StatusSuccess = 0;
    internal const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    private const int ProcessorInformationLevel = 11;
    private const ushort AllProcessorGroups = 0xFFFF;
    private const int MaxLogicalProcessors = 1024;
    private const uint MaxValidClockMhz = 10_000;

    private readonly object _sync = new();
    private readonly IAppLogger _logger;
    private readonly TryReadSystemTimesDelegate _tryReadSystemTimes;
    private readonly QueryProcessorPowerInformationDelegate _queryProcessorPowerInformation;
    private readonly Func<WindowsCpuTelemetry?> _wmiFallbackReader;

    private ProcessorPowerInformation[] _processorPowerBuffer;
    private SystemTimesSample _previousTimes;
    private bool _hasPreviousTimes;
    private double? _lastLoadPercent;
    private bool _failureLogged;

    public WindowsCpuTelemetryReader(IAppLogger logger)
        : this(
            logger,
            TryReadNativeSystemTimes,
            QueryNativeProcessorPowerInformation,
            ReadFromWmiFallback,
            GetInitialProcessorCount())
    {
    }

    internal WindowsCpuTelemetryReader(
        IAppLogger logger,
        TryReadSystemTimesDelegate tryReadSystemTimes,
        QueryProcessorPowerInformationDelegate queryProcessorPowerInformation,
        Func<WindowsCpuTelemetry?>? wmiFallbackReader = null,
        int? initialProcessorCount = null)
    {
        _logger = logger;
        _tryReadSystemTimes = tryReadSystemTimes;
        _queryProcessorPowerInformation = queryProcessorPowerInformation;
        _wmiFallbackReader = wmiFallbackReader ?? (() => null);

        int count = Math.Clamp(initialProcessorCount ?? GetInitialProcessorCount(), 1, MaxLogicalProcessors);
        _processorPowerBuffer = new ProcessorPowerInformation[count];

        if (_tryReadSystemTimes(out SystemTimesSample initialSample))
        {
            _previousTimes = initialSample;
            _hasPreviousTimes = true;
        }
    }

    public WindowsCpuTelemetry Read()
    {
        lock (_sync)
        {
            try
            {
                bool loadSucceeded = TryReadLoadPercent(out double? loadPercent);
                bool clockSucceeded = TryReadClockMhz(out double? clockMhz);

                if (loadSucceeded && clockSucceeded)
                {
                    MarkRecoveredIfNeeded();
                    return new WindowsCpuTelemetry(loadPercent, clockMhz);
                }

                WindowsCpuTelemetry? fallback = _wmiFallbackReader();
                if (fallback is not null)
                {
                    double? mergedLoad = loadSucceeded ? loadPercent : fallback.LoadPercent;
                    double? mergedClock = clockSucceeded ? clockMhz : fallback.ClockMhz;
                    MarkRecoveredIfNeeded();
                    return new WindowsCpuTelemetry(mergedLoad, mergedClock);
                }

                if (!_failureLogged)
                {
                    _logger.LogError(
                        "Windows CPU telemetry failed (native Win32 query and WMI fallback unavailable).");
                    _failureLogged = true;
                }

                return new WindowsCpuTelemetry(
                    loadSucceeded ? loadPercent : null,
                    clockSucceeded ? clockMhz : null);
            }
            catch (Exception exception)
            {
                if (!_failureLogged)
                {
                    _logger.LogError("Windows CPU telemetry failed", exception);
                    _failureLogged = true;
                }

                return new WindowsCpuTelemetry();
            }
        }
    }

    internal static double? CalculateCpuLoadPercent(
        SystemTimesSample previous,
        SystemTimesSample current)
    {
        if (current.Idle < previous.Idle ||
            current.Kernel < previous.Kernel ||
            current.User < previous.User)
        {
            return null;
        }

        ulong idleDelta = current.Idle - previous.Idle;
        ulong kernelDelta = current.Kernel - previous.Kernel;
        ulong userDelta = current.User - previous.User;
        ulong totalDelta = kernelDelta + userDelta;
        if (totalDelta == 0)
        {
            return null;
        }

        // Win32 GetSystemTimes kernel time already includes idle time.
        ulong busyDelta = totalDelta >= idleDelta ? totalDelta - idleDelta : 0;
        double percent = (double)busyDelta * 100d / totalDelta;
        return double.IsFinite(percent)
            ? Math.Clamp(percent, 0d, 100d)
            : null;
    }

    internal static double? ComputeAverageClockMhz(
        ReadOnlySpan<ProcessorPowerInformation> processors)
    {
        ulong sum = 0;
        int count = 0;
        for (int i = 0; i < processors.Length; i++)
        {
            uint mhz = processors[i].CurrentMhz;
            if (mhz is > 0 and <= MaxValidClockMhz)
            {
                sum += mhz;
                count++;
            }
        }

        return count > 0 ? (double)sum / count : null;
    }

    private bool TryReadLoadPercent(out double? loadPercent)
    {
        if (!_tryReadSystemTimes(out SystemTimesSample current))
        {
            loadPercent = null;
            return false;
        }

        if (!_hasPreviousTimes)
        {
            _previousTimes = current;
            _hasPreviousTimes = true;
            loadPercent = null;
            return true;
        }

        double? calculated = CalculateCpuLoadPercent(_previousTimes, current);
        if (calculated.HasValue)
        {
            _previousTimes = current;
            _lastLoadPercent = calculated;
            loadPercent = calculated;
            return true;
        }

        if (current == _previousTimes)
        {
            loadPercent = _lastLoadPercent;
            return true;
        }

        _previousTimes = current;
        loadPercent = null;
        return true;
    }

    private bool TryReadClockMhz(out double? clockMhz)
    {
        while (true)
        {
            uint bufferByteLength = checked((uint)(_processorPowerBuffer.Length * ProcessorPowerInformationSize));
            int status = _queryProcessorPowerInformation(_processorPowerBuffer, bufferByteLength);
            if (status == StatusSuccess)
            {
                clockMhz = ComputeAverageClockMhz(_processorPowerBuffer);
                return true;
            }

            if (status == StatusBufferTooSmall && _processorPowerBuffer.Length < MaxLogicalProcessors)
            {
                int nextLength = Math.Min(_processorPowerBuffer.Length * 2, MaxLogicalProcessors);
                _processorPowerBuffer = new ProcessorPowerInformation[nextLength];
                continue;
            }

            clockMhz = null;
            return false;
        }
    }

    private void MarkRecoveredIfNeeded()
    {
        if (_failureLogged)
        {
            _logger.Info("Windows CPU performance-counter telemetry recovered.");
            _failureLogged = false;
        }
    }

    private static int GetInitialProcessorCount()
    {
        uint activeCount = GetActiveProcessorCount(AllProcessorGroups);
        if (activeCount > 0 && activeCount <= MaxLogicalProcessors)
        {
            return (int)activeCount;
        }

        return Math.Clamp(Environment.ProcessorCount, 1, MaxLogicalProcessors);
    }

    private static bool TryReadNativeSystemTimes(out SystemTimesSample sample)
    {
        if (!GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
        {
            sample = default;
            return false;
        }

        sample = new SystemTimesSample(idle.ToUInt64(), kernel.ToUInt64(), user.ToUInt64());
        return true;
    }

    private static int QueryNativeProcessorPowerInformation(
        ProcessorPowerInformation[] buffer,
        uint bufferByteLength) =>
        CallNtPowerInformation(
            ProcessorInformationLevel,
            IntPtr.Zero,
            0,
            buffer,
            bufferByteLength);

    private static WindowsCpuTelemetry? ReadFromWmiFallback()
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                "SELECT PercentProcessorTime, ProcessorFrequency " +
                "FROM Win32_PerfFormattedData_Counters_ProcessorInformation " +
                "WHERE Name = '_Total'");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    return new WindowsCpuTelemetry(
                        LoadPercent: ReadRange(item["PercentProcessorTime"], 0, 100),
                        ClockMhz: ReadRange(item["ProcessorFrequency"], 0, MaxValidClockMhz));
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadRange(object? value, double minimum, double maximum)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(number) && number >= minimum && number <= maximum
                ? number
                : null;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    internal delegate bool TryReadSystemTimesDelegate(out SystemTimesSample sample);

    internal delegate int QueryProcessorPowerInformationDelegate(
        ProcessorPowerInformation[] buffer,
        uint bufferByteLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FileTime idleTime,
        out FileTime kernelTime,
        out FileTime userTime);

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        [Out] ProcessorPowerInformation[] outputBuffer,
        uint outputBufferLength);
}

internal readonly record struct SystemTimesSample(ulong Idle, ulong Kernel, ulong User);

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessorPowerInformation
{
    public uint Number;
    public uint MaxMhz;
    public uint CurrentMhz;
    public uint MhzLimit;
    public uint MaxIdleState;
    public uint CurrentIdleState;
}

internal sealed record WindowsCpuTelemetry(
    double? LoadPercent = null,
    double? ClockMhz = null);
