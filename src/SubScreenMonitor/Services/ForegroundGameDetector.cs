using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

/// <summary>
/// 抗桌宠 / 抗挂机小窗的多信号主屏游戏候选探测器。
/// 1. 仅识别位于主屏且处于前台焦点的窗口；
/// 2. 排除透明抠图窗 (WS_EX_LAYERED)、浮窗挂件 (WS_EX_TOOLWINDOW) 与面积小于主屏 60% 的小窗；
/// 3. 过滤常见浏览器、播放器、通讯/平台客户端及办公软件；
/// 4. 结合 SHQueryUserNotificationState (D3D 独占全屏) 与按需 PDH engtype_3D 引擎活跃度。
/// </summary>
public sealed class ForegroundGameDetector : IDisposable
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_LAYERED = 0x00080000;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const double MinWindowedCoverageRatio = 0.60;

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // 系统与本工具
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "ApplicationFrameHost", "LockApp", "TextInputHost", "dwm", "SubScreenMonitor",
        "Taskmgr", "SystemSettings",
        // 主流浏览器
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc",
        // 影音与录屏
        "PotPlayerMini64", "PotPlayerMini", "PotPlayer64", "PotPlayer",
        "vlc", "mpv", "bilibili", "obs64", "obs32", "Video.UI", "MediaPlayer",
        // 通讯、平台与动态壁纸
        "WeChat", "Weixin", "QQ", "QQNT", "Discord", "Telegram", "Slack",
        "steam", "steamwebhelper", "WeGame", "tgp_daemon", "EpicGamesLauncher",
        "wallpaper32", "wallpaper64", "ui32",
        // 开发、终端与办公
        "code", "devenv", "rider64", "idea64",
        "WindowsTerminal", "powershell", "pwsh", "cmd", "notepad",
        "WINWORD", "EXCEL", "POWERPNT", "wps", "wpp", "et", "Photoshop"
    };

    private DateTime _lastCheckUtc = DateTime.MinValue;
    private ForegroundAppInfo _cached = new();

    private int _cached3dPid;
    private DateTime _last3dRefreshUtc = DateTime.MinValue;
    private readonly List<PerformanceCounter> _gpu3dCounters = new();

    public ForegroundAppInfo Detect(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastCheckUtc).TotalMilliseconds < 1200)
        {
            return _cached;
        }

        _lastCheckUtc = DateTime.UtcNow;

        try
        {
            var isD3dExclusive = IsD3dExclusiveFullscreen();
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return _cached = new ForegroundAppInfo();
            }

            var primary = Screen.PrimaryScreen;
            if (primary is null)
            {
                return _cached = new ForegroundAppInfo();
            }

            var hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var primaryPoint = new POINT { X = primary.Bounds.X + 1, Y = primary.Bounds.Y + 1 };
            var primaryMonitor = MonitorFromPoint(primaryPoint, MONITOR_DEFAULTTONEAREST);

            if (hMonitor != primaryMonitor)
            {
                return _cached = new ForegroundAppInfo();
            }

            if (!GetWindowRect(hwnd, out var rect))
            {
                return _cached = new ForegroundAppInfo();
            }

            // 容忍无边框窗口 2px 边界误差
            var coversPrimary =
                rect.Left <= primary.Bounds.Left + 2 &&
                rect.Top <= primary.Bounds.Top + 2 &&
                rect.Right >= primary.Bounds.Right - 2 &&
                rect.Bottom >= primary.Bounds.Bottom - 2;

            var coverageRatio = ComputeCoverageRatio(rect, primary.Bounds);

            // 非独占全屏下，直接挡掉透明抠图桌宠 (WS_EX_LAYERED) 与挂件浮窗 (WS_EX_TOOLWINDOW)
            if (!isD3dExclusive)
            {
                var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & (WS_EX_LAYERED | WS_EX_TOOLWINDOW)) != 0)
                {
                    return _cached = new ForegroundAppInfo();
                }

                // 排除桌面角落小窗/挂机小游戏
                if (!coversPrimary && coverageRatio < MinWindowedCoverageRatio)
                {
                    return _cached = new ForegroundAppInfo();
                }
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
            {
                return _cached = new ForegroundAppInfo();
            }

            string procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                return _cached = new ForegroundAppInfo();
            }

            if (IgnoredProcesses.Contains(procName))
            {
                return _cached = new ForegroundAppInfo();
            }

            var title = ReadWindowTitle(hwnd);
            return _cached = new ForegroundAppInfo
            {
                IsPrimaryFullscreen = coversPrimary || isD3dExclusive,
                IsPrimaryGameCandidate = true,
                IsD3dExclusiveFullscreen = isD3dExclusive,
                HasActive3dEngine = false,
                IsGameActive = false,
                ProcessName = procName,
                WindowTitle = string.IsNullOrWhiteSpace(title) ? procName : title,
                ProcessId = (int)pid
            };
        }
        catch
        {
            return _cached = new ForegroundAppInfo();
        }
    }

    /// <summary>
    /// 按需检查指定进程是否活跃调用 PDH GPU 3D 引擎（区分全屏视频解码 VideoDecode 与真实 3D 游戏）。
    /// </summary>
    public bool CheckProcess3dEngineActive(int pid)
    {
        if (pid <= 0)
        {
            Dispose3dCounters();
            return false;
        }

        if (_cached3dPid != pid || (DateTime.UtcNow - _last3dRefreshUtc).TotalSeconds >= 8)
        {
            Refresh3dCounters(pid);
        }

        double sum = 0;
        foreach (var counter in _gpu3dCounters)
        {
            try
            {
                sum += counter.NextValue();
            }
            catch
            {
                // 忽略瞬态计数器失效
            }
        }

        return sum > 1.0;
    }

    private void Refresh3dCounters(int pid)
    {
        Dispose3dCounters();
        _cached3dPid = pid;
        _last3dRefreshUtc = DateTime.UtcNow;

        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            var prefix = $"pid_{pid}_";
            var names = category.GetInstanceNames()
                .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                            n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            foreach (var name in names)
            {
                try
                {
                    var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                    _ = counter.NextValue();
                    _gpu3dCounters.Add(counter);
                }
                catch
                {
                    // 跳过失效实例
                }
            }
        }
        catch
        {
            // 无 GPU Engine 计数器时安全降级
        }
    }

    private void Dispose3dCounters()
    {
        foreach (var c in _gpu3dCounters)
        {
            try { c.Dispose(); } catch { }
        }
        _gpu3dCounters.Clear();
        _cached3dPid = 0;
    }

    private static bool IsD3dExclusiveFullscreen()
    {
        try
        {
            return SHQueryUserNotificationState(out var state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN;
        }
        catch
        {
            return false;
        }
    }

    private static double ComputeCoverageRatio(RECT win, Rectangle primary)
    {
        var left = Math.Max(win.Left, primary.Left);
        var top = Math.Max(win.Top, primary.Top);
        var right = Math.Min(win.Right, primary.Right);
        var bottom = Math.Min(win.Bottom, primary.Bottom);

        if (right <= left || bottom <= top) return 0;

        double interArea = (double)(right - left) * (bottom - top);
        double primaryArea = (double)primary.Width * primary.Height;
        return primaryArea > 0 ? interArea / primaryArea : 0;
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    public void Dispose()
    {
        Dispose3dCounters();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);
}
