using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

public sealed class SystemMetricsCollector : IDisposable
{
    private static readonly string[] ExcludedAdapterKeywords =
    {
        "Virtual", "vEthernet", "VMware", "VirtualBox", "TAP-", "Npcap", "Loopback", "Bluetooth", "Teredo", "isatap"
    };

    private readonly string _cpuName;
    private readonly double _cpuBaseMhz;
    private double _cpuObservedMaxMhz;

    private PerformanceCounter? _cpuPerfCounter;
    private double _lastValidCpuClockMhz;

    private ulong _lastCpuIdle;
    private ulong _lastCpuKernel;
    private ulong _lastCpuUser;
    private bool _cpuTimesInitialized;
    private double _lastValidCpuUsage;

    private readonly List<DiskCounterEntry> _diskCounters = new();
    private DateTime _lastDiskRefreshUtc = DateTime.MinValue;

    private MemoryTelemetry _lastMemory = new();

    private readonly Stopwatch _netStopwatch = new();
    private long _lastNetSentBytes;
    private long _lastNetReceivedBytes;
    private string _activeAdapterName = "未连接";
    private bool _netInitialized;

    public SystemMetricsCollector()
    {
        (_cpuName, _cpuBaseMhz) = ReadCpuStaticInfo();
        _cpuObservedMaxMhz = _cpuBaseMhz * 1.45;
        _lastValidCpuClockMhz = _cpuBaseMhz;

        InitCpuCounters();
        RefreshDiskCounters();
        _netStopwatch.Start();
        PrimeNetworkCounters();
    }

    public CpuTelemetry CollectCpu()
    {
        double usage = ReadSystemCpuUsagePercent();

        double clockMhz = _lastValidCpuClockMhz;
        if (_cpuPerfCounter is not null)
        {
            try
            {
                var perfPct = _cpuPerfCounter.NextValue();
                if (perfPct > 1)
                {
                    clockMhz = _cpuBaseMhz * (perfPct / 100.0);
                    _lastValidCpuClockMhz = clockMhz;
                }
            }
            catch
            {
                // 保持上次有效频率
            }
        }

        if (clockMhz > _cpuObservedMaxMhz)
        {
            _cpuObservedMaxMhz = clockMhz;
        }

        return new CpuTelemetry
        {
            Name = _cpuName,
            UsagePercent = Math.Round(usage, 1),
            ClockMhz = Math.Round(clockMhz, 0),
            BaseClockMhz = Math.Round(_cpuBaseMhz, 0),
            MaxClockMhz = Math.Round(_cpuObservedMaxMhz, 0),
            TempC = null,
            PowerWatts = null
        };
    }

    public MemoryTelemetry CollectMemory(bool refresh)
    {
        if (!refresh && _lastMemory.TotalGb > 0)
        {
            return _lastMemory;
        }

        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                const double gb = 1024.0 * 1024.0 * 1024.0;
                var totalGb = status.ullTotalPhys / gb;
                var availGb = status.ullAvailPhys / gb;
                var usedGb = Math.Max(0, totalGb - availGb);
                _lastMemory = new MemoryTelemetry
                {
                    TotalGb = Math.Round(totalGb, 1),
                    UsedGb = Math.Round(usedGb, 1),
                    UsagePercent = Math.Round(usedGb / totalGb * 100.0, 1)
                };
            }
        }
        catch
        {
            // 保持上次结果
        }

        return _lastMemory;
    }

    public List<DiskTelemetry> CollectDisks()
    {
        if ((DateTime.UtcNow - _lastDiskRefreshUtc).TotalSeconds >= 10)
        {
            RefreshDiskCounters();
        }

        var result = new List<DiskTelemetry>(_diskCounters.Count);
        foreach (var entry in _diskCounters)
        {
            try
            {
                var load = Math.Clamp(entry.LoadCounter.NextValue(), 0, 100);
                var readBps = Math.Max(0, entry.ReadCounter.NextValue());
                var writeBps = Math.Max(0, entry.WriteCounter.NextValue());

                result.Add(new DiskTelemetry
                {
                    Name = entry.DisplayName,
                    LoadPercent = Math.Round(load, 1),
                    ReadBytesPerSec = Math.Round(readBps, 0),
                    WriteBytesPerSec = Math.Round(writeBps, 0)
                });
            }
            catch
            {
                // U 盘热拔出时安全跳过
            }
        }

        return result;
    }

    public NetworkTelemetry CollectNetwork()
    {
        try
        {
            var (sent, received, adapterName) = ReadPhysicalNetworkTotals();
            var elapsedSec = _netStopwatch.Elapsed.TotalSeconds;
            _netStopwatch.Restart();

            if (!_netInitialized || elapsedSec <= 0.05)
            {
                _netInitialized = true;
                _lastNetSentBytes = sent;
                _lastNetReceivedBytes = received;
                _activeAdapterName = adapterName;
                return new NetworkTelemetry { AdapterName = adapterName };
            }

            // 防止休眠或网卡切换导致的负值/尖峰
            var deltaSent = sent >= _lastNetSentBytes ? sent - _lastNetSentBytes : 0;
            var deltaRecv = received >= _lastNetReceivedBytes ? received - _lastNetReceivedBytes : 0;

            _lastNetSentBytes = sent;
            _lastNetReceivedBytes = received;
            _activeAdapterName = adapterName;

            return new NetworkTelemetry
            {
                AdapterName = _activeAdapterName,
                UploadBytesPerSec = Math.Round(deltaSent / elapsedSec, 0),
                DownloadBytesPerSec = Math.Round(deltaRecv / elapsedSec, 0)
            };
        }
        catch
        {
            return new NetworkTelemetry { AdapterName = _activeAdapterName };
        }
    }

    private void InitCpuCounters()
    {
        PrimeCpuTimes();

        try
        {
            _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
            var first = _cpuPerfCounter.NextValue();
            if (first > 1)
            {
                _lastValidCpuClockMhz = _cpuBaseMhz * (first / 100.0);
            }
        }
        catch
        {
            _cpuPerfCounter = null;
        }
    }

    private void PrimeCpuTimes()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _lastCpuIdle = idle.ToUInt64();
            _lastCpuKernel = kernel.ToUInt64();
            _lastCpuUser = user.ToUInt64();
            _cpuTimesInitialized = true;
        }
    }

    private double ReadSystemCpuUsagePercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return _lastValidCpuUsage;
        }

        var curIdle = idle.ToUInt64();
        var curKernel = kernel.ToUInt64();
        var curUser = user.ToUInt64();

        if (!_cpuTimesInitialized)
        {
            _lastCpuIdle = curIdle;
            _lastCpuKernel = curKernel;
            _lastCpuUser = curUser;
            _cpuTimesInitialized = true;
            return _lastValidCpuUsage;
        }

        // Windows GetSystemTimes 中 kernel 已包含 idle
        var deltaIdle = curIdle >= _lastCpuIdle ? curIdle - _lastCpuIdle : 0;
        var deltaKernel = curKernel >= _lastCpuKernel ? curKernel - _lastCpuKernel : 0;
        var deltaUser = curUser >= _lastCpuUser ? curUser - _lastCpuUser : 0;

        _lastCpuIdle = curIdle;
        _lastCpuKernel = curKernel;
        _lastCpuUser = curUser;

        var total = deltaKernel + deltaUser;
        if (total == 0)
        {
            return _lastValidCpuUsage;
        }

        var busy = total >= deltaIdle ? total - deltaIdle : 0;
        _lastValidCpuUsage = Math.Clamp(busy / (double)total * 100.0, 0, 100);
        return _lastValidCpuUsage;
    }

    private void RefreshDiskCounters()
    {
        _lastDiskRefreshUtc = DateTime.UtcNow;

        try
        {
            var category = new PerformanceCounterCategory("PhysicalDisk");
            var currentNames = category.GetInstanceNames()
                .Where(n => !string.Equals(n, "_Total", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var existing = _diskCounters.Select(d => d.InstanceName).ToArray();
            if (currentNames.SequenceEqual(existing, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            DisposeDiskCounters();

            foreach (var name in currentNames)
            {
                try
                {
                    var load = new PerformanceCounter("PhysicalDisk", "% Disk Time", name, true);
                    var read = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", name, true);
                    var write = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", name, true);

                    _ = load.NextValue();
                    _ = read.NextValue();
                    _ = write.NextValue();

                    _diskCounters.Add(new DiskCounterEntry(name, FormatDiskLabel(name), load, read, write));
                }
                catch
                {
                    // 跳过无法创建的异常磁盘实例
                }
            }
        }
        catch
        {
            // 忽略 PDH 枚举异常
        }
    }

    private static string FormatDiskLabel(string instanceName)
    {
        // 例: "0 C:" -> "C:" 或 "1 D: E:" -> "D: E:"
        var spaceIdx = instanceName.IndexOf(' ');
        if (spaceIdx >= 0 && spaceIdx < instanceName.Length - 1)
        {
            return instanceName[(spaceIdx + 1)..].Trim();
        }

        return $"磁盘 {instanceName}";
    }

    private void PrimeNetworkCounters()
    {
        try
        {
            var (sent, received, adapterName) = ReadPhysicalNetworkTotals();
            _lastNetSentBytes = sent;
            _lastNetReceivedBytes = received;
            _activeAdapterName = adapterName;
            _netInitialized = true;
        }
        catch
        {
            _netInitialized = false;
        }
    }

    private static (long Sent, long Received, string AdapterName) ReadPhysicalNetworkTotals()
    {
        long totalSent = 0;
        long totalRecv = 0;
        string bestName = "未连接";
        long bestTraffic = -1;

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var combined = $"{ni.Name} {ni.Description}";
            if (ExcludedAdapterKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var stats = ni.GetIPStatistics();
            totalSent += stats.BytesSent;
            totalRecv += stats.BytesReceived;

            var traffic = stats.BytesSent + stats.BytesReceived;
            if (traffic > bestTraffic)
            {
                bestTraffic = traffic;
                bestName = ni.Name;
            }
        }

        return (totalSent, totalRecv, bestName);
    }

    private static (string Name, double BaseMhz) ReadCpuStaticInfo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key is not null)
            {
                var name = (key.GetValue("ProcessorNameString") as string)?.Trim();
                var mhzObj = key.GetValue("~MHz");
                double mhz = mhzObj is int i ? i : 3000;
                return (string.IsNullOrWhiteSpace(name) ? "CPU" : CollapseSpaces(name), Math.Max(mhz, 800));
            }
        }
        catch
        {
            // 忽略注册表读取异常
        }

        return ("CPU", 3000);
    }

    private static string CollapseSpaces(string value)
    {
        return string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private void DisposeDiskCounters()
    {
        foreach (var entry in _diskCounters)
        {
            entry.Dispose();
        }
        _diskCounters.Clear();
    }

    public void Dispose()
    {
        try { _cpuPerfCounter?.Dispose(); } catch { }
        DisposeDiskCounters();
    }

    private sealed class DiskCounterEntry : IDisposable
    {
        public string InstanceName { get; }
        public string DisplayName { get; }
        public PerformanceCounter LoadCounter { get; }
        public PerformanceCounter ReadCounter { get; }
        public PerformanceCounter WriteCounter { get; }

        public DiskCounterEntry(
            string instanceName,
            string displayName,
            PerformanceCounter loadCounter,
            PerformanceCounter readCounter,
            PerformanceCounter writeCounter)
        {
            InstanceName = instanceName;
            DisplayName = displayName;
            LoadCounter = loadCounter;
            ReadCounter = readCounter;
            WriteCounter = writeCounter;
        }

        public void Dispose()
        {
            try { LoadCounter.Dispose(); } catch { }
            try { ReadCounter.Dispose(); } catch { }
            try { WriteCounter.Dispose(); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);
}
