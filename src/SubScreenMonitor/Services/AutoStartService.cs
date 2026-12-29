using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace SubScreenMonitor.Services;

public sealed record AutoStartStatus(
    bool Enabled,
    bool RunElevated,
    bool PathMatchesCurrent,
    string? RegisteredPath);

/// <summary>
/// 通过 Windows 任务计划程序（schtasks.exe）管理登录触发自启，
/// 支持管理员态注册 HighestAvailable 以实现开机免 UAC 弹窗静默提权拉起。
/// </summary>
public static class AutoStartService
{
    public const string TaskName = "SubScreenMonitor";
    private const int ERROR_CANCELLED = 1223;

    public static AutoStartStatus GetStatus()
    {
        try
        {
            var (exitCode, stdout, _) = RunSchtasks($"/Query /TN \"{TaskName}\" /XML");
            if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return new AutoStartStatus(false, false, false, null);
            }

            // schtasks /XML 可能返回 UTF-16 声明头或带前导空行，做容错定位
            var xmlStart = stdout.IndexOf('<');
            if (xmlStart < 0)
            {
                return new AutoStartStatus(false, false, false, null);
            }

            var doc = XDocument.Parse(stdout[xmlStart..]);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

            var runLevel = doc.Descendants(ns + "RunLevel").FirstOrDefault()?.Value;
            var command = doc.Descendants(ns + "Command").FirstOrDefault()?.Value?.Trim().Trim('"');
            var currentExe = Environment.ProcessPath ?? string.Empty;

            var elevated = string.Equals(runLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase);
            var matches = !string.IsNullOrWhiteSpace(command) &&
                          string.Equals(Path.GetFullPath(command), Path.GetFullPath(currentExe), StringComparison.OrdinalIgnoreCase);

            return new AutoStartStatus(true, elevated, matches, command);
        }
        catch
        {
            return new AutoStartStatus(false, false, false, null);
        }
    }

    public static (bool Ok, string Message) Enable(bool runElevated)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return (false, "无法定位当前可执行文件路径。");
        }

        var existing = GetStatus();
        var needsElevation = !ElevationHelper.IsAdministrator() && (runElevated || existing.RunElevated);

        var tempXml = Path.Combine(Path.GetTempPath(), $"SubScreenMonitor_task_{Guid.NewGuid():N}.xml");
        try
        {
            var userId = GetCurrentUserId();
            var xml = BuildTaskXml(exePath, runElevated, userId);
            File.WriteAllText(tempXml, xml, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

            var args = $"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F";
            var (exitCode, stderr, cancelled) = needsElevation
                ? RunSchtasksElevated(args)
                : RunSchtasksWithElevationFallback(args);

            if (cancelled)
            {
                return (false, "已取消管理员授权，未更改开机自启任务。");
            }

            if (exitCode == 0)
            {
                return (true, runElevated
                    ? "已开启高权限免 UAC 开机自启（登录 15 秒后静默启动）。"
                    : "已开启普通权限开机自启（登录 15 秒后静默启动）。");
            }

            return (false, string.IsNullOrWhiteSpace(stderr)
                ? $"注册计划任务失败（退出码 {exitCode}）。"
                : $"注册计划任务失败：{stderr.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, $"注册计划任务异常：{ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }
    }

    public static (bool Ok, string Message) Disable()
    {
        try
        {
            var status = GetStatus();
            if (!status.Enabled)
            {
                return (true, "开机自启已关闭。");
            }

            var args = $"/Delete /TN \"{TaskName}\" /F";
            var needsElevation = !ElevationHelper.IsAdministrator() && status.RunElevated;
            var (exitCode, stderr, cancelled) = needsElevation
                ? RunSchtasksElevated(args)
                : RunSchtasksWithElevationFallback(args);

            if (cancelled)
            {
                return (false, "已取消管理员授权，无法移除高权限开机自启任务。");
            }

            if (exitCode == 0)
            {
                return (true, "已移除开机自启计划任务。");
            }

            return (false, string.IsNullOrWhiteSpace(stderr)
                ? $"移除计划任务失败（退出码 {exitCode}）。"
                : $"移除计划任务失败：{stderr.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, $"移除计划任务异常：{ex.Message}");
        }
    }

    internal static string BuildTaskXml(string exePath, bool runElevated, string userId)
    {
        var escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        var workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var escapedWorkDir = SecurityElement.Escape(workDir) ?? workDir;
        var escapedUser = SecurityElement.Escape(userId) ?? userId;
        var runLevel = runElevated ? "HighestAvailable" : "LeastPrivilege";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>SubScreenMonitor secondary screen hardware performance monitor</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <Delay>PT15S</Delay>
                  <UserId>{escapedUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escapedUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>{runLevel}</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escapedExe}</Command>
                  <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static string GetCurrentUserId()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!string.IsNullOrWhiteSpace(identity.Name))
            {
                return identity.Name;
            }
        }
        catch { }

        return $"{Environment.UserDomainName}\\{Environment.UserName}";
    }

    private static (int ExitCode, string Stdout, string Stderr) RunSchtasks(string arguments)
    {
        var psi = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return (-1, string.Empty, "无法启动 schtasks.exe");
        }

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);
        return (proc.ExitCode, stdout, stderr);
    }

    private static (int ExitCode, string Stderr, bool Cancelled) RunSchtasksWithElevationFallback(string arguments)
    {
        var (exitCode, _, stderr) = RunSchtasks(arguments);
        if (exitCode == 0 || ElevationHelper.IsAdministrator())
        {
            return (exitCode, stderr, false);
        }

        // 普通权限执行被拒绝时，自动拉起一次 UAC 提权执行 schtasks.exe
        return RunSchtasksElevated(arguments);
    }

    private static (int ExitCode, string Stderr, bool Cancelled) RunSchtasksElevated(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, "无法以管理员身份启动 schtasks.exe", false);
            }

            proc.WaitForExit(10000);
            return (proc.ExitCode, string.Empty, false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            return (-1, string.Empty, true);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message, false);
        }
    }
}
