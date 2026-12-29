using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using SubScreenMonitor.Services;
using SubScreenMonitor.UI;

namespace SubScreenMonitor;

internal static class Program
{
    private const int ATTACH_PARENT_PROCESS = -1;
    private const int ERROR_CANCELLED = 1223;
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase)))
        {
            return RunSmokeTest();
        }

        if (args.Any(a => string.Equals(a, "--gui-smoke-test", StringComparison.OrdinalIgnoreCase)))
        {
            return RunGuiSmokeTest();
        }

        using var singleInstance = new Mutex(false, "Local\\SubScreenMonitor_SingleInstance");
        var acquired = false;
        try
        {
            acquired = singleInstance.WaitOne(TimeSpan.FromSeconds(3));
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }

        if (!acquired)
        {
            return 0;
        }

        try
        {
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => LogCrash("UIThreadException", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex) LogCrash("UnhandledException", ex);
            };

            var configService = new ConfigService();
            var config = configService.Load();

            // 启动时自动请求提权；传 --no-elevate 防止任何情况下无限重启循环
            var noElevate = args.Any(a => string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase));
            var forceDisableEtw = false;
            if (!noElevate && config.AutoElevateOnStart && !ElevationHelper.IsAdministrator())
            {
                if (TryRestartElevated("--no-elevate"))
                {
                    return 0;
                }

                // 用户拒绝/取消 UAC 提权时，降级普通模式继续运行并本次停用 ETW
                forceDisableEtw = true;
            }

            using var context = new TrayApplicationContext(configService, guiSmokeTest: false, forceDisableEtw: forceDisableEtw);
            Application.Run(context);
            return 0;
        }
        catch (Exception ex)
        {
            LogCrash("MainFatal", ex);
            throw;
        }
        finally
        {
            try { singleInstance.ReleaseMutex(); } catch { }
        }
    }

    internal static void LogCrash(string category, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SubScreenMonitor");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "crash.log");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{category}] {ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(logPath, line, Encoding.UTF8);
        }
        catch
        {
            // 忽略日志写入异常
        }
    }

    /// <summary>尝试通过 UAC 以管理员身份重启当前程序；用户取消则返回 false。</summary>
    public static bool TryRestartElevated(string? extraArgs = null)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = extraArgs ?? string.Empty
            };
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static int RunGuiSmokeTest()
    {
        var attached = false;
        if (!Console.IsOutputRedirected)
        {
            attached = AttachConsole(ATTACH_PARENT_PROCESS);
        }

        try
        {
            ApplicationConfiguration.Initialize();
            var configService = new ConfigService();
            configService.Load();

            using var context = new TrayApplicationContext(configService, guiSmokeTest: true);
            Application.Run(context);

            var ok = context.GuiSmokeAckCount >= 3;
            var line = $"GUI_SMOKE_RESULT: ackCount={context.GuiSmokeAckCount}, elapsedMs={context.GuiSmokeElapsedMs}, ok={ok}";
            if (Console.IsOutputRedirected)
            {
                using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                writer.WriteLine(line);
                writer.Flush();
            }
            else
            {
                Console.Out.WriteLine(line);
                Console.Out.Flush();
            }

            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            LogCrash("GuiSmokeTest", ex);
            Console.Error.WriteLine($"GUI_SMOKE_FAILED: {ex}");
            return 1;
        }
        finally
        {
            if (attached) FreeConsole();
        }
    }

    private static int RunSmokeTest()
    {
        var attached = false;
        if (!Console.IsOutputRedirected)
        {
            attached = AttachConsole(ATTACH_PARENT_PROCESS);
        }

        try
        {
            // 激活 PerMonitorV2 DPI 感知，确保自检输出与 GUI 真实物理像素一致
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch { }

            if (!Console.IsOutputRedirected)
            {
                try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            }

            var configService = new ConfigService();
            var config = configService.Load();
            var displays = DisplayService.GetDisplays();
            var availableGpus = NvmlGpuCollector.GetAvailableGpus();
            var isElevated = ElevationHelper.IsAdministrator();

            // 只读校验任务计划 XML 构建逻辑（不修改系统真实计划任务）
            var autoStartStatus = AutoStartService.GetStatus();
            var sampleXml = AutoStartService.BuildTaskXml(
                Environment.ProcessPath ?? @"C:\SubScreenMonitor\SubScreenMonitor.exe",
                runElevated: true,
                userId: @"DOMAIN\User");
            var parsedXml = XDocument.Parse(sampleXml);
            var ns = parsedXml.Root?.Name.Namespace ?? XNamespace.None;
            var autoStartXmlValid =
                parsedXml.Descendants(ns + "ExecutionTimeLimit").FirstOrDefault()?.Value == "PT0S" &&
                parsedXml.Descendants(ns + "RunLevel").FirstOrDefault()?.Value == "HighestAvailable";

            // 1. 确定性帧率算法自检（模拟 120fps 基准帧 + 25ms 卡顿尖峰）
            var calc = new FrameStatsCalculator(512);
            double ts = 0;
            for (int i = 0; i < 300; i++)
            {
                double dt = (i % 100 == 50) ? 25.0 : (1000.0 / 120.0);
                ts += dt;
                calc.AddTimestamp(ts);
            }
            var stats = calc.Compute(ts);
            var frameStatsPassed = stats.Fps is > 105 and < 125 && stats.OnePercentLowFps is > 35 and < 50;

            // 2. 三种 CPU 传感器模式安全初始化/读取/释放自检
            var sensorModes = new Dictionary<string, string>();
            foreach (var mode in new[] { "none", "hwinfo", "lhm" })
            {
                using var provider = CpuSensorProviderFactory.Create(mode);
                var reading = provider.Read();
                sensorModes[mode] = reading.Status;
            }

            // 3. 协调器真机采样 3 次
            using var coordinator = new TelemetryCoordinator(config);
            var samples = new List<object>();

            for (var i = 0; i < 3; i++)
            {
                Thread.Sleep(600);
                var snap = coordinator.SampleOnce(forceSlow: i == 0);
                samples.Add(snap);
            }

            var report = new
            {
                ok = frameStatsPassed && autoStartXmlValid,
                isElevated,
                cpuSensorStatus = coordinator.CpuSensorStatus,
                fpsStatus = coordinator.FpsStatus,
                autoStartStatus,
                autoStartXmlValid,
                availableGpus,
                frameStatsSelfTest = new
                {
                    passed = frameStatsPassed,
                    stats
                },
                sensorModeSelfTest = sensorModes,
                configPath = configService.ConfigPath,
                displays,
                samples
            };

            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });

            if (Console.IsOutputRedirected)
            {
                using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                writer.WriteLine(json);
                writer.Flush();
            }
            else
            {
                Console.Out.WriteLine(json);
                Console.Out.Flush();
            }
            return (frameStatsPassed && autoStartXmlValid) ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SMOKE_TEST_FAILED: {ex}");
            Console.Error.Flush();
            return 1;
        }
        finally
        {
            if (attached)
            {
                FreeConsole();
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
