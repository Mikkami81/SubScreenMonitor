using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using SubScreenMonitor.Models;
using SubScreenMonitor.Services;

namespace SubScreenMonitor.UI;

public sealed class DashboardForm : Form
{
    private const int GWL_EXSTYLE = -20;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;

    private static readonly IntPtr HWND_TOP = new(0);
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConfigService _configService;
    private readonly WebView2 _webView;
    private readonly System.Windows.Forms.Timer _displayRestoreTimer;

    private CoreWebView2Environment? _sharedEnv;
    private volatile bool _webReady;
    private volatile bool _pageReady;
    private volatile bool _isHiddenToTray;
    private bool _applyingDisplay;
    private int _telemetryAckCount;
    private AppConfig _pendingConfig = new();
    private TelemetrySnapshot? _lastSnapshot;

    public int TelemetryAckCount => Volatile.Read(ref _telemetryAckCount);
    public event Action<int>? TelemetryAcked;
    public event Action? SettingsRequested;
    public event Action? HideRequested;
    public event Action? CloseRequested;

    public DashboardForm(ConfigService configService, Icon appIcon)
    {
        _configService = configService;
        _pendingConfig = configService.Current;

        Text = "副屏硬件监视器";
        Icon = appIcon;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = _pendingConfig.ShowInTaskbar;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(4, 5, 7);
        DoubleBuffered = true;
        KeyPreview = false;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(4, 5, 7)
        };
        Controls.Add(_webView);

        _displayRestoreTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _displayRestoreTimer.Tick += (_, _) =>
        {
            _displayRestoreTimer.Stop();
            ApplyTargetDisplay();
        };

        SystemEvents.DisplaySettingsChanged += OnDisplayOrPowerChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        Load += async (_, _) => await InitializeAsync();
        FormClosed += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayOrPowerChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _displayRestoreTimer.Dispose();
        };
    }

    // 启动与切屏时绝不主动抢占主屏焦点
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Control..ctor() 会在派生构造函数体前访问 CreateParams，这里做空值安全保护
            var showInTaskbar = _pendingConfig?.ShowInTaskbar ?? false;
            var preventFocus = _pendingConfig?.PreventFocus ?? false;

            if (showInTaskbar)
            {
                cp.ExStyle |= WS_EX_APPWINDOW;
                cp.ExStyle &= ~WS_EX_TOOLWINDOW;
            }
            else
            {
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                cp.ExStyle &= ~WS_EX_APPWINDOW;
            }

            if (preventFocus)
            {
                cp.ExStyle |= WS_EX_NOACTIVATE;
            }
            else
            {
                cp.ExStyle &= ~WS_EX_NOACTIVATE;
            }

            return cp;
        }
    }

    public CoreWebView2Environment? SharedEnvironment => _sharedEnv;

    private async Task InitializeAsync(int retryCount = 0)
    {
        ApplyTargetDisplay();

        try
        {
            var options = new CoreWebView2EnvironmentOptions("--disable-background-timer-throttling");
            _sharedEnv = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _configService.WebView2DataDirectory,
                options: options);

            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(_sharedEnv);
            if (IsDisposed) return;

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            var wwwrootPath = WebAssetsService.EnsureWwwRootDirectory(_configService.DataDirectory);
            core.SetVirtualHostNameToFolderMapping(
                "app.local",
                wwwrootPath,
                CoreWebView2HostResourceAccessKind.Allow);

            core.SetVirtualHostNameToFolderMapping(
                "wallpapers.local",
                _configService.WallpapersDirectory,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += (_, _) =>
            {
                _webReady = true;
                PushConfig(_pendingConfig);
                if (_lastSnapshot is not null)
                {
                    PushSnapshotInternal(_lastSnapshot);
                }
            };

            core.Navigate("https://app.local/index.html");
        }
        catch (Exception ex)
        {
            Program.LogCrash($"WebView2Init(try={retryCount})", ex);
            // 开机自启阶段绝不弹模态 MessageBox 阻塞主线程；静默延迟重试最多 2 次
            if (retryCount < 2 && !IsDisposed)
            {
                await Task.Delay(3000);
                if (!IsDisposed)
                {
                    await InitializeAsync(retryCount + 1);
                }
            }
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();
            if (type == "ready")
            {
                _pageReady = true;
                _webReady = true;
                PushConfig(_pendingConfig);
                if (_lastSnapshot is not null)
                {
                    PushSnapshotInternal(_lastSnapshot);
                }
            }
            else if (type == "telemetryAck")
            {
                var count = Interlocked.Increment(ref _telemetryAckCount);
                TelemetryAcked?.Invoke(count);
            }
            else if (type == "windowAction" && doc.RootElement.TryGetProperty("action", out var actionProp))
            {
                switch (actionProp.GetString())
                {
                    case "settings":
                        SettingsRequested?.Invoke();
                        break;
                    case "hide":
                        HideRequested?.Invoke();
                        break;
                    case "close":
                        CloseRequested?.Invoke();
                        break;
                }
            }
        }
        catch
        {
            // 忽略非法消息
        }
    }

    public void ApplyConfig(AppConfig config)
    {
        _pendingConfig = config.Clone();
        if (InvokeRequired)
        {
            BeginInvoke(() => ApplyConfig(_pendingConfig));
            return;
        }

        ApplyTargetDisplay();
        PushConfig(_pendingConfig);
    }

    /// <summary>
    /// 通过 Win32 SetWindowLongPtr 原地更新扩展样式，不重建 HWND、不断开 WebView2。
    /// </summary>
    private void ApplyWindowStyleFlags()
    {
        if (!IsHandleCreated || IsDisposed) return;

        var current = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
        var next = current;

        if (_pendingConfig.ShowInTaskbar)
        {
            next |= WS_EX_APPWINDOW;
            next &= ~WS_EX_TOOLWINDOW;
        }
        else
        {
            next |= WS_EX_TOOLWINDOW;
            next &= ~WS_EX_APPWINDOW;
        }

        if (_pendingConfig.PreventFocus)
        {
            next |= WS_EX_NOACTIVATE;
        }
        else
        {
            next &= ~WS_EX_NOACTIVATE;
        }

        if (next == current) return;

        var taskbarMask = (long)(WS_EX_APPWINDOW | WS_EX_TOOLWINDOW);
        var taskbarChanged = (current & taskbarMask) != (next & taskbarMask);

        if (taskbarChanged && Visible)
        {
            ShowWindow(Handle, SW_HIDE);
            SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(next));
            ShowWindow(Handle, SW_SHOWNA);
        }
        else
        {
            SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(next));
        }
    }

    private static (int X, int Y, int Width, int Height) GetTargetBounds(DisplayInfo target, string displayMode)
    {
        if (string.Equals(displayMode, "fullscreen", StringComparison.OrdinalIgnoreCase))
        {
            return (target.X, target.Y, target.Width, target.Height);
        }

        // 无边框工作区最大化：保留副屏任务栏；若工作区异常则返回全屏边界
        if (target.WorkWidth > 0 && target.WorkHeight > 0)
        {
            return (target.WorkX, target.WorkY, target.WorkWidth, target.WorkHeight);
        }

        return (target.X, target.Y, target.Width, target.Height);
    }

    public void ApplyTargetDisplay()
    {
        if (IsDisposed || !IsHandleCreated || _applyingDisplay) return;

        var target = DisplayService.ResolveTargetDisplay(_pendingConfig.TargetDisplayId, fallbackToPrimary: true);
        if (target is null)
        {
            Hide();
            return;
        }

        _applyingDisplay = true;
        try
        {
            ApplyWindowStyleFlags();

            if (!Visible)
            {
                Show();
            }

            var (x, y, w, h) = GetTargetBounds(target, _pendingConfig.DisplayMode);
            var zOrder = GetDesiredZOrder();

            // 若从置顶切换为贴底，先解除 TOPMOST 再压到窗口堆叠最底层
            if (_pendingConfig.WindowLayer == "bottom")
            {
                SetWindowPos(Handle, HWND_NOTOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            // 跨不同缩放比例显示器移动时，先触发目标屏 DPI 切换，再锁定最终物理像素边界与层级
            SetWindowPos(Handle, zOrder, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            SetWindowPos(Handle, zOrder, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        finally
        {
            _applyingDisplay = false;
        }
    }

    private IntPtr GetDesiredZOrder() => _pendingConfig.WindowLayer switch
    {
        "topmost" => HWND_TOPMOST,
        "bottom" => HWND_BOTTOM,
        _ => HWND_NOTOPMOST
    };

    protected override void WndProc(ref Message m)
    {
        // 常驻副屏底层模式：拦截任何试图把窗口提到上层的 Z 序变更，确保其他窗口始终可叠在上方且监视器不隐藏
        if (m.Msg == WM_WINDOWPOSCHANGING &&
            !_applyingDisplay &&
            string.Equals(_pendingConfig?.WindowLayer, "bottom", StringComparison.OrdinalIgnoreCase))
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            wp.hwndInsertAfter = HWND_BOTTOM;
            wp.flags &= ~SWP_NOZORDER;
            Marshal.StructureToPtr(wp, m.LParam, false);
        }

        base.WndProc(ref m);
    }

    /// <summary>彻底隐藏到系统托盘，并暂停前端推流以节省资源。</summary>
    public void HideToTray()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(HideToTray); } catch { }
            return;
        }

        _isHiddenToTray = true;
        Hide();
    }

    /// <summary>托盘点击或菜单唤起：一键把副屏监视器拉回前台。</summary>
    public void BringToFrontSafe()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(BringToFrontSafe);
            return;
        }

        var wasHidden = _isHiddenToTray;
        _isHiddenToTray = false;

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        if (!Visible)
        {
            Show();
        }

        var target = DisplayService.ResolveTargetDisplay(_pendingConfig.TargetDisplayId, fallbackToPrimary: true);
        if (target is not null)
        {
            var (x, y, w, h) = GetTargetBounds(target, _pendingConfig.DisplayMode);
            var isBottom = string.Equals(_pendingConfig.WindowLayer, "bottom", StringComparison.OrdinalIgnoreCase);
            var zOrder = isBottom
                ? HWND_BOTTOM
                : (_pendingConfig.WindowLayer == "topmost" ? HWND_TOPMOST : HWND_TOP);
            var flags = SWP_SHOWWINDOW | ((_pendingConfig.PreventFocus || isBottom) ? SWP_NOACTIVATE : 0u);
            SetWindowPos(Handle, zOrder, x, y, w, h, flags);
        }

        if (wasHidden && _lastSnapshot is not null)
        {
            PushSnapshotInternal(_lastSnapshot);
        }

        if (!_pendingConfig.PreventFocus &&
            !string.Equals(_pendingConfig.WindowLayer, "bottom", StringComparison.OrdinalIgnoreCase))
        {
            Activate();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!_applyingDisplay && IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(ApplyTargetDisplay);
        }
    }

    public void PushSnapshot(TelemetrySnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        if (_isHiddenToTray || !_webReady || IsDisposed || !IsHandleCreated) return;

        // 绝不能在 InvokeRequired 之前读取 _webView.CoreWebView2（WebView2 属性有 STA 线程亲和性）
        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => PushSnapshotInternal(snapshot));
            }
            catch
            {
                // 忽略窗体销毁瞬间的投递异常
            }
            return;
        }

        PushSnapshotInternal(snapshot);
    }

    private void PushSnapshotInternal(TelemetrySnapshot snapshot)
    {
        if (!_webReady || IsDisposed || _webView.CoreWebView2 is null) return;

        try
        {
            var payload = new
            {
                type = "telemetry",
                data = snapshot
            };
            _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch
        {
            // 忽略窗口关闭瞬间的消息发送异常
        }
    }

    private void PushConfig(AppConfig config)
    {
        if ((!_webReady && !_pageReady) || IsDisposed || _webView.CoreWebView2 is null) return;

        try
        {
            var payload = new
            {
                type = "config",
                data = config,
                displays = DisplayService.GetDisplays()
            };
            _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch
        {
            // 忽略发送异常
        }
    }

    private void OnDisplayOrPowerChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                _displayRestoreTimer.Stop();
                _displayRestoreTimer.Start();
            });
        }
        catch
        {
            // 忽略窗体关闭瞬间的投递异常
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            OnDisplayOrPowerChanged(sender, EventArgs.Empty);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
