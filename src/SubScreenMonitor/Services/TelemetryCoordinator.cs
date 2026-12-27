using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

public sealed class TelemetryCoordinator : IDisposable
{
    private readonly SystemMetricsCollector _systemCollector;
    private readonly ForegroundGameDetector _gameDetector;
    private readonly object _providerLock = new();

    private IGpuCollector _gpuCollector;
    private ICpuSensorProvider _cpuSensorProvider;
    private IFpsProvider _fpsProvider;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _intervalMs = 1000;
    private bool _paused;
    private int? _selectedGpuIndex;
    private string _cpuSensorMode;
    private bool _enableEtwFps;
    private CpuSensorReading _lastCpuSensorReading = new(null, null, null, "disabled");
    private DateTime _lastSlowSampleUtc = DateTime.MinValue;
    private int _primaryRefreshRateHz = DisplayService.GetPrimaryRefreshRate();
    private DateTime _lastDisplayRateRefreshUtc = DateTime.UtcNow;
    private DateTime _lastErrorLogUtc = DateTime.MinValue;

    public event Action<TelemetrySnapshot>? SnapshotReady;

    public string CpuSensorStatus => _lastCpuSensorReading.Status;
    public string FpsStatus
    {
        get
        {
            lock (_providerLock)
            {
                return _fpsProvider.Status;
            }
        }
    }

    public TelemetryCoordinator(AppConfig initialConfig)
    {
        _selectedGpuIndex = initialConfig.SelectedGpuIndex;
        _cpuSensorMode = initialConfig.CpuSensorMode;
        _enableEtwFps = initialConfig.EnableEtwFps;

        _systemCollector = new SystemMetricsCollector();
        _gameDetector = new ForegroundGameDetector();
        _gpuCollector = GpuCollectorFactory.Create(_selectedGpuIndex);
        _cpuSensorProvider = CpuSensorProviderFactory.Create(_cpuSensorMode);
        _fpsProvider = _enableEtwFps ? new EtwFpsProvider() : new DisabledFpsProvider();
    }

    public void ApplySettings(AppConfig config)
    {
        _intervalMs = config.RefreshIntervalMs is 500 or 1000 or 2000 ? config.RefreshIntervalMs : 1000;
        _paused = config.Paused;

        lock (_providerLock)
        {
            if (config.SelectedGpuIndex != _selectedGpuIndex)
            {
                _selectedGpuIndex = config.SelectedGpuIndex;
                var old = _gpuCollector;
                _gpuCollector = GpuCollectorFactory.Create(_selectedGpuIndex);
                old.Dispose();
            }

            if (!string.Equals(config.CpuSensorMode, _cpuSensorMode, StringComparison.OrdinalIgnoreCase))
            {
                _cpuSensorMode = config.CpuSensorMode;
                var old = _cpuSensorProvider;
                _cpuSensorProvider = CpuSensorProviderFactory.Create(_cpuSensorMode);
                _lastCpuSensorReading = _cpuSensorProvider.Read();
                _lastSlowSampleUtc = DateTime.UtcNow;
                old.Dispose();
            }

            if (config.EnableEtwFps != _enableEtwFps)
            {
                _enableEtwFps = config.EnableEtwFps;
                var old = _fpsProvider;
                _fpsProvider = _enableEtwFps ? new EtwFpsProvider() : new DisabledFpsProvider();
                old.Dispose();
            }
        }
    }

    public void Start()
    {
        if (_loopTask is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public TelemetrySnapshot SampleOnce(bool forceSlow = false)
    {
        var now = DateTime.UtcNow;
        var includeSlow = forceSlow || (now - _lastSlowSampleUtc).TotalSeconds >= 2.0;
        if (includeSlow)
        {
            _lastSlowSampleUtc = now;
        }

        if ((now - _lastDisplayRateRefreshUtc).TotalSeconds >= 15.0)
        {
            _lastDisplayRateRefreshUtc = now;
            _primaryRefreshRateHz = DisplayService.GetPrimaryRefreshRate();
        }

        var foreground = _gameDetector.Detect();
        var cpu = _systemCollector.CollectCpu();

        GpuTelemetry gpu;
        FpsTelemetry fps;
        lock (_providerLock)
        {
            if (includeSlow)
            {
                _lastCpuSensorReading = _cpuSensorProvider.Read();
            }

            gpu = _gpuCollector.Collect(includeSlow);
            fps = _fpsProvider.Sample(foreground);
        }

        cpu.TempC = _lastCpuSensorReading.TempC;
        cpu.PowerWatts = _lastCpuSensorReading.PowerWatts;
        cpu.SensorStatus = _lastCpuSensorReading.Status;

        // 开启 LHM / HWiNFO 且成功读取到硬件真实核心时钟时，优先覆盖 PDH 计算值
        if (_lastCpuSensorReading.ClockMhz is > 100)
        {
            cpu.ClockMhz = _lastCpuSensorReading.ClockMhz.Value;
            if (cpu.ClockMhz > cpu.MaxClockMhz)
            {
                cpu.MaxClockMhz = cpu.ClockMhz;
            }
        }

        // 多信号融合判定：主屏候选 + (D3D 独占全屏 || 前台 ETW 出帧 || 全屏活跃 3D 引擎)
        var etwActive = fps.Status == "active" && fps.IsTracking;
        if (foreground.IsPrimaryGameCandidate &&
            foreground.IsPrimaryFullscreen &&
            !foreground.IsD3dExclusiveFullscreen &&
            !etwActive)
        {
            foreground.HasActive3dEngine = _gameDetector.CheckProcess3dEngineActive(foreground.ProcessId);
        }

        foreground.IsGameActive = foreground.IsPrimaryGameCandidate &&
                                  (foreground.IsD3dExclusiveFullscreen ||
                                   etwActive ||
                                   (foreground.IsPrimaryFullscreen && foreground.HasActive3dEngine));

        return new TelemetrySnapshot
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Cpu = cpu,
            Gpu = gpu,
            Memory = _systemCollector.CollectMemory(includeSlow),
            Disks = _systemCollector.CollectDisks(),
            Network = _systemCollector.CollectNetwork(),
            Foreground = foreground,
            Fps = fps,
            IsElevated = ElevationHelper.IsAdministrator(),
            UptimeSeconds = Environment.TickCount64 / 1000,
            PrimaryRefreshRateHz = _primaryRefreshRateHz
        };
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        await Task.Delay(150, ct).ConfigureAwait(false);
        EmitSafe(forceSlow: true);

        while (!ct.IsCancellationRequested)
        {
            var delay = _paused ? 500 : _intervalMs;
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (_paused) continue;
            EmitSafe(forceSlow: false);
        }
    }

    private void EmitSafe(bool forceSlow)
    {
        try
        {
            var snapshot = SampleOnce(forceSlow);
            SnapshotReady?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastErrorLogUtc).TotalSeconds >= 60)
            {
                _lastErrorLogUtc = now;
                Program.LogCrash("TelemetryLoop", ex);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _loopTask?.Wait(500);
        }
        catch
        {
            // 忽略退出竞态
        }

        _cts?.Dispose();
        _systemCollector.Dispose();
        _gameDetector.Dispose();

        lock (_providerLock)
        {
            _gpuCollector.Dispose();
            _cpuSensorProvider.Dispose();
            _fpsProvider.Dispose();
        }
    }
}
