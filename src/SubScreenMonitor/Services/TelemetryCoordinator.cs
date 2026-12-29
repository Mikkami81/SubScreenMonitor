using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

/// <summary>
/// 后台遥测调度器：
/// - 构造函数零阻塞（不碰 PDH / NVML / PawnIO / ETW），彻底杜绝开机自启卡死 UI 线程；
/// - 所有硬件提供器的初始化、热切换与释放均在后台线程完成；
/// - 状态属性采用 volatile 无锁读取，UI 线程读取状态或修改配置零等待。
/// </summary>
public sealed class TelemetryCoordinator : IDisposable
{
    private readonly object _configLock = new();
    private readonly object _collectorLock = new();
    private readonly bool _forceDisableEtw;

    private SystemMetricsCollector? _systemCollector;
    private ForegroundGameDetector? _gameDetector;
    private IGpuCollector? _gpuCollector;
    private ICpuSensorProvider? _cpuSensorProvider;
    private IFpsProvider? _fpsProvider;

    private AppConfig _desiredConfig;
    private volatile bool _settingsDirty;
    private bool _initialized;

    private int _activeIntervalMs = 1000;
    private bool _activePaused;
    private int? _activeGpuIndex;
    private string _activeCpuSensorMode = "none";
    private bool _activeEnableEtwFps = true;

    private volatile string _cpuSensorStatus = "initializing";
    private volatile string _fpsStatus = "initializing";
    private CpuSensorReading _lastCpuSensorReading = new(null, null, null, "disabled");
    private DateTime _lastSlowSampleUtc = DateTime.MinValue;
    private int _primaryRefreshRateHz = 60;
    private DateTime _lastDisplayRateRefreshUtc = DateTime.MinValue;
    private DateTime _lastErrorLogUtc = DateTime.MinValue;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<TelemetrySnapshot>? SnapshotReady;

    public string CpuSensorStatus => _cpuSensorStatus;
    public string FpsStatus => _fpsStatus;

    public TelemetryCoordinator(AppConfig initialConfig, bool forceDisableEtw = false)
    {
        _forceDisableEtw = forceDisableEtw;
        _desiredConfig = initialConfig.Clone();
        _activeIntervalMs = _desiredConfig.RefreshIntervalMs is 500 or 1000 or 2000 ? _desiredConfig.RefreshIntervalMs : 1000;
        _activePaused = _desiredConfig.Paused;
        _activeGpuIndex = _desiredConfig.SelectedGpuIndex;
        _activeCpuSensorMode = _desiredConfig.CpuSensorMode;
        _activeEnableEtwFps = !_forceDisableEtw && _desiredConfig.EnableEtwFps;
    }

    /// <summary>无阻塞更新目标配置：仅记录意图，由后台循环线程异步完成驱动/提供器热切换。</summary>
    public void ApplySettings(AppConfig config)
    {
        lock (_configLock)
        {
            _desiredConfig = config.Clone();
            _settingsDirty = true;
        }
    }

    public void Start()
    {
        if (_loopTask is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    private void EnsureInitialized()
    {
        lock (_collectorLock)
        {
            if (_initialized) return;

            AppConfig cfg;
            lock (_configLock)
            {
                cfg = _desiredConfig.Clone();
                _settingsDirty = false;
            }

            _activeIntervalMs = cfg.RefreshIntervalMs is 500 or 1000 or 2000 ? cfg.RefreshIntervalMs : 1000;
            _activePaused = cfg.Paused;
            _activeGpuIndex = cfg.SelectedGpuIndex;
            _activeCpuSensorMode = cfg.CpuSensorMode;
            _activeEnableEtwFps = !_forceDisableEtw && cfg.EnableEtwFps;

            try { _primaryRefreshRateHz = DisplayService.GetPrimaryRefreshRate(); } catch { _primaryRefreshRateHz = 60; }
            _lastDisplayRateRefreshUtc = DateTime.UtcNow;

            try { _systemCollector = new SystemMetricsCollector(); }
            catch (Exception ex) { Program.LogCrash("InitSystemMetrics", ex); }

            try { _gameDetector = new ForegroundGameDetector(); }
            catch (Exception ex) { Program.LogCrash("InitGameDetector", ex); }

            try { _gpuCollector = GpuCollectorFactory.Create(_activeGpuIndex); }
            catch (Exception ex) { Program.LogCrash("InitGpuCollector", ex); }

            try
            {
                _cpuSensorProvider = CpuSensorProviderFactory.Create(_activeCpuSensorMode);
                _lastCpuSensorReading = _cpuSensorProvider.Read();
                _cpuSensorStatus = _lastCpuSensorReading.Status;
            }
            catch (Exception ex)
            {
                Program.LogCrash("InitCpuSensor", ex);
                _cpuSensorProvider = new NullCpuSensorProvider();
                _lastCpuSensorReading = new(null, null, null, "unavailable");
                _cpuSensorStatus = "unavailable";
            }

            try
            {
                _fpsProvider = _activeEnableEtwFps ? new EtwFpsProvider() : new DisabledFpsProvider();
                _fpsStatus = _fpsProvider.Status;
            }
            catch (Exception ex)
            {
                Program.LogCrash("InitFpsProvider", ex);
                _fpsProvider = new DisabledFpsProvider();
                _fpsStatus = "error";
            }

            _initialized = true;
        }
    }

    private void ApplyPendingSettingsIfNeeded()
    {
        if (!_settingsDirty) return;

        AppConfig cfg;
        lock (_configLock)
        {
            if (!_settingsDirty) return;
            cfg = _desiredConfig.Clone();
            _settingsDirty = false;
        }

        _activeIntervalMs = cfg.RefreshIntervalMs is 500 or 1000 or 2000 ? cfg.RefreshIntervalMs : 1000;
        _activePaused = cfg.Paused;

        lock (_collectorLock)
        {
            if (!_initialized) return;

            if (cfg.SelectedGpuIndex != _activeGpuIndex)
            {
                _activeGpuIndex = cfg.SelectedGpuIndex;
                var old = _gpuCollector;
                try { _gpuCollector = GpuCollectorFactory.Create(_activeGpuIndex); }
                catch (Exception ex) { Program.LogCrash("SwitchGpuCollector", ex); }
                try { old?.Dispose(); } catch { }
            }

            if (!string.Equals(cfg.CpuSensorMode, _activeCpuSensorMode, StringComparison.OrdinalIgnoreCase))
            {
                _activeCpuSensorMode = cfg.CpuSensorMode;
                var old = _cpuSensorProvider;
                try
                {
                    _cpuSensorProvider = CpuSensorProviderFactory.Create(_activeCpuSensorMode);
                    _lastCpuSensorReading = _cpuSensorProvider.Read();
                    _cpuSensorStatus = _lastCpuSensorReading.Status;
                    _lastSlowSampleUtc = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    Program.LogCrash("SwitchCpuSensor", ex);
                    _cpuSensorProvider = new NullCpuSensorProvider();
                    _lastCpuSensorReading = new(null, null, null, "unavailable");
                    _cpuSensorStatus = "unavailable";
                }
                try { old?.Dispose(); } catch { }
            }

            var targetEnableEtw = !_forceDisableEtw && cfg.EnableEtwFps;
            if (targetEnableEtw != _activeEnableEtwFps)
            {
                _activeEnableEtwFps = targetEnableEtw;
                var old = _fpsProvider;
                try
                {
                    _fpsProvider = _activeEnableEtwFps ? new EtwFpsProvider() : new DisabledFpsProvider();
                    _fpsStatus = _fpsProvider.Status;
                }
                catch (Exception ex)
                {
                    Program.LogCrash("SwitchFpsProvider", ex);
                    _fpsProvider = new DisabledFpsProvider();
                    _fpsStatus = "error";
                }
                try { old?.Dispose(); } catch { }
            }
        }
    }

    public TelemetrySnapshot SampleOnce(bool forceSlow = false)
    {
        EnsureInitialized();
        ApplyPendingSettingsIfNeeded();

        var now = DateTime.UtcNow;
        var includeSlow = forceSlow || (now - _lastSlowSampleUtc).TotalSeconds >= 2.0;
        if (includeSlow)
        {
            _lastSlowSampleUtc = now;
        }

        if ((now - _lastDisplayRateRefreshUtc).TotalSeconds >= 15.0)
        {
            _lastDisplayRateRefreshUtc = now;
            try { _primaryRefreshRateHz = DisplayService.GetPrimaryRefreshRate(); } catch { }
        }

        ForegroundAppInfo foreground;
        CpuTelemetry cpu;
        GpuTelemetry gpu;
        FpsTelemetry fps;
        MemoryTelemetry memory;
        List<DiskTelemetry> disks;
        NetworkTelemetry network;

        lock (_collectorLock)
        {
            foreground = _gameDetector?.Detect() ?? new ForegroundAppInfo();
            cpu = _systemCollector?.CollectCpu() ?? new CpuTelemetry();

            if (includeSlow && _cpuSensorProvider is not null)
            {
                _lastCpuSensorReading = _cpuSensorProvider.Read();
                _cpuSensorStatus = _lastCpuSensorReading.Status;
            }

            gpu = _gpuCollector?.Collect(includeSlow) ?? new GpuTelemetry();
            fps = _fpsProvider?.Sample(foreground) ?? new FpsTelemetry { Status = "disabled" };
            _fpsStatus = _fpsProvider?.Status ?? "disabled";

            memory = _systemCollector?.CollectMemory(includeSlow) ?? new MemoryTelemetry();
            disks = _systemCollector?.CollectDisks() ?? new List<DiskTelemetry>();
            network = _systemCollector?.CollectNetwork() ?? new NetworkTelemetry();

            var etwActive = fps.Status == "active" && fps.IsTracking;
            if (_gameDetector is not null &&
                foreground.IsPrimaryGameCandidate &&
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
        }

        cpu.TempC = _lastCpuSensorReading.TempC;
        cpu.PowerWatts = _lastCpuSensorReading.PowerWatts;
        cpu.SensorStatus = _lastCpuSensorReading.Status;

        if (_lastCpuSensorReading.ClockMhz is > 100)
        {
            cpu.ClockMhz = _lastCpuSensorReading.ClockMhz.Value;
            if (cpu.ClockMhz > cpu.MaxClockMhz)
            {
                cpu.MaxClockMhz = cpu.ClockMhz;
            }
        }

        return new TelemetrySnapshot
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Cpu = cpu,
            Gpu = gpu,
            Memory = memory,
            Disks = disks,
            Network = network,
            Foreground = foreground,
            Fps = fps,
            IsElevated = ElevationHelper.IsAdministrator(),
            UptimeSeconds = Environment.TickCount64 / 1000,
            PrimaryRefreshRateHz = _primaryRefreshRateHz
        };
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            EnsureInitialized();
            await Task.Delay(150, ct).ConfigureAwait(false);
            EmitSafe(forceSlow: true);

            while (!ct.IsCancellationRequested)
            {
                ApplyPendingSettingsIfNeeded();
                var delay = _activePaused ? 500 : _activeIntervalMs;
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                ApplyPendingSettingsIfNeeded();
                if (_activePaused) continue;
                EmitSafe(forceSlow: false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }
        catch (Exception ex)
        {
            Program.LogCrash("TelemetryLoopFatal", ex);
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
            _loopTask?.Wait(300);
        }
        catch
        {
            // 忽略退出竞态
        }

        _cts?.Dispose();

        // 后台非阻塞释放，防止驱动关闭缓慢拖死 UI 退出
        if (Monitor.TryEnter(_collectorLock, 300))
        {
            try
            {
                try { _systemCollector?.Dispose(); } catch { }
                try { _gameDetector?.Dispose(); } catch { }
                try { _gpuCollector?.Dispose(); } catch { }
                try { _cpuSensorProvider?.Dispose(); } catch { }
                try { _fpsProvider?.Dispose(); } catch { }
            }
            finally
            {
                Monitor.Exit(_collectorLock);
            }
        }
    }
}
