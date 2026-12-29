using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SubScreenMonitor.Models;
using SubScreenMonitor.Services;

namespace SubScreenMonitor.UI;

public sealed class SettingsForm : Form
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConfigService _configService;
    private readonly CoreWebView2Environment? _sharedEnv;
    private readonly Action<AppConfig> _onConfigChanged;
    private readonly Func<object> _getRuntimeStatus;
    private readonly Action _onRestartElevated;
    private readonly WebView2 _webView;
    private bool _webReady;

    public SettingsForm(
        ConfigService configService,
        CoreWebView2Environment? sharedEnv,
        Action<AppConfig> onConfigChanged,
        Func<object> getRuntimeStatus,
        Action onRestartElevated)
    {
        _configService = configService;
        _sharedEnv = sharedEnv;
        _onConfigChanged = onConfigChanged;
        _getRuntimeStatus = getRuntimeStatus;
        _onRestartElevated = onRestartElevated;

        Text = LocalizationService.GetTrayText(configService.Current.Language).SettingsWindowTitle;
        Size = new Size(760, 740);
        MinimumSize = new Size(640, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(11, 14, 20);
        ShowInTaskbar = true;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(11, 14, 20)
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            var env = _sharedEnv ?? await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _configService.WebView2DataDirectory);

            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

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
                PushInitState();
            };

            core.Navigate("https://app.local/settings.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"设置窗口加载失败：{ex.Message}", "副屏监视器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    public void RefreshState()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(RefreshState); } catch { }
            return;
        }
        if (!_webReady || _webView.CoreWebView2 is null) return;
        PushInitState();
    }

    private void PushInitState()
    {
        if (!_webReady || IsDisposed || _webView.CoreWebView2 is null) return;

        var payload = new
        {
            type = "init",
            config = _configService.Current,
            displays = DisplayService.GetDisplays(),
            gpus = NvmlGpuCollector.GetAvailableGpus(),
            autoStart = AutoStartService.GetStatus(),
            runtimeStatus = _getRuntimeStatus()
        };
        _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private void PushRuntimeStatus()
    {
        if (!_webReady || IsDisposed || _webView.CoreWebView2 is null) return;

        var payload = new
        {
            type = "runtimeStatus",
            runtimeStatus = _getRuntimeStatus()
        };
        _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp)) return;

            switch (typeProp.GetString())
            {
                case "ready":
                    PushInitState();
                    break;

                case "updateConfig":
                    if (doc.RootElement.TryGetProperty("config", out var cfgEl))
                    {
                        var next = JsonSerializer.Deserialize<AppConfig>(cfgEl.GetRawText(), JsonOptions);
                        if (next is not null)
                        {
                            var prev = _configService.Current;
                            var engineChanged =
                                !string.Equals(prev.CpuSensorMode, next.CpuSensorMode, StringComparison.OrdinalIgnoreCase) ||
                                prev.EnableEtwFps != next.EnableEtwFps;
                            var saved = _configService.Update(next);
                            Text = LocalizationService.GetTrayText(saved.Language).SettingsWindowTitle;
                            _onConfigChanged(saved);
                            if (engineChanged)
                            {
                                PushRuntimeStatus();
                                _ = Task.Delay(500).ContinueWith(_ =>
                                {
                                    if (!IsDisposed && IsHandleCreated)
                                    {
                                        try { BeginInvoke(PushRuntimeStatus); } catch { }
                                    }
                                });
                            }
                        }
                    }
                    break;

                case "pickWallpaper":
                    HandlePickWallpaper();
                    break;

                case "clearWallpaper":
                    HandleClearWallpaper();
                    break;

                case "restartElevated":
                    _onRestartElevated();
                    break;

                case "setAutoStart":
                    HandleSetAutoStart(doc.RootElement);
                    break;

                case "exportTheme":
                    HandleExportTheme();
                    break;

                case "importTheme":
                    HandleImportTheme();
                    break;
            }
        }
        catch
        {
            // 忽略异常消息
        }
    }

    private void HandlePickWallpaper()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择副屏壁纸（图片 / 循环视频 / SVG 动画）",
            Filter = "支持的壁纸格式|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm;*.svg|静态图片|*.png;*.jpg;*.jpeg;*.webp|循环视频|*.mp4;*.webm|SVG 矢量动画|*.svg",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var imported = _configService.ImportWallpaper(dialog.FileName);
        if (imported is null)
        {
            MessageBox.Show("不支持的壁纸文件格式。", "副屏监视器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var cfg = _configService.Current;
        cfg.Wallpaper.FileName = imported.Value.FileName;
        cfg.Wallpaper.DisplayName = imported.Value.DisplayName;
        cfg.Wallpaper.MediaType = imported.Value.MediaType;
        var saved = _configService.Update(cfg);
        _onConfigChanged(saved);
        PushInitState();
    }

    private void HandleClearWallpaper()
    {
        var cfg = _configService.Current;
        cfg.Wallpaper.FileName = null;
        cfg.Wallpaper.DisplayName = null;
        cfg.Wallpaper.MediaType = "none";
        var saved = _configService.Update(cfg);
        _configService.CleanupOldWallpapers(null);
        _onConfigChanged(saved);
        PushInitState();
    }

    private void HandleSetAutoStart(JsonElement root)
    {
        var enabled = root.TryGetProperty("enabled", out var enEl) && enEl.GetBoolean();
        var runElevated = root.TryGetProperty("runElevated", out var elEl) && elEl.GetBoolean();

        var (ok, message) = enabled
            ? AutoStartService.Enable(runElevated)
            : AutoStartService.Disable();

        var payload = new
        {
            type = "autoStartResult",
            ok,
            message,
            autoStart = AutoStartService.GetStatus()
        };
        _webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private void HandleExportTheme()
    {
        var cfg = _configService.Current;
        using var dialog = new SaveFileDialog
        {
            Title = "导出配色方案",
            Filter = "JSON 配色文件|*.json",
            FileName = $"subscreen-theme-{cfg.ThemeId}.json",
            DefaultExt = "json"
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var exportData = new ThemePresetFile
            {
                ThemeId = cfg.ThemeId,
                CustomColors = cfg.CustomColors
            };
            var json = JsonSerializer.Serialize(exportData, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            File.WriteAllText(dialog.FileName, json);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出配色失败：{ex.Message}", "副屏监视器", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void HandleImportTheme()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "导入配色方案",
            Filter = "JSON 配色文件|*.json",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var json = File.ReadAllText(dialog.FileName);
            var parsed = JsonSerializer.Deserialize<ThemePresetFile>(json, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.ThemeId))
            {
                MessageBox.Show("配色文件格式无效。", "副屏监视器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var cfg = _configService.Current;
            cfg.ThemeId = parsed.ThemeId;
            cfg.CustomColors = parsed.CustomColors;
            var saved = _configService.Update(cfg);
            _onConfigChanged(saved);
            PushInitState();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入配色失败：{ex.Message}", "副屏监视器", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private sealed class ThemePresetFile
    {
        public string ThemeId { get; set; } = "obsidian";
        public CustomPalette? CustomColors { get; set; }
    }
}
