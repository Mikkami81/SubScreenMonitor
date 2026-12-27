using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

public readonly record struct FrameStatsResult(
    double Fps,
    double OnePercentLowFps,
    double AvgFrameTimeMs,
    double MaxFrameTimeMs,
    int SampleCount);

/// <summary>
/// 零堆分配环形缓冲区帧率统计器（可独立做确定性单元测试）。
/// </summary>
public sealed class FrameStatsCalculator
{
    private readonly double[] _timestampsMs;
    private readonly double[] _scratchIntervals;
    private readonly object _lock = new();
    private int _head;
    private int _count;

    public FrameStatsCalculator(int capacity = 2048)
    {
        _timestampsMs = new double[capacity];
        _scratchIntervals = new double[capacity];
    }

    public void AddTimestamp(double timestampMs)
    {
        lock (_lock)
        {
            _timestampsMs[_head] = timestampMs;
            _head = (_head + 1) % _timestampsMs.Length;
            if (_count < _timestampsMs.Length)
            {
                _count++;
            }
        }
    }

    public FrameStatsResult Compute(double nowMs, double fpsWindowMs = 1000.0, double lowWindowMs = 3000.0)
    {
        lock (_lock)
        {
            if (_count < 2)
            {
                return new(0, 0, 0, 0, 0);
            }

            var fpsCutoff = nowMs - fpsWindowMs;
            var lowCutoff = nowMs - lowWindowMs;

            int lowIntervalCount = 0;
            double fpsSumMs = 0;
            int fpsIntervalCount = 0;
            double maxFrameMs = 0;

            var cap = _timestampsMs.Length;
            var startIdx = (_head - _count + cap) % cap;
            double prevTs = _timestampsMs[startIdx];

            for (int i = 1; i < _count; i++)
            {
                var curTs = _timestampsMs[(startIdx + i) % cap];
                var dt = curTs - prevTs;
                prevTs = curTs;

                // 过滤切屏/挂起或乱序造成的异常间隔
                if (dt <= 0.1 || dt > 500.0) continue;

                if (curTs >= lowCutoff)
                {
                    _scratchIntervals[lowIntervalCount++] = dt;
                }

                if (curTs >= fpsCutoff)
                {
                    fpsSumMs += dt;
                    fpsIntervalCount++;
                    if (dt > maxFrameMs) maxFrameMs = dt;
                }
            }

            if (fpsIntervalCount == 0 && lowIntervalCount == 0)
            {
                return new(0, 0, 0, 0, 0);
            }

            double avgMs = fpsIntervalCount > 0
                ? fpsSumMs / fpsIntervalCount
                : Average(_scratchIntervals, lowIntervalCount);
            double fps = avgMs > 0 ? 1000.0 / avgMs : 0;

            double onePercentLow = 0;
            if (lowIntervalCount > 0)
            {
                // 只排序有效区间并取最慢 1%（至少 1 帧）的平均值
                Array.Sort(_scratchIntervals, 0, lowIntervalCount);
                var worstCount = Math.Max(1, (int)Math.Ceiling(lowIntervalCount * 0.01));
                double worstSum = 0;
                for (int i = lowIntervalCount - worstCount; i < lowIntervalCount; i++)
                {
                    worstSum += _scratchIntervals[i];
                }
                var worstAvg = worstSum / worstCount;
                onePercentLow = worstAvg > 0 ? 1000.0 / worstAvg : 0;
            }

            return new(
                Math.Round(fps, 1),
                Math.Round(onePercentLow, 1),
                Math.Round(avgMs, 2),
                Math.Round(maxFrameMs, 2),
                fpsIntervalCount);
        }
    }

    private static double Average(double[] arr, int count)
    {
        if (count == 0) return 0;
        double sum = 0;
        for (int i = 0; i < count; i++) sum += arr[i];
        return sum / count;
    }
}

public interface IFpsProvider : IDisposable
{
    string Status { get; }
    FpsTelemetry Sample(ForegroundAppInfo foreground);
}

public sealed class DisabledFpsProvider : IFpsProvider
{
    public string Status => "disabled";
    public FpsTelemetry Sample(ForegroundAppInfo foreground) => new() { Status = "disabled" };
    public void Dispose() { }
}

/// <summary>
/// 无注入 ETW 主屏游戏帧率引擎：监听 Microsoft-Windows-DXGI (42) 与 D3D9 (1) PresentStart 事件。
/// 零 DLL 注入、零 Hook、反作弊完全友好。
/// </summary>
public sealed class EtwFpsProvider : IFpsProvider
{
    private const string SessionName = "SubScreenMonitor_EtwFps";
    private static readonly Guid DxgiProviderGuid = Guid.Parse("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9ProviderGuid = Guid.Parse("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const int EventIdDxgiPresentStart = 42;
    private const int EventIdD3d9PresentStart = 1;
    private const double ActiveTimeoutMs = 1500.0;

    private static readonly HashSet<string> IgnoredFallbackProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "ApplicationFrameHost", "TextInputHost", "LockApp", "SubScreenMonitor",
        "msedge", "msedgewebview2", "chrome", "firefox", "brave", "opera", "code", "devenv",
        "WindowsTerminal", "powershell", "cmd"
    };

    private readonly ConcurrentDictionary<int, ProcessFrameRing> _rings = new();
    private readonly long _monoStartTicks = Stopwatch.GetTimestamp();
    private readonly double _ticksToMs = 1000.0 / Stopwatch.Frequency;

    private TraceEventSession? _session;
    private Task? _workerTask;
    private volatile string _status = "idle";
    private bool _disposed;

    public string Status => _status;

    public EtwFpsProvider()
    {
        if (!ElevationHelper.IsAdministrator() || TraceEventSession.IsElevated() != true)
        {
            _status = "needs_elevation";
            return;
        }

        try
        {
            TryStopStaleSession();

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true
            };

            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Verbose);
            _session.EnableProvider(D3d9ProviderGuid, TraceEventLevel.Verbose);

            _session.Source.Dynamic.All += OnTraceEvent;
            _status = "ready";

            _workerTask = Task.Run(() =>
            {
                try
                {
                    _session?.Source.Process();
                }
                catch
                {
                    if (!_disposed)
                    {
                        _status = "error";
                    }
                }
            });
        }
        catch
        {
            _status = "error";
            Dispose();
        }
    }

    public FpsTelemetry Sample(ForegroundAppInfo foreground)
    {
        if (_status is not "ready")
        {
            return new FpsTelemetry { Status = _status };
        }

        var nowMonoMs = GetMonoMs();
        CleanupStaleRings(nowMonoMs);

        // 严禁盲扫无关后台进程（防止桌宠、挂件和硬件加速客户端误触发）
        if (!foreground.IsPrimaryGameCandidate || foreground.ProcessId <= 0)
        {
            return new FpsTelemetry { Status = "idle", IsTracking = false };
        }

        ProcessFrameRing? target = null;

        // 优先锁定主屏前景候选游戏 PID
        if (_rings.TryGetValue(foreground.ProcessId, out var fgRing) &&
            nowMonoMs - fgRing.LastSeenMonoMs <= ActiveTimeoutMs)
        {
            target = fgRing;
        }

        // 仅在全屏且主进程无帧时，允许匹配同安装目录下的渲染子进程（兼容少数套壳启动器游戏）
        if (target is null && foreground.IsPrimaryFullscreen)
        {
            var fgDir = TryGetProcessDirectory(foreground.ProcessId);
            if (!string.IsNullOrWhiteSpace(fgDir))
            {
                double bestFps = 0;
                foreach (var kv in _rings)
                {
                    var ring = kv.Value;
                    if (ring.ProcessId == foreground.ProcessId) continue;
                    if (nowMonoMs - ring.LastSeenMonoMs > ActiveTimeoutMs) continue;
                    if (IgnoredFallbackProcesses.Contains(ring.ProcessName)) continue;

                    var ringDir = TryGetProcessDirectory(ring.ProcessId);
                    if (!string.Equals(fgDir, ringDir, StringComparison.OrdinalIgnoreCase)) continue;

                    var preview = ring.Calculator.Compute(ring.LastEventTimeMs);
                    if (preview.Fps >= 15 && preview.Fps > bestFps)
                    {
                        bestFps = preview.Fps;
                        target = ring;
                    }
                }
            }
        }

        if (target is null)
        {
            return new FpsTelemetry { Status = "idle", IsTracking = false };
        }

        var stats = target.Calculator.Compute(target.LastEventTimeMs);
        if (stats.Fps < 15)
        {
            return new FpsTelemetry { Status = "idle", IsTracking = false };
        }

        return new FpsTelemetry
        {
            Status = "active",
            IsTracking = true,
            TrackedProcessName = string.IsNullOrWhiteSpace(foreground.WindowTitle)
                ? target.ProcessName
                : foreground.WindowTitle,
            Fps = stats.Fps,
            OnePercentLowFps = stats.OnePercentLowFps,
            FrameTimeMs = stats.AvgFrameTimeMs,
            MaxFrameTimeMs = stats.MaxFrameTimeMs
        };
    }

    private static string? TryGetProcessDirectory(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            var exe = proc.MainModule?.FileName;
            return string.IsNullOrWhiteSpace(exe) ? null : Path.GetDirectoryName(exe);
        }
        catch
        {
            return null;
        }
    }

    private void OnTraceEvent(TraceEvent e)
    {
        var isDxgiPresent = e.ProviderGuid == DxgiProviderGuid && (int)e.ID == EventIdDxgiPresentStart;
        var isD3d9Present = e.ProviderGuid == D3d9ProviderGuid && (int)e.ID == EventIdD3d9PresentStart;
        if (!isDxgiPresent && !isD3d9Present) return;

        var pid = e.ProcessID;
        if (pid <= 0) return;

        var ring = _rings.GetOrAdd(pid, id => new ProcessFrameRing(id, e.ProcessName));
        if (string.IsNullOrWhiteSpace(ring.ProcessName) && !string.IsNullOrWhiteSpace(e.ProcessName))
        {
            ring.ProcessName = e.ProcessName;
        }

        var eventMs = e.TimeStampRelativeMSec;
        ring.Calculator.AddTimestamp(eventMs);
        ring.LastEventTimeMs = eventMs;
        ring.LastSeenMonoMs = GetMonoMs();
    }

    private void CleanupStaleRings(double nowMonoMs)
    {
        foreach (var kv in _rings)
        {
            if (nowMonoMs - kv.Value.LastSeenMonoMs > 15000.0)
            {
                _rings.TryRemove(kv.Key, out _);
            }
        }
    }

    private double GetMonoMs() => (Stopwatch.GetTimestamp() - _monoStartTicks) * _ticksToMs;

    private static void TryStopStaleSession()
    {
        try
        {
            var active = TraceEventSession.GetActiveSessionNames();
            if (active.Contains(SessionName, StringComparer.OrdinalIgnoreCase))
            {
                using var stale = TraceEventSession.GetActiveSession(SessionName);
                stale?.Stop(noThrow: true);
            }
        }
        catch
        {
            // 忽略残留会话清理失败
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _session?.Source?.StopProcessing();
        }
        catch { }

        try
        {
            _session?.Stop(noThrow: true);
            _session?.Dispose();
        }
        catch { }

        try
        {
            _workerTask?.Wait(500);
        }
        catch { }

        _session = null;
        _rings.Clear();
    }

    private sealed class ProcessFrameRing
    {
        public int ProcessId { get; }
        public string ProcessName { get; set; }
        public FrameStatsCalculator Calculator { get; } = new(2048);
        public double LastEventTimeMs { get; set; }
        public double LastSeenMonoMs { get; set; }

        public ProcessFrameRing(int processId, string? processName)
        {
            ProcessId = processId;
            ProcessName = processName ?? string.Empty;
        }
    }
}
