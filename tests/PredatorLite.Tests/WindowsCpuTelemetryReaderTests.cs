using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PredatorLite.Core.Abstractions;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class WindowsCpuTelemetryReaderTests
{
    [Fact]
    public void ProcessorPowerInformationSizeMatchesWin32Abi()
    {
        Assert.Equal(
            WindowsCpuTelemetryReader.ProcessorPowerInformationSize,
            Marshal.SizeOf<ProcessorPowerInformation>());
        Assert.Equal(
            WindowsCpuTelemetryReader.ProcessorPowerInformationSize,
            Unsafe.SizeOf<ProcessorPowerInformation>());
    }

    [Theory]
    [InlineData(100ul, 100ul, 0ul, 200ul, 200ul, 0ul, 0d)]
    [InlineData(100ul, 100ul, 0ul, 125ul, 150ul, 50ul, 75d)]
    [InlineData(100ul, 100ul, 0ul, 100ul, 100ul, 100ul, 100d)]
    [InlineData(0ul, 0ul, 0ul, 50ul, 100ul, 0ul, 50d)]
    public void CalculateCpuLoadPercentComputesExpectedDelta(
        ulong prevIdle,
        ulong prevKernel,
        ulong prevUser,
        ulong currIdle,
        ulong currKernel,
        ulong currUser,
        double expectedPercent)
    {
        double? load = WindowsCpuTelemetryReader.CalculateCpuLoadPercent(
            new SystemTimesSample(prevIdle, prevKernel, prevUser),
            new SystemTimesSample(currIdle, currKernel, currUser));

        Assert.NotNull(load);
        Assert.Equal(expectedPercent, load.Value, precision: 6);
    }

    [Fact]
    public void CalculateCpuLoadPercentReturnsNullForZeroDeltaOrCounterRegression()
    {
        SystemTimesSample sample = new(1000, 2000, 500);
        Assert.Null(WindowsCpuTelemetryReader.CalculateCpuLoadPercent(sample, sample));
        Assert.Null(WindowsCpuTelemetryReader.CalculateCpuLoadPercent(
            sample,
            new SystemTimesSample(999, 2100, 600)));
        Assert.Null(WindowsCpuTelemetryReader.CalculateCpuLoadPercent(
            sample,
            new SystemTimesSample(1000, 1999, 600)));
        Assert.Null(WindowsCpuTelemetryReader.CalculateCpuLoadPercent(
            sample,
            new SystemTimesSample(1000, 2100, 499)));
    }

    [Fact]
    public void ComputeAverageClockMhzAveragesValidPositiveFrequencies()
    {
        ProcessorPowerInformation[] processors =
        [
            new() { Number = 0, CurrentMhz = 2400 },
            new() { Number = 1, CurrentMhz = 3600 },
            new() { Number = 2, CurrentMhz = 0 },
            new() { Number = 3, CurrentMhz = 15000 }
        ];

        double? clock = WindowsCpuTelemetryReader.ComputeAverageClockMhz(processors);

        Assert.Equal(3000d, clock);
        Assert.Null(WindowsCpuTelemetryReader.ComputeAverageClockMhz(
        [
            new() { CurrentMhz = 0 },
            new() { CurrentMhz = 10001 }
        ]));
    }

    [Fact]
    public void ReadComputesDeltaReusesLastLoadOnSameTickAndGrowsBufferOnOverflow()
    {
        Queue<SystemTimesSample> samples = new(
        [
            new SystemTimesSample(100, 100, 0),   // Constructor baseline
            new SystemTimesSample(150, 200, 100), // Delta: total=200, idle=50 => 75%
            new SystemTimesSample(150, 200, 100)  // Same OS tick => reuse 75%
        ]);
        int requiredProcessorCount = 4;
        int wmiCalls = 0;
        RecordingLogger logger = new();

        WindowsCpuTelemetryReader reader = new(
            logger,
            tryReadSystemTimes: (out SystemTimesSample sample) =>
            {
                sample = samples.Dequeue();
                return true;
            },
            queryProcessorPowerInformation: (buffer, _) =>
            {
                if (buffer.Length < requiredProcessorCount)
                {
                    return WindowsCpuTelemetryReader.StatusBufferTooSmall;
                }

                for (int i = 0; i < requiredProcessorCount; i++)
                {
                    buffer[i] = new ProcessorPowerInformation
                    {
                        Number = (uint)i,
                        CurrentMhz = (uint)(2000 + (i * 200))
                    };
                }

                return WindowsCpuTelemetryReader.StatusSuccess;
            },
            wmiFallbackReader: () =>
            {
                wmiCalls++;
                return new WindowsCpuTelemetry(99, 9999);
            },
            initialProcessorCount: 1);

        WindowsCpuTelemetry first = reader.Read();
        WindowsCpuTelemetry sameTick = reader.Read();

        Assert.Equal(75d, first.LoadPercent);
        Assert.Equal(2300d, first.ClockMhz);
        Assert.Equal(75d, sameTick.LoadPercent);
        Assert.Equal(2300d, sameTick.ClockMhz);
        Assert.Equal(0, wmiCalls);
        Assert.Equal(0, logger.ErrorCount);
    }

    [Fact]
    public void ReadFallsBackToWmiOnlyWhenNativeFailsAndLogsFailureAndRecoveryOnce()
    {
        bool nativeOk = false;
        WindowsCpuTelemetry? wmiResult = null;
        int wmiCalls = 0;
        ulong tick = 0;
        RecordingLogger logger = new();

        WindowsCpuTelemetryReader reader = new(
            logger,
            tryReadSystemTimes: (out SystemTimesSample sample) =>
            {
                if (!nativeOk)
                {
                    sample = default;
                    return false;
                }

                tick += 100;
                sample = new SystemTimesSample(tick / 2, tick, tick);
                return true;
            },
            queryProcessorPowerInformation: (buffer, _) =>
            {
                if (!nativeOk)
                {
                    return -1;
                }

                buffer[0] = new ProcessorPowerInformation { CurrentMhz = 2500 };
                return WindowsCpuTelemetryReader.StatusSuccess;
            },
            wmiFallbackReader: () =>
            {
                wmiCalls++;
                return wmiResult;
            },
            initialProcessorCount: 1);

        WindowsCpuTelemetry firstFailure = reader.Read();
        WindowsCpuTelemetry secondFailure = reader.Read();
        Assert.Null(firstFailure.LoadPercent);
        Assert.Null(firstFailure.ClockMhz);
        Assert.Null(secondFailure.LoadPercent);
        Assert.Equal(1, logger.ErrorCount);
        Assert.Equal(2, wmiCalls);

        wmiResult = new WindowsCpuTelemetry(42, 3100);
        WindowsCpuTelemetry viaWmi = reader.Read();
        Assert.Equal(42d, viaWmi.LoadPercent);
        Assert.Equal(3100d, viaWmi.ClockMhz);
        Assert.Equal(1, logger.InfoCount);

        nativeOk = true;
        _ = reader.Read(); // establishes baseline after earlier constructor failure
        WindowsCpuTelemetry nativeRecovered = reader.Read();
        Assert.Equal(75d, nativeRecovered.LoadPercent);
        Assert.Equal(2500d, nativeRecovered.ClockMhz);
        Assert.Equal(3, wmiCalls);
    }

    [Fact]
    public void LiveNativeReadReturnsValidClockAndLoadWithinRange()
    {
        RecordingLogger logger = new();
        WindowsCpuTelemetryReader reader = new(logger);

        Thread.Sleep(35);
        WindowsCpuTelemetry telemetry = reader.Read();

        Assert.NotNull(telemetry.LoadPercent);
        Assert.InRange(telemetry.LoadPercent.Value, 0d, 100d);
        Assert.NotNull(telemetry.ClockMhz);
        Assert.InRange(telemetry.ClockMhz.Value, 1d, 10_000d);
        Assert.Equal(0, logger.ErrorCount);
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public string LogDirectory => string.Empty;

        public int InfoCount { get; private set; }

        public int ErrorCount { get; private set; }

        public void Info(string message) => InfoCount++;

        public void LogError(string message, Exception? exception = null) => ErrorCount++;

        public void Dispose()
        {
        }
    }
}
