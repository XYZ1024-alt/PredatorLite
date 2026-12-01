using LibreHardwareMonitor.Hardware;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal interface IHardwareMonitorReader : IDisposable
{
    ExtraTelemetry Read();
}

internal interface IHardwareSource
{
    IList<IHardware> Hardware { get; }

    void Open();

    void Close();
}

internal sealed class HardwareMonitorReader : IHardwareMonitorReader
{
    private static readonly HardwareType[] PreferredGpuTypes =
    [
        HardwareType.GpuNvidia,
        HardwareType.GpuAmd,
        HardwareType.GpuIntel
    ];

    private readonly object _sync = new();
    private readonly IAppLogger _logger;
    private readonly IHardwareSource _hardwareSource;

    private IHardware? _preferredGpu;
    private IHardware? _physicalMemory;
    private ISensor? _gpuTemperatureSensor;
    private ISensor? _gpuLoadSensor;
    private ISensor? _gpuPowerSensor;
    private ISensor? _gpuClockSensor;
    private ISensor? _gpuMemoryUsedSensor;
    private ISensor? _gpuMemoryTotalSensor;
    private ISensor? _memoryUsedSensor;
    private ISensor? _memoryAvailableSensor;
    private bool _opened;
    private bool _cacheInitialized;
    private bool _failureLogged;

    public HardwareMonitorReader(IAppLogger logger)
        : this(logger, new ComputerHardwareSource())
    {
    }

    internal HardwareMonitorReader(IAppLogger logger, IHardwareSource hardwareSource)
    {
        _logger = logger;
        _hardwareSource = hardwareSource;
    }

    public ExtraTelemetry Read()
    {
        lock (_sync)
        {
            try
            {
                if (!_opened)
                {
                    _hardwareSource.Open();
                    _opened = true;
                }

                if (!_cacheInitialized)
                {
                    InitializeHardwareCache();
                    _cacheInitialized = true;
                }
                else
                {
                    UpdateHardware(_preferredGpu);
                    UpdateHardware(_physicalMemory);
                }

                double? memoryUsedGb = ConvertMemoryToGb(_memoryUsedSensor?.Value);
                double? memoryAvailableGb = ConvertMemoryToGb(_memoryAvailableSensor?.Value);
                double? memoryTotalGb = memoryUsedGb.HasValue && memoryAvailableGb.HasValue
                    ? memoryUsedGb.Value + memoryAvailableGb.Value
                    : null;

                ExtraTelemetry telemetry = new(
                    GpuTemperatureC: _gpuTemperatureSensor?.Value,
                    GpuLoadPercent: _gpuLoadSensor?.Value,
                    GpuPowerWatts: _gpuPowerSensor?.Value,
                    GpuClockMhz: _gpuClockSensor?.Value,
                    MemoryUsedGb: memoryUsedGb,
                    MemoryTotalGb: memoryTotalGb,
                    VramUsedGb: ConvertMemoryToGb(_gpuMemoryUsedSensor?.Value),
                    VramTotalGb: ConvertMemoryToGb(_gpuMemoryTotalSensor?.Value));

                if (_failureLogged)
                {
                    _logger.Info("LibreHardwareMonitor GPU and memory telemetry recovered.");
                    _failureLogged = false;
                }

                return telemetry;
            }
            catch (Exception exception)
            {
                if (!_failureLogged)
                {
                    _logger.LogError("LibreHardwareMonitor GPU or memory enumeration failed", exception);
                    _failureLogged = true;
                }

                return new ExtraTelemetry();
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            ClearHardwareCache();
            if (_opened)
            {
                _hardwareSource.Close();
                _opened = false;
            }
        }
    }

    private void InitializeHardwareCache()
    {
        ClearHardwareCache();

        IList<IHardware> hardwareList = _hardwareSource.Hardware;
        _preferredGpu = ResolveAndUpdatePreferredGpu(hardwareList);
        _physicalMemory = ResolvePhysicalMemory(hardwareList);
        UpdateHardware(_physicalMemory);

        if (_preferredGpu is not null)
        {
            SubscribeSensors(_preferredGpu, OnGpuSensorAdded, OnGpuSensorRemoved);
            CacheGpuSensors(_preferredGpu);
        }

        if (_physicalMemory is not null)
        {
            SubscribeSensors(_physicalMemory, OnMemorySensorAdded, OnMemorySensorRemoved);
            CacheMemorySensors(_physicalMemory);
        }
    }

    private void ClearHardwareCache()
    {
        if (_preferredGpu is not null)
        {
            UnsubscribeSensors(_preferredGpu, OnGpuSensorAdded, OnGpuSensorRemoved);
        }

        if (_physicalMemory is not null)
        {
            UnsubscribeSensors(_physicalMemory, OnMemorySensorAdded, OnMemorySensorRemoved);
        }

        _preferredGpu = null;
        _physicalMemory = null;
        _gpuTemperatureSensor = null;
        _gpuLoadSensor = null;
        _gpuPowerSensor = null;
        _gpuClockSensor = null;
        _gpuMemoryUsedSensor = null;
        _gpuMemoryTotalSensor = null;
        _memoryUsedSensor = null;
        _memoryAvailableSensor = null;
        _cacheInitialized = false;
    }

    private static IHardware? ResolveAndUpdatePreferredGpu(IList<IHardware> hardwareList)
    {
        for (int typeIndex = 0; typeIndex < PreferredGpuTypes.Length; typeIndex++)
        {
            HardwareType preferredType = PreferredGpuTypes[typeIndex];
            for (int i = 0; i < hardwareList.Count; i++)
            {
                IHardware candidate = hardwareList[i];
                if (candidate.HardwareType != preferredType)
                {
                    continue;
                }

                UpdateHardware(candidate);
                if (HasAnySensor(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IHardware? ResolvePhysicalMemory(IList<IHardware> hardwareList)
    {
        IHardware? fallback = null;
        for (int i = 0; i < hardwareList.Count; i++)
        {
            IHardware hardware = hardwareList[i];
            if (hardware.HardwareType != HardwareType.Memory)
            {
                continue;
            }

            string identifier = hardware.Identifier.ToString();
            if (string.Equals(identifier, "/ram", StringComparison.OrdinalIgnoreCase))
            {
                return hardware;
            }

            if (fallback is null &&
                !string.Equals(identifier, "/vram", StringComparison.OrdinalIgnoreCase) &&
                !hardware.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
            {
                fallback = hardware;
            }
        }

        return fallback;
    }

    private static void UpdateHardware(IHardware? hardware)
    {
        if (hardware is null)
        {
            return;
        }

        hardware.Update();
        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            UpdateHardware(subHardware[i]);
        }
    }

    private static bool HasAnySensor(IHardware hardware)
    {
        if (hardware.Sensors.Length > 0)
        {
            return true;
        }

        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            if (HasAnySensor(subHardware[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static void SubscribeSensors(
        IHardware hardware,
        SensorEventHandler addedHandler,
        SensorEventHandler removedHandler)
    {
        hardware.SensorAdded += addedHandler;
        hardware.SensorRemoved += removedHandler;
        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            SubscribeSensors(subHardware[i], addedHandler, removedHandler);
        }
    }

    private static void UnsubscribeSensors(
        IHardware hardware,
        SensorEventHandler addedHandler,
        SensorEventHandler removedHandler)
    {
        hardware.SensorAdded -= addedHandler;
        hardware.SensorRemoved -= removedHandler;
        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            UnsubscribeSensors(subHardware[i], addedHandler, removedHandler);
        }
    }

    private void CacheGpuSensors(IHardware hardware)
    {
        ISensor[] sensors = hardware.Sensors;
        for (int i = 0; i < sensors.Length; i++)
        {
            TryRegisterGpuSensor(sensors[i]);
        }

        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            CacheGpuSensors(subHardware[i]);
        }
    }

    private void CacheMemorySensors(IHardware hardware)
    {
        ISensor[] sensors = hardware.Sensors;
        for (int i = 0; i < sensors.Length; i++)
        {
            TryRegisterMemorySensor(sensors[i]);
        }

        IHardware[] subHardware = hardware.SubHardware;
        for (int i = 0; i < subHardware.Length; i++)
        {
            CacheMemorySensors(subHardware[i]);
        }
    }

    private void OnGpuSensorAdded(ISensor sensor)
    {
        lock (_sync)
        {
            TryRegisterGpuSensor(sensor);
        }
    }

    private void OnGpuSensorRemoved(ISensor sensor)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_gpuTemperatureSensor, sensor))
            {
                _gpuTemperatureSensor = null;
            }
            else if (ReferenceEquals(_gpuLoadSensor, sensor))
            {
                _gpuLoadSensor = null;
            }
            else if (ReferenceEquals(_gpuPowerSensor, sensor))
            {
                _gpuPowerSensor = null;
            }
            else if (ReferenceEquals(_gpuClockSensor, sensor))
            {
                _gpuClockSensor = null;
            }
            else if (ReferenceEquals(_gpuMemoryUsedSensor, sensor))
            {
                _gpuMemoryUsedSensor = null;
            }
            else if (ReferenceEquals(_gpuMemoryTotalSensor, sensor))
            {
                _gpuMemoryTotalSensor = null;
            }
        }
    }

    private void OnMemorySensorAdded(ISensor sensor)
    {
        lock (_sync)
        {
            TryRegisterMemorySensor(sensor);
        }
    }

    private void OnMemorySensorRemoved(ISensor sensor)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_memoryUsedSensor, sensor))
            {
                _memoryUsedSensor = null;
            }
            else if (ReferenceEquals(_memoryAvailableSensor, sensor))
            {
                _memoryAvailableSensor = null;
            }
        }
    }

    private void TryRegisterGpuSensor(ISensor sensor)
    {
        switch (sensor.SensorType)
        {
            case SensorType.Temperature
                when _gpuTemperatureSensor is null &&
                     string.Equals(sensor.Name, "GPU Core", StringComparison.OrdinalIgnoreCase):
                _gpuTemperatureSensor = sensor;
                break;
            case SensorType.Load
                when _gpuLoadSensor is null &&
                     string.Equals(sensor.Name, "GPU Core", StringComparison.OrdinalIgnoreCase):
                _gpuLoadSensor = sensor;
                break;
            case SensorType.Power
                when _gpuPowerSensor is null &&
                     string.Equals(sensor.Name, "GPU Package", StringComparison.OrdinalIgnoreCase):
                _gpuPowerSensor = sensor;
                break;
            case SensorType.Clock
                when _gpuClockSensor is null &&
                     string.Equals(sensor.Name, "GPU Core", StringComparison.OrdinalIgnoreCase):
                _gpuClockSensor = sensor;
                break;
            case SensorType.SmallData
                when _gpuMemoryUsedSensor is null &&
                     string.Equals(sensor.Name, "GPU Memory Used", StringComparison.OrdinalIgnoreCase):
                _gpuMemoryUsedSensor = sensor;
                break;
            case SensorType.SmallData
                when _gpuMemoryTotalSensor is null &&
                     string.Equals(sensor.Name, "GPU Memory Total", StringComparison.OrdinalIgnoreCase):
                _gpuMemoryTotalSensor = sensor;
                break;
        }
    }

    private void TryRegisterMemorySensor(ISensor sensor)
    {
        if (sensor.SensorType != SensorType.Data)
        {
            return;
        }

        if (_memoryUsedSensor is null &&
            string.Equals(sensor.Name, "Memory Used", StringComparison.OrdinalIgnoreCase))
        {
            _memoryUsedSensor = sensor;
        }
        else if (_memoryAvailableSensor is null &&
                 string.Equals(sensor.Name, "Memory Available", StringComparison.OrdinalIgnoreCase))
        {
            _memoryAvailableSensor = sensor;
        }
    }

    private static double? ConvertMemoryToGb(double? value)
    {
        if (!value.HasValue || !double.IsFinite(value.Value) || value.Value < 0)
        {
            return null;
        }

        return value.Value > 256 ? value.Value / 1024d : value.Value;
    }

    private sealed class ComputerHardwareSource : IHardwareSource
    {
        private readonly Computer _computer = new()
        {
            IsCpuEnabled = false,
            IsGpuEnabled = true,
            IsMemoryEnabled = true
        };

        public IList<IHardware> Hardware => _computer.Hardware;

        public void Open() => _computer.Open();

        public void Close() => _computer.Close();
    }
}

internal sealed record ExtraTelemetry(
    double? GpuTemperatureC = null,
    double? GpuLoadPercent = null,
    double? GpuPowerWatts = null,
    double? GpuClockMhz = null,
    double? MemoryUsedGb = null,
    double? MemoryTotalGb = null,
    double? VramUsedGb = null,
    double? VramTotalGb = null);
