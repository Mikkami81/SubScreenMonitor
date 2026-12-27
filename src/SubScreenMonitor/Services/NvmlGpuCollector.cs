using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

public interface IGpuCollector : IDisposable
{
    GpuTelemetry Collect(bool includeSlowMetrics);
}

public static class GpuCollectorFactory
{
    public static IGpuCollector Create(int? preferredIndex)
    {
        var nvml = NvmlGpuCollector.TryCreate(preferredIndex);
        if (nvml is not null)
        {
            return nvml;
        }

        return new PdhFallbackGpuCollector();
    }
}

public sealed class NvmlGpuCollector : IGpuCollector
{
    private const int NVML_SUCCESS = 0;
    private const int NVML_TEMPERATURE_GPU = 0;
    private const int NVML_CLOCK_GRAPHICS = 0;

    private readonly IntPtr _device;
    private readonly string _name;
    private readonly double _baseMaxBoostClockMhz;
    private double _observedMaxClockMhz;
    private bool _disposed;

    // 缓存中频指标（每 2 秒刷新一次）
    private double? _lastTempC;
    private double _lastVramUsedMb;
    private double _lastVramTotalMb;
    private double? _lastPowerWatts;
    private int? _lastFanPercent;

    private NvmlGpuCollector(IntPtr device, string name, double maxBoostClockMhz, double vramTotalMb)
    {
        _device = device;
        _name = name;
        _baseMaxBoostClockMhz = maxBoostClockMhz;
        _observedMaxClockMhz = maxBoostClockMhz;
        _lastVramTotalMb = vramTotalMb;
    }

    public static List<GpuAdapterInfo> GetAvailableGpus()
    {
        var list = new List<GpuAdapterInfo>();
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out _)) return list;
            if (nvmlInit_v2() != NVML_SUCCESS) return list;

            try
            {
                if (nvmlDeviceGetCount_v2(out var count) != NVML_SUCCESS || count == 0)
                {
                    return list;
                }

                for (uint i = 0; i < count; i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i, out var handle) != NVML_SUCCESS) continue;
                    var name = ReadDeviceName(handle);
                    double vramMb = 0;
                    if (nvmlDeviceGetMemoryInfo(handle, out var mem) == NVML_SUCCESS)
                    {
                        vramMb = Math.Round(mem.total / (1024.0 * 1024.0), 0);
                    }

                    list.Add(new GpuAdapterInfo
                    {
                        Index = (int)i,
                        Name = name,
                        VramTotalMb = vramMb
                    });
                }
            }
            finally
            {
                try { nvmlShutdown(); } catch { }
            }
        }
        catch
        {
            // 无 NVIDIA 驱动或加载失败时返回空列表
        }

        return list;
    }

    public static NvmlGpuCollector? TryCreate(int? preferredIndex)
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out _))
            {
                return null;
            }

            if (nvmlInit_v2() != NVML_SUCCESS)
            {
                return null;
            }

            if (nvmlDeviceGetCount_v2(out var count) != NVML_SUCCESS || count == 0)
            {
                nvmlShutdown();
                return null;
            }

            IntPtr selectedHandle = IntPtr.Zero;
            ulong bestVram = 0;
            string selectedName = "NVIDIA GPU";
            double selectedVramMb = 0;

            if (preferredIndex.HasValue && preferredIndex.Value >= 0 && preferredIndex.Value < count)
            {
                if (nvmlDeviceGetHandleByIndex_v2((uint)preferredIndex.Value, out var handle) == NVML_SUCCESS)
                {
                    selectedHandle = handle;
                    selectedName = ReadDeviceName(handle);
                    if (nvmlDeviceGetMemoryInfo(handle, out var mem) == NVML_SUCCESS)
                    {
                        selectedVramMb = mem.total / (1024.0 * 1024.0);
                    }
                }
            }

            if (selectedHandle == IntPtr.Zero)
            {
                for (uint i = 0; i < count; i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i, out var handle) != NVML_SUCCESS) continue;
                    ulong total = 0;
                    if (nvmlDeviceGetMemoryInfo(handle, out var mem) == NVML_SUCCESS)
                    {
                        total = mem.total;
                    }

                    if (selectedHandle == IntPtr.Zero || total > bestVram)
                    {
                        selectedHandle = handle;
                        bestVram = total;
                        selectedVramMb = total / (1024.0 * 1024.0);
                        selectedName = ReadDeviceName(handle);
                    }
                }
            }

            if (selectedHandle == IntPtr.Zero)
            {
                nvmlShutdown();
                return null;
            }

            double maxBoost = 0;
            if (nvmlDeviceGetMaxClockInfo(selectedHandle, NVML_CLOCK_GRAPHICS, out var maxClock) == NVML_SUCCESS)
            {
                maxBoost = maxClock;
            }

            return new NvmlGpuCollector(selectedHandle, selectedName, maxBoost, selectedVramMb);
        }
        catch
        {
            return null;
        }
    }

    public GpuTelemetry Collect(bool includeSlowMetrics)
    {
        if (_disposed)
        {
            return new GpuTelemetry { Name = _name, Source = "nvml" };
        }

        double usage = 0;
        if (nvmlDeviceGetUtilizationRates(_device, out var util) == NVML_SUCCESS)
        {
            usage = Math.Clamp(util.gpu, 0, 100);
        }

        double clockMhz = 0;
        if (nvmlDeviceGetClockInfo(_device, NVML_CLOCK_GRAPHICS, out var clock) == NVML_SUCCESS)
        {
            clockMhz = clock;
            if (clockMhz > _observedMaxClockMhz)
            {
                _observedMaxClockMhz = clockMhz;
            }
        }

        if (includeSlowMetrics || _lastTempC is null)
        {
            if (nvmlDeviceGetTemperature(_device, NVML_TEMPERATURE_GPU, out var temp) == NVML_SUCCESS)
            {
                _lastTempC = temp;
            }

            if (nvmlDeviceGetMemoryInfo(_device, out var mem) == NVML_SUCCESS)
            {
                _lastVramTotalMb = mem.total / (1024.0 * 1024.0);
                _lastVramUsedMb = mem.used / (1024.0 * 1024.0);
            }

            // 部分显卡/驱动状态可能不支持功耗或风扇读取，失败时安静置空
            if (nvmlDeviceGetPowerUsage(_device, out var powerMw) == NVML_SUCCESS)
            {
                _lastPowerWatts = Math.Round(powerMw / 1000.0, 1);
            }
            else
            {
                _lastPowerWatts = null;
            }

            if (nvmlDeviceGetFanSpeed(_device, out var fan) == NVML_SUCCESS)
            {
                _lastFanPercent = (int)Math.Clamp(fan, 0, 100);
            }
            else
            {
                _lastFanPercent = null;
            }
        }

        return new GpuTelemetry
        {
            Name = _name,
            Source = "nvml",
            UsagePercent = Math.Round(usage, 1),
            ClockMhz = Math.Round(clockMhz, 0),
            MaxBoostClockMhz = Math.Round(Math.Max(_baseMaxBoostClockMhz, _observedMaxClockMhz), 0),
            TempC = _lastTempC,
            VramUsedMb = Math.Round(_lastVramUsedMb, 0),
            VramTotalMb = Math.Round(_lastVramTotalMb, 0),
            PowerWatts = _lastPowerWatts,
            FanPercent = _lastFanPercent
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { nvmlShutdown(); } catch { /* 忽略卸载异常 */ }
    }

    private static string ReadDeviceName(IntPtr handle)
    {
        var buffer = new StringBuilder(96);
        return nvmlDeviceGetName(handle, buffer, (uint)buffer.Capacity) == NVML_SUCCESS
            ? buffer.ToString().Trim()
            : "NVIDIA GPU";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct nvmlUtilization_t
    {
        public uint gpu;
        public uint memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct nvmlMemory_t
    {
        public ulong total;
        public ulong free;
        public ulong used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out nvmlUtilization_t utilization);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint clock);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint clock);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out nvmlMemory_t memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint power);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speed);
}

public sealed class PdhFallbackGpuCollector : IGpuCollector
{
    private List<PerformanceCounter> _engineCounters = new();
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private readonly string _name = "通用 GPU (PDH 降级)";

    public PdhFallbackGpuCollector()
    {
        RefreshCounters();
    }

    public GpuTelemetry Collect(bool includeSlowMetrics)
    {
        if ((DateTime.UtcNow - _lastRefreshUtc).TotalSeconds > 10)
        {
            RefreshCounters();
        }

        double total = 0;
        foreach (var counter in _engineCounters)
        {
            try
            {
                total += counter.NextValue();
            }
            catch
            {
                // 实例失效时跳过
            }
        }

        return new GpuTelemetry
        {
            Name = _name,
            Source = "pdh",
            UsagePercent = Math.Round(Math.Clamp(total, 0, 100), 1),
            ClockMhz = 0,
            MaxBoostClockMhz = 0,
            TempC = null,
            VramUsedMb = 0,
            VramTotalMb = 0,
            PowerWatts = null,
            FanPercent = null
        };
    }

    private void RefreshCounters()
    {
        _lastRefreshUtc = DateTime.UtcNow;
        DisposeCounters();

        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            var names = category.GetInstanceNames()
                .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            foreach (var name in names)
            {
                try
                {
                    var c = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                    _ = c.NextValue();
                    _engineCounters.Add(c);
                }
                catch
                {
                    // 忽略瞬态进程实例
                }
            }
        }
        catch
        {
            // 系统无 PDH GPU 计数器时安全空转
        }
    }

    private void DisposeCounters()
    {
        foreach (var counter in _engineCounters)
        {
            try { counter.Dispose(); } catch { }
        }
        _engineCounters = new List<PerformanceCounter>();
    }

    public void Dispose()
    {
        DisposeCounters();
    }
}
