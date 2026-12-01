using LibreHardwareMonitor.Hardware;
using PredatorLite.Core.Abstractions;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class HardwareMonitorReaderTests
{
    [Fact]
    public void ReadCachesPreferredGpuAndPhysicalMemoryAndSkipsUnselectedHardware()
    {
        FakeSensor gpuTemp = new(SensorType.Temperature, "GPU Core", 64f);
        FakeSensor gpuLoad = new(SensorType.Load, "GPU Core", 42f);
        FakeSensor gpuPower = new(SensorType.Power, "GPU Package", 85.5f);
        FakeSensor gpuClock = new(SensorType.Clock, "GPU Core", 2150f);
        FakeSensor vramUsed = new(SensorType.SmallData, "GPU Memory Used", 2048f);
        FakeSensor vramTotal = new(SensorType.SmallData, "GPU Memory Total", 8192f);
        FakeHardware nvidiaSub = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0", "sub"),
            "NVIDIA Sub",
            [gpuPower]);
        FakeHardware nvidiaGpu = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0"),
            "NVIDIA GeForce RTX",
            [gpuTemp, gpuLoad, gpuClock, vramUsed, vramTotal],
            [nvidiaSub]);
        FakeHardware intelGpu = new(
            HardwareType.GpuIntel,
            new Identifier("gpu-intel", "0"),
            "Intel UHD Graphics",
            [new FakeSensor(SensorType.Temperature, "GPU Core", 45f)]);

        FakeSensor memoryUsed = new(SensorType.Data, "Memory Used", 10.5f);
        FakeSensor memoryAvailable = new(SensorType.Data, "Memory Available", 21.5f);
        FakeHardware physicalMemory = new(
            HardwareType.Memory,
            new Identifier("ram"),
            "Generic Memory",
            [memoryUsed, memoryAvailable]);
        FakeHardware virtualMemory = new(
            HardwareType.Memory,
            new Identifier("vram"),
            "Virtual Memory",
            [new FakeSensor(SensorType.Data, "Memory Used", 99f)]);

        FakeHardwareSource source = new([intelGpu, nvidiaGpu, virtualMemory, physicalMemory]);
        RecordingLogger logger = new();
        using HardwareMonitorReader reader = new(logger, source);

        ExtraTelemetry first = reader.Read();
        int nvidiaSensorsAccessAfterFirst = nvidiaGpu.SensorsAccessCount;
        int memorySensorsAccessAfterFirst = physicalMemory.SensorsAccessCount;

        gpuTemp.Value = 68f;
        memoryUsed.Value = 12.0f;
        memoryAvailable.Value = 20.0f;

        ExtraTelemetry second = reader.Read();

        Assert.Equal(1, source.OpenCount);
        Assert.Equal(64d, first.GpuTemperatureC);
        Assert.Equal(42d, first.GpuLoadPercent);
        Assert.Equal(85.5d, first.GpuPowerWatts);
        Assert.Equal(2150d, first.GpuClockMhz);
        Assert.Equal(2d, first.VramUsedGb);
        Assert.Equal(8d, first.VramTotalGb);
        Assert.Equal(10.5d, first.MemoryUsedGb);
        Assert.Equal(32d, first.MemoryTotalGb);

        Assert.Equal(68d, second.GpuTemperatureC);
        Assert.Equal(12d, second.MemoryUsedGb);
        Assert.Equal(32d, second.MemoryTotalGb);

        // Only preferred GPU (+ subhardware) and physical RAM are updated.
        Assert.Equal(2, nvidiaGpu.UpdateCount);
        Assert.Equal(2, nvidiaSub.UpdateCount);
        Assert.Equal(0, intelGpu.UpdateCount);
        Assert.Equal(2, physicalMemory.UpdateCount);
        Assert.Equal(0, virtualMemory.UpdateCount);

        // Memory Used sensor is read once per Read(), not twice.
        Assert.Equal(2, memoryUsed.ValueReadCount);

        // Cached ISensor references avoid re-enumerating hardware.Sensors on subsequent reads.
        Assert.Equal(nvidiaSensorsAccessAfterFirst, nvidiaGpu.SensorsAccessCount);
        Assert.Equal(memorySensorsAccessAfterFirst, physicalMemory.SensorsAccessCount);
        Assert.Equal(0, logger.ErrorCount);
    }

    [Fact]
    public void GpuPriorityPrefersAmdOverIntelAndSkipsEmptyHigherPriorityGpu()
    {
        FakeHardware emptyNvidia = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0"),
            "Empty NVIDIA",
            []);
        FakeHardware amdGpu = new(
            HardwareType.GpuAmd,
            new Identifier("gpu-amd", "0"),
            "AMD Radeon",
            [new FakeSensor(SensorType.Temperature, "GPU Core", 58f)]);
        FakeHardware intelGpu = new(
            HardwareType.GpuIntel,
            new Identifier("gpu-intel", "0"),
            "Intel Graphics",
            [new FakeSensor(SensorType.Temperature, "GPU Core", 44f)]);

        FakeHardwareSource source = new([intelGpu, emptyNvidia, amdGpu]);
        using HardwareMonitorReader reader = new(new RecordingLogger(), source);

        ExtraTelemetry first = reader.Read();
        ExtraTelemetry second = reader.Read();

        Assert.Equal(58d, first.GpuTemperatureC);
        Assert.Equal(58d, second.GpuTemperatureC);
        Assert.Equal(1, emptyNvidia.UpdateCount);
        Assert.Equal(2, amdGpu.UpdateCount);
        Assert.Equal(0, intelGpu.UpdateCount);
    }

    [Fact]
    public void PhysicalMemoryFallbackRejectsVramAndVirtualNamedHardware()
    {
        FakeHardware vram = new(
            HardwareType.Memory,
            new Identifier("vram"),
            "System Memory",
            [new FakeSensor(SensorType.Data, "Memory Used", 50f)]);
        FakeHardware virtualNamed = new(
            HardwareType.Memory,
            new Identifier("memory", "0"),
            "Virtual Memory",
            [new FakeSensor(SensorType.Data, "Memory Used", 60f)]);
        FakeHardware physicalFallback = new(
            HardwareType.Memory,
            new Identifier("memory", "1"),
            "Physical RAM",
            [
                new FakeSensor(SensorType.Data, "Memory Used", 8f),
                new FakeSensor(SensorType.Data, "Memory Available", 8f)
            ]);

        FakeHardwareSource source = new([vram, virtualNamed, physicalFallback]);
        using HardwareMonitorReader reader = new(new RecordingLogger(), source);

        ExtraTelemetry telemetry = reader.Read();

        Assert.Equal(8d, telemetry.MemoryUsedGb);
        Assert.Equal(16d, telemetry.MemoryTotalGb);
        Assert.Equal(0, vram.UpdateCount);
        Assert.Equal(0, virtualNamed.UpdateCount);
        Assert.Equal(1, physicalFallback.UpdateCount);
    }

    [Fact]
    public void DisposeClearsCachedReferencesAndAllowsCleanReopen()
    {
        FakeHardware firstGpu = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0"),
            "GPU 1",
            [new FakeSensor(SensorType.Temperature, "GPU Core", 60f)]);
        FakeHardwareSource source = new([firstGpu]);
        HardwareMonitorReader reader = new(new RecordingLogger(), source);

        ExtraTelemetry beforeDispose = reader.Read();
        Assert.Equal(60d, beforeDispose.GpuTemperatureC);
        Assert.True(firstGpu.HasSensorSubscribers);

        reader.Dispose();

        Assert.Equal(1, source.CloseCount);
        Assert.False(firstGpu.HasSensorSubscribers);

        FakeHardware secondGpu = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0"),
            "GPU 2",
            [new FakeSensor(SensorType.Temperature, "GPU Core", 72f)]);
        source.ReplaceHardware([secondGpu]);

        ExtraTelemetry afterReopen = reader.Read();
        reader.Dispose();

        Assert.Equal(72d, afterReopen.GpuTemperatureC);
        Assert.Equal(2, source.OpenCount);
        Assert.Equal(2, source.CloseCount);
        Assert.Equal(1, firstGpu.UpdateCount);
        Assert.Equal(1, secondGpu.UpdateCount);
    }

    [Fact]
    public void DynamicSensorAddedAndRemovedEventsUpdateCache()
    {
        FakeSensor temp = new(SensorType.Temperature, "GPU Core", 55f);
        FakeSensor latePower = new(SensorType.Power, "GPU Package", 91f);
        FakeHardware gpu = new(
            HardwareType.GpuNvidia,
            new Identifier("gpu-nvidia", "0"),
            "NVIDIA GPU",
            [temp]);

        FakeHardwareSource source = new([gpu]);
        using HardwareMonitorReader reader = new(new RecordingLogger(), source);

        ExtraTelemetry initial = reader.Read();
        Assert.Equal(55d, initial.GpuTemperatureC);
        Assert.Null(initial.GpuPowerWatts);

        gpu.AddSensor(latePower);
        ExtraTelemetry afterAdd = reader.Read();
        Assert.Equal(91d, afterAdd.GpuPowerWatts);

        gpu.RemoveSensor(latePower);
        ExtraTelemetry afterRemove = reader.Read();
        Assert.Null(afterRemove.GpuPowerWatts);
    }

    private sealed class FakeHardwareSource(IList<IHardware> hardware) : IHardwareSource
    {
        private IList<IHardware> _hardware = hardware;

        public int OpenCount { get; private set; }

        public int CloseCount { get; private set; }

        public IList<IHardware> Hardware => _hardware;

        public void Open() => OpenCount++;

        public void Close() => CloseCount++;

        public void ReplaceHardware(IList<IHardware> hardware) => _hardware = hardware;
    }

    private sealed class FakeHardware : IHardware
    {
        private readonly List<ISensor> _sensors;
        private readonly IHardware[] _subHardware;

        public FakeHardware(
            HardwareType hardwareType,
            Identifier identifier,
            string name,
            IEnumerable<ISensor> sensors,
            IHardware[]? subHardware = null)
        {
            HardwareType = hardwareType;
            Identifier = identifier;
            Name = name;
            _sensors = [.. sensors];
            _subHardware = subHardware ?? [];
        }

        public event SensorEventHandler? SensorAdded;

        public event SensorEventHandler? SensorRemoved;

        public int UpdateCount { get; private set; }

        public int SensorsAccessCount { get; private set; }

        public bool HasSensorSubscribers => SensorAdded is not null || SensorRemoved is not null;

        public HardwareType HardwareType { get; }

        public Identifier Identifier { get; }

        public string Name { get; set; }

        public IHardware? Parent => null;

        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public ISensor[] Sensors
        {
            get
            {
                SensorsAccessCount++;
                return [.. _sensors];
            }
        }

        public IHardware[] SubHardware => _subHardware;

        public void Accept(IVisitor visitor) => visitor.VisitHardware(this);

        public string GetReport() => string.Empty;

        public void Traverse(IVisitor visitor)
        {
        }

        public void Update() => UpdateCount++;

        public void AddSensor(ISensor sensor)
        {
            _sensors.Add(sensor);
            SensorAdded?.Invoke(sensor);
        }

        public void RemoveSensor(ISensor sensor)
        {
            _sensors.Remove(sensor);
            SensorRemoved?.Invoke(sensor);
        }
    }

    private sealed class FakeSensor(SensorType sensorType, string name, float? value) : ISensor
    {
        private float? _value = value;

        public int ValueReadCount { get; private set; }

        public IControl? Control => null;

        public IHardware Hardware => null!;

        public Identifier Identifier { get; } = new("sensor", name);

        public int Index => 0;

        public bool IsDefaultHidden => false;

        public float? Max => _value;

        public float? Min => _value;

        public string Name { get; set; } = name;

        public IReadOnlyList<IParameter> Parameters => [];

        public SensorType SensorType { get; } = sensorType;

        public float? Value
        {
            get
            {
                ValueReadCount++;
                return _value;
            }
            set => _value = value;
        }

        public IEnumerable<SensorValue> Values => [];

        public TimeSpan ValuesTimeWindow { get; set; }

        public void Accept(IVisitor visitor) => visitor.VisitSensor(this);

        public void ClearValues()
        {
        }

        public void ResetMax()
        {
        }

        public void ResetMin()
        {
        }

        public void Traverse(IVisitor visitor)
        {
        }
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public string LogDirectory => string.Empty;

        public int ErrorCount { get; private set; }

        public void Info(string message)
        {
        }

        public void LogError(string message, Exception? exception = null) => ErrorCount++;

        public void Dispose()
        {
        }
    }
}
