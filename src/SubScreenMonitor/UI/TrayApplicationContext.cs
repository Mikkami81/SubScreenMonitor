using System.Drawing.Drawing2D;
using SubScreenMonitor.Models;
using SubScreenMonitor.Services;

namespace SubScreenMonitor.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly ConfigService _configService;
    private readonly TelemetryCoordinator _coordinator;
    private readonly DashboardForm _dashboardForm;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private SettingsForm? _settingsForm;

    public TrayApplicationContext(ConfigService configService, bool guiSmokeTest = false, bool forceDisableEtw = false)
    {
        _configService = configService;
        var initialConfig = _configService.Current;

        _trayIcon = CreateTrayIcon();
        _dashboardForm = new DashboardForm(_configService, _trayIcon);
        _dashboardForm.SettingsRequested += OpenSettings;
        _dashboardForm.HideRequested += () => _dashboardForm.HideToTray();
        _dashboardForm.CloseRequested += ExitThread;
        _coordinator = new TelemetryCoordinator(initialConfig, forceDisableEtw);
        _coordinator.ApplySettings(initialConfig);
        _coordinator.SnapshotReady += snapshot => _dashboardForm.PushSnapshot(snapshot);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "副屏硬件监视器",
            Visible = !guiSmokeTest,
            ContextMenuStrip = BuildContextMenu()
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _dashboardForm.BringToFrontSafe();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettings();

        _dashboardForm.Show();
        _coordinator.Start();

        if (guiSmokeTest)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var timer = new System.Windows.Forms.Timer { Interval = 200 };
            timer.Tick += (_, _) =>
            {
                var ack = _dashboardForm.TelemetryAckCount;
                if (ack >= 3 || sw.Elapsed.TotalSeconds >= 10)
                {
                    timer.Stop();
                    timer.Dispose();
                    sw.Stop();
                    GuiSmokeAckCount = ack;
                    GuiSmokeElapsedMs = sw.ElapsedMilliseconds;
                    ExitThread();
                }
            };
            timer.Start();
        }
    }

    public int GuiSmokeAckCount { get; private set; }
    public long GuiSmokeElapsedMs { get; private set; }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) => RebuildMenuItems(menu);
        RebuildMenuItems(menu);
        return menu;
    }

    private void RebuildMenuItems(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var cfg = _configService.Current;
        var tr = LocalizationService.GetTrayText(cfg.Language);

        var titleItem = new ToolStripMenuItem(tr.AppTitle) { Enabled = false };
        menu.Items.Add(titleItem);

        var showFrontItem = new ToolStripMenuItem(tr.BringToFront);
        showFrontItem.Click += (_, _) => _dashboardForm.BringToFrontSafe();
        menu.Items.Add(showFrontItem);

        menu.Items.Add(new ToolStripSeparator());

        // 显示模式
        var modeMenu = new ToolStripMenuItem(tr.DisplayMode);
        var maxModeItem = new ToolStripMenuItem(tr.ModeMaximized)
        {
            Checked = !string.Equals(cfg.DisplayMode, "fullscreen", StringComparison.OrdinalIgnoreCase)
        };
        maxModeItem.Click += (_, _) => UpdateConfig(c => c.DisplayMode = "maximized");
        var fullModeItem = new ToolStripMenuItem(tr.ModeFullscreen)
        {
            Checked = string.Equals(cfg.DisplayMode, "fullscreen", StringComparison.OrdinalIgnoreCase)
        };
        fullModeItem.Click += (_, _) => UpdateConfig(c => c.DisplayMode = "fullscreen");
        modeMenu.DropDownItems.Add(maxModeItem);
        modeMenu.DropDownItems.Add(fullModeItem);
        menu.Items.Add(modeMenu);

        // 切换显示器
        var displayMenu = new ToolStripMenuItem(tr.SwitchDisplay);
        var displays = DisplayService.GetDisplays();
        var activeDisplay = DisplayService.ResolveTargetDisplay(cfg.TargetDisplayId, fallbackToPrimary: true);

        foreach (var display in displays)
        {
            var d = display;
            var item = new ToolStripMenuItem(d.DisplayLabel)
            {
                Checked = activeDisplay is not null && string.Equals(activeDisplay.Id, d.Id, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => UpdateConfig(c => c.TargetDisplayId = d.Id);
            displayMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(displayMenu);

        // 刷新间隔
        var intervalMenu = new ToolStripMenuItem(tr.RefreshInterval);
        foreach (var ms in new[] { 500, 1000, 2000 })
        {
            var interval = ms;
            var label = ms == 500 ? tr.Interval500 : ms == 1000 ? tr.Interval1000 : tr.Interval2000;
            var item = new ToolStripMenuItem(label) { Checked = cfg.RefreshIntervalMs == interval };
            item.Click += (_, _) => UpdateConfig(c => c.RefreshIntervalMs = interval);
            intervalMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(intervalMenu);

        // 窗口堆叠层级
        var layerMenu = new ToolStripMenuItem(tr.WindowLayer);
        foreach (var (code, label) in new[]
        {
            ("normal", tr.LayerNormal),
            ("bottom", tr.LayerBottom),
            ("topmost", tr.LayerTopmost)
        })
        {
            var layerCode = code;
            var item = new ToolStripMenuItem(label)
            {
                Checked = string.Equals(cfg.WindowLayer, layerCode, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => UpdateConfig(c =>
            {
                c.WindowLayer = layerCode;
                c.AlwaysOnTop = layerCode == "topmost";
            });
            layerMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(layerMenu);

        // 暂停/恢复
        var pauseItem = new ToolStripMenuItem(cfg.Paused ? tr.ResumeRefresh : tr.PauseRefresh);
        pauseItem.Click += (_, _) => UpdateConfig(c => c.Paused = !c.Paused);
        menu.Items.Add(pauseItem);

        menu.Items.Add(new ToolStripSeparator());

        var settingsItem = new ToolStripMenuItem(tr.OpenSettings);
        settingsItem.Click += (_, _) => OpenSettings();
        menu.Items.Add(settingsItem);

        if (!ElevationHelper.IsAdministrator())
        {
            var elevateItem = new ToolStripMenuItem(tr.RestartElevated);
            elevateItem.Click += (_, _) => RestartAsAdministrator();
            menu.Items.Add(elevateItem);
        }

        var exitItem = new ToolStripMenuItem(tr.Exit);
        exitItem.Click += (_, _) => ExitThread();
        menu.Items.Add(exitItem);
    }

    private void UpdateConfig(Action<AppConfig> mutator)
    {
        var cfg = _configService.Current;
        mutator(cfg);
        var saved = _configService.Update(cfg);
        ApplySavedConfig(saved);
        _settingsForm?.RefreshState();
    }

    private void ApplySavedConfig(AppConfig saved)
    {
        _coordinator.ApplySettings(saved);
        _dashboardForm.ApplyConfig(saved);
    }

    private object GetRuntimeStatus() => new
    {
        isElevated = ElevationHelper.IsAdministrator(),
        cpuSensorStatus = _coordinator.CpuSensorStatus,
        fpsStatus = _coordinator.FpsStatus
    };

    private void RestartAsAdministrator()
    {
        if (Program.TryRestartElevated("--no-elevate"))
        {
            ExitThread();
        }
    }

    private void OpenSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            _settingsForm.RefreshState();
            return;
        }

        _settingsForm = new SettingsForm(
            _configService,
            _dashboardForm.SharedEnvironment,
            ApplySavedConfig,
            GetRuntimeStatus,
            RestartAsAdministrator)
        {
            Icon = _trayIcon
        };
        _settingsForm.FormClosed += (_, _) =>
        {
            // 关闭即彻底销毁 WebView2 实例释放内存
            _settingsForm?.Dispose();
            _settingsForm = null;
        };
        _settingsForm.Show();
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(13, 16, 23));
        using var borderPen = new Pen(Color.FromArgb(56, 189, 248), 2.5f);
        using var linePen = new Pen(Color.FromArgb(52, 211, 153), 2.5f)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        g.FillRectangle(bgBrush, 3, 5, 26, 20);
        g.DrawRectangle(borderPen, 3, 5, 26, 20);

        var pts = new[]
        {
            new PointF(7, 17),
            new PointF(12, 17),
            new PointF(15, 10),
            new PointF(19, 20),
            new PointF(22, 14),
            new PointF(25, 14)
        };
        g.DrawLines(linePen, pts);

        var handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    protected override void ExitThreadCore()
    {
        _notifyIcon.Visible = false;
        _coordinator.Dispose();
        _settingsForm?.Close();
        _settingsForm?.Dispose();
        _dashboardForm.Close();
        _dashboardForm.Dispose();
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
        base.ExitThreadCore();
    }
}
