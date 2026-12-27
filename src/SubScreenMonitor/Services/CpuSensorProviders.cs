using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace SubScreenMonitor.Services;

public readonly record struct CpuSensorReading(double? TempC, double? PowerWatts, double? ClockMhz, string Status);

public interface ICpuSensorProvider : IDisposable
{
    string Mode { get; }
    CpuSensorReading Read();
}

public static class ElevationHelper
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}

public static class CpuSensorProviderFactory
{
    public static ICpuSensorProvider Create(string? mode)
    {
        return mode switch
        {
            "lhm" => new LhmCpuSensorProvider(),
            "hwinfo" => new HWiNfoCpuSensorProvider(),
            _ => new NullCpuSensorProvider()
        };
    }
}

/// <summary>纯净电竞模式：零驱动、零反作弊风险。</summary>
public sealed class NullCpuSensorProvider : ICpuSensorProvider
{
    public string Mode => "none";
    public CpuSensorReading Read() => new(null, null, null, "disabled");
    public void Dispose() { }
}

/// <summary>
/// 内置安全驱动模式：使用 LibreHardwareMonitorLib (0.9.6, PawnIO 驱动后端)。
/// 仅开启 IsCpuEnabled = true，最大限度降低驱动扫描开销。
/// </summary>
public sealed class LhmCpuSensorProvider : ICpuSensorProvider
{
    private Computer? _computer;
    private IHardware? _cpuHardware;
    private string _status = "unavailable";
    private bool _disposed;

    public string Mode => "lhm";

    public LhmCpuSensorProvider()
    {
        if (!ElevationHelper.IsAdministrator())
        {
            _status = "needs_elevation";
            return;
        }

        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = false,
                IsMotherboardEnabled = false,
                IsMemoryEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false
            };

            computer.Open();
            _computer = computer;
            _cpuHardware = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            _status = _cpuHardware is not null ? "active" : "unavailable";
        }
        catch
        {
            _status = "unavailable";
            SafeClose();
        }
    }

    public CpuSensorReading Read()
    {
        if (_disposed) return new(null, null, null, "disabled");
        if (_status == "needs_elevation") return new(null, null, null, "needs_elevation");
        if (_cpuHardware is null) return new(null, null, null, "unavailable");

        try
        {
            _cpuHardware.Update();
            var sensors = new List<ISensor>(_cpuHardware.Sensors);
            foreach (var sub in _cpuHardware.SubHardware)
            {
                sub.Update();
                sensors.AddRange(sub.Sensors);
            }

            var temp = PickCpuTemp(sensors);
            var power = PickCpuPower(sensors);
            var clock = PickCpuClock(sensors);

            _status = (temp is not null || power is not null || clock is not null) ? "active" : "unavailable";
            return new(
                temp.HasValue ? Math.Round(temp.Value, 1) : null,
                power.HasValue ? Math.Round(power.Value, 1) : null,
                clock.HasValue ? Math.Round(clock.Value, 0) : null,
                _status);
        }
        catch
        {
            _status = "unavailable";
            return new(null, null, null, "unavailable");
        }
    }

    private static double? PickCpuTemp(IEnumerable<ISensor> sensors)
    {
        var temps = sensors
            .Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && IsValidTemp(s.Value.Value))
            .ToList();

        if (temps.Count == 0) return null;

        string[] priorities =
        {
            "CPU Package",
            "Core (Tctl/Tdie)",
            "Core Max",
            "Core Average",
            "Tdie",
            "Tctl",
            "Package"
        };

        foreach (var label in priorities)
        {
            var match = temps.FirstOrDefault(s =>
                string.Equals(s.Name, label, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(label, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Value!.Value;
        }

        return temps[0].Value!.Value;
    }

    private static double? PickCpuPower(IEnumerable<ISensor> sensors)
    {
        var powers = sensors
            .Where(s => s.SensorType == SensorType.Power && s.Value.HasValue && IsValidPower(s.Value.Value))
            .ToList();

        if (powers.Count == 0) return null;

        string[] priorities = { "CPU Package", "Package", "PPT", "Cores" };
        foreach (var label in priorities)
        {
            var match = powers.FirstOrDefault(s =>
                s.Name.Contains(label, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Value!.Value;
        }

        return powers[0].Value!.Value;
    }

    private static double? PickCpuClock(IEnumerable<ISensor> sensors)
    {
        var clocks = sensors
            .Where(s => s.SensorType == SensorType.Clock &&
                        s.Value.HasValue &&
                        !float.IsNaN(s.Value.Value) &&
                        !float.IsInfinity(s.Value.Value) &&
                        s.Value.Value > 100 &&
                        s.Value.Value < 9000 &&
                        !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (clocks.Count == 0) return null;

        var coreClocks = clocks
            .Where(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (coreClocks.Count > 0)
        {
            return coreClocks.Average(s => (double)s.Value!.Value);
        }

        return clocks[0].Value!.Value;
    }

    private static bool IsValidTemp(float v) => !float.IsNaN(v) && !float.IsInfinity(v) && v > 0 && v < 130;
    private static bool IsValidPower(float v) => !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0 && v < 600;

    private void SafeClose()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
        _cpuHardware = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SafeClose();
    }
}

/// <summary>
/// HWiNFO64 共享内存桥接模式（零自有驱动）。
/// 按 hwisenssm2.h (Pack = 1) 布局安全解析 Global\HWiNFO_SENS_SM2（兼容回退 HWiNFO_SENS_SM2）。
/// </summary>
public sealed class HWiNfoCpuSensorProvider : ICpuSensorProvider
{
    private const uint SignatureHwIS = 0x53695748; // 'SiWH'
    private const uint SignatureAlt = 0x48576953;
    private const uint SensorTypeTemp = 1;
    private const uint SensorTypePower = 5;
    private const uint SensorTypeClock = 6;

    private static readonly string[] ExcludedClockKeywords =
    {
        "Bus", "Ring", "Uncore", "FCLK", "UCLK", "MCLK", "L3"
    };

    private static readonly string[] MemoryNames =
    {
        @"Global\HWiNFO_SENS_SM2",
        "HWiNFO_SENS_SM2"
    };

    private static readonly string[] CpuSensorKeywords =
    {
        "CPU", "Intel", "AMD", "Ryzen", "Core"
    };

    public string Mode => "hwinfo";

    public CpuSensorReading Read()
    {
        MemoryMappedFile? mmf = null;
        try
        {
            foreach (var name in MemoryNames)
            {
                try
                {
                    mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                    break;
                }
                catch (FileNotFoundException)
                {
                    // 尝试下一个命名空间
                }
                catch (UnauthorizedAccessException)
                {
                    return new(null, null, null, "needs_elevation");
                }
            }

            if (mmf is null)
            {
                return new(null, null, null, "hwinfo_not_running");
            }

            using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            var capacity = accessor.Capacity;
            if (capacity < Marshal.SizeOf<HWiNfoHeader>())
            {
                return new(null, null, null, "unavailable");
            }

            accessor.Read(0, out HWiNfoHeader header);
            if (header.Signature != SignatureHwIS && header.Signature != SignatureAlt)
            {
                return new(null, null, null, "unavailable");
            }

            if (header.NumSensorElements == 0 || header.NumReadingElements == 0 ||
                header.SizeOfSensorElement < 264 || header.SizeOfReadingElement < 316)
            {
                return new(null, null, null, "unavailable");
            }

            var sensorNames = new string[header.NumSensorElements];
            var buf128 = new byte[128];

            for (uint i = 0; i < header.NumSensorElements; i++)
            {
                long offset = header.OffsetOfSensorSection + (long)i * header.SizeOfSensorElement;
                if (offset + 264 > capacity) break;

                // Sensor element: dwSensorID(4), dwSensorInst(4), szSensorNameOrig(128), szSensorNameUser(128)
                var orig = ReadNullTerminated(accessor, offset + 8, buf128);
                var user = ReadNullTerminated(accessor, offset + 136, buf128);
                sensorNames[i] = string.IsNullOrWhiteSpace(user) ? orig : user;
            }

            int bestTempScore = -1;
            double? bestTemp = null;
            int bestPowerScore = -1;
            double? bestPower = null;
            var effectiveClocks = new List<double>();
            var coreClocks = new List<double>();

            for (uint i = 0; i < header.NumReadingElements; i++)
            {
                long offset = header.OffsetOfReadingSection + (long)i * header.SizeOfReadingElement;
                if (offset + 316 > capacity) break;

                // Reading element:
                // tReading(4), dwSensorIndex(4), dwReadingID(4),
                // szLabelOrig(128), szLabelUser(128), szUnit(16),
                // double Value(8), ValueMin(8), ValueMax(8), ValueAvg(8)
                var type = accessor.ReadUInt32(offset);
                if (type is not (SensorTypeTemp or SensorTypePower or SensorTypeClock)) continue;

                var sensorIdx = accessor.ReadUInt32(offset + 4);
                if (sensorIdx >= sensorNames.Length) continue;

                var sensorName = sensorNames[sensorIdx];
                if (!IsCpuSensorName(sensorName)) continue;

                var labelOrig = ReadNullTerminated(accessor, offset + 12, buf128);
                var labelUser = ReadNullTerminated(accessor, offset + 140, buf128);
                var label = string.IsNullOrWhiteSpace(labelOrig) ? labelUser : labelOrig;
                var value = accessor.ReadDouble(offset + 284);

                if (double.IsNaN(value) || double.IsInfinity(value)) continue;

                if (type == SensorTypeTemp && value > 0 && value < 130)
                {
                    var score = ScoreTempLabel(label);
                    if (score > bestTempScore)
                    {
                        bestTempScore = score;
                        bestTemp = value;
                    }
                }
                else if (type == SensorTypePower && value >= 0 && value < 600)
                {
                    var score = ScorePowerLabel(label);
                    if (score > bestPowerScore)
                    {
                        bestPowerScore = score;
                        bestPower = value;
                    }
                }
                else if (type == SensorTypeClock && value > 100 && value < 9000)
                {
                    if (ExcludedClockKeywords.Any(k => label.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (label.Contains("Effective Clock", StringComparison.OrdinalIgnoreCase))
                    {
                        effectiveClocks.Add(value);
                    }
                    else if (label.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        coreClocks.Add(value);
                    }
                }
            }

            double? bestClock = effectiveClocks.Count > 0
                ? effectiveClocks.Average()
                : (coreClocks.Count > 0 ? coreClocks.Average() : null);

            if (bestTemp is null && bestPower is null && bestClock is null)
            {
                return new(null, null, null, "unavailable");
            }

            return new(
                bestTemp.HasValue ? Math.Round(bestTemp.Value, 1) : null,
                bestPower.HasValue ? Math.Round(bestPower.Value, 1) : null,
                bestClock.HasValue ? Math.Round(bestClock.Value, 0) : null,
                "active");
        }
        catch
        {
            return new(null, null, null, "unavailable");
        }
        finally
        {
            mmf?.Dispose();
        }
    }

    private static bool IsCpuSensorName(string sensorName)
    {
        if (string.IsNullOrWhiteSpace(sensorName)) return false;
        if (sensorName.Contains("GPU", StringComparison.OrdinalIgnoreCase)) return false;
        return CpuSensorKeywords.Any(k => sensorName.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private static int ScoreTempLabel(string label)
    {
        if (label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase)) return 100;
        if (label.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase)) return 95;
        if (label.Contains("Core Max", StringComparison.OrdinalIgnoreCase)) return 90;
        if (label.Contains("CPU (Tdie)", StringComparison.OrdinalIgnoreCase)) return 85;
        if (label.Contains("Core Average", StringComparison.OrdinalIgnoreCase)) return 80;
        if (label.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return 60;
        return 10;
    }

    private static int ScorePowerLabel(string label)
    {
        if (label.Contains("CPU Package Power", StringComparison.OrdinalIgnoreCase)) return 100;
        if (label.Contains("Package Power", StringComparison.OrdinalIgnoreCase)) return 90;
        if (label.Contains("CPU PPT", StringComparison.OrdinalIgnoreCase)) return 85;
        if (label.Contains("CPU Power", StringComparison.OrdinalIgnoreCase)) return 75;
        if (label.Contains("Total", StringComparison.OrdinalIgnoreCase)) return 50;
        return 10;
    }

    private static string ReadNullTerminated(MemoryMappedViewAccessor accessor, long offset, byte[] buffer)
    {
        accessor.ReadArray(offset, buffer, 0, buffer.Length);
        var len = Array.IndexOf(buffer, (byte)0);
        if (len < 0) len = buffer.Length;
        return Encoding.UTF8.GetString(buffer, 0, len).Trim();
    }

    public void Dispose() { }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct HWiNfoHeader
    {
        public uint Signature;
        public uint Version;
        public uint Revision;
        public long PollTime;
        public uint OffsetOfSensorSection;
        public uint SizeOfSensorElement;
        public uint NumSensorElements;
        public uint OffsetOfReadingSection;
        public uint SizeOfReadingElement;
        public uint NumReadingElements;
    }
}
