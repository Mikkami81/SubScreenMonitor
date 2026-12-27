namespace SubScreenMonitor.Models;

public sealed class DisplayInfo
{
    public string Id { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int WorkX { get; set; }
    public int WorkY { get; set; }
    public int WorkWidth { get; set; }
    public int WorkHeight { get; set; }
    public int RefreshRateHz { get; set; }

    public string DisplayLabel =>
        $"{(string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName : FriendlyName)} ({Width}×{Height}{(IsPrimary ? " · 主屏" : " · 副屏")})";
}

public sealed class TelemetrySnapshot
{
    public long TimestampMs { get; set; }
    public CpuTelemetry Cpu { get; set; } = new();
    public GpuTelemetry Gpu { get; set; } = new();
    public MemoryTelemetry Memory { get; set; } = new();
    public List<DiskTelemetry> Disks { get; set; } = new();
    public NetworkTelemetry Network { get; set; } = new();
    public ForegroundAppInfo Foreground { get; set; } = new();
    public FpsTelemetry Fps { get; set; } = new();
    public bool IsElevated { get; set; }
    public long UptimeSeconds { get; set; }
    public int PrimaryRefreshRateHz { get; set; }
}

public sealed class CpuTelemetry
{
    public string Name { get; set; } = "未知处理器";
    public double UsagePercent { get; set; }
    public double ClockMhz { get; set; }
    public double BaseClockMhz { get; set; }
    public double MaxClockMhz { get; set; }
    public double? TempC { get; set; }
    public double? PowerWatts { get; set; }
    public string SensorStatus { get; set; } = "disabled";
}

public sealed class FpsTelemetry
{
    /// <summary>active | idle | disabled | needs_elevation | error</summary>
    public string Status { get; set; } = "idle";
    public bool IsTracking { get; set; }
    public string TrackedProcessName { get; set; } = string.Empty;
    public double Fps { get; set; }
    public double OnePercentLowFps { get; set; }
    public double FrameTimeMs { get; set; }
    public double MaxFrameTimeMs { get; set; }
}

public sealed class GpuAdapterInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public double VramTotalMb { get; set; }
    public string DisplayLabel =>
        VramTotalMb > 0 ? $"{Name} ({VramTotalMb / 1024.0:F1} GB)" : Name;
}

public sealed class GpuTelemetry
{
    public string Name { get; set; } = "未检测到独立显卡";
    public string Source { get; set; } = "none";
    public double UsagePercent { get; set; }
    public double ClockMhz { get; set; }
    public double MaxBoostClockMhz { get; set; }
    public double? TempC { get; set; }
    public double VramUsedMb { get; set; }
    public double VramTotalMb { get; set; }
    public double? PowerWatts { get; set; }
    public int? FanPercent { get; set; }
}

public sealed class MemoryTelemetry
{
    public double UsedGb { get; set; }
    public double TotalGb { get; set; }
    public double UsagePercent { get; set; }
}

public sealed class DiskTelemetry
{
    public string Name { get; set; } = string.Empty;
    public double LoadPercent { get; set; }
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }
}

public sealed class NetworkTelemetry
{
    public string AdapterName { get; set; } = string.Empty;
    public double UploadBytesPerSec { get; set; }
    public double DownloadBytesPerSec { get; set; }
}

public sealed class ForegroundAppInfo
{
    public bool IsPrimaryFullscreen { get; set; }
    public bool IsPrimaryGameCandidate { get; set; }
    public bool IsD3dExclusiveFullscreen { get; set; }
    public bool HasActive3dEngine { get; set; }
    public bool IsGameActive { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string WindowTitle { get; set; } = string.Empty;
    public int ProcessId { get; set; }
}
