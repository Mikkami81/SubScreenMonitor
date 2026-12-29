using System.Text.Json.Serialization;

namespace SubScreenMonitor.Models;

public sealed class AppConfig
{
    /// <summary>界面语言: zh | en | ja | ko | fr | de</summary>
    public string Language { get; set; } = "zh";

    public string? TargetDisplayId { get; set; }
    public int RefreshIntervalMs { get; set; } = 1000;
    /// <summary>窗口层级: normal（普通）| bottom（常驻副屏底层）| topmost（始终置顶）</summary>
    public string WindowLayer { get; set; } = "normal";

    public bool AlwaysOnTop { get; set; } = false;
    public bool Paused { get; set; } = false;

    /// <summary>显示模式: maximized（无边框工作区最大化，保留任务栏）| fullscreen（真全屏覆盖任务栏）</summary>
    public string DisplayMode { get; set; } = "maximized";

    /// <summary>是否在任务栏和 Alt+Tab 列表中显示副屏监视器窗口（默认关闭，保持任务栏干净）。</summary>
    public bool ShowInTaskbar { get; set; } = false;

    /// <summary>启动时是否自动请求管理员权限（若拒绝提权则降级普通模式运行并关闭 ETW）。</summary>
    public bool AutoElevateOnStart { get; set; } = true;

    /// <summary>防误触锁定：开启后禁止点击副屏窗口获取焦点（WS_EX_NOACTIVATE）。</summary>
    public bool PreventFocus { get; set; } = false;

    /// <summary>用户自定义 CPU 最高睿频 (MHz)，null 表示自适应。</summary>
    public double? CpuMaxFreqMhz { get; set; }

    /// <summary>用户自定义 GPU 最高 Boost 频率 (MHz)，null 表示自动从 NVML 读取。</summary>
    public double? GpuMaxFreqMhz { get; set; }

    /// <summary>指定 NVIDIA GPU 索引，null 表示自动选取显存最大的独显。</summary>
    public int? SelectedGpuIndex { get; set; }

    public int CpuTempWarnC { get; set; } = 85;
    public int GpuTempWarnC { get; set; } = 78;

    /// <summary>CPU 温度/功耗来源: none | lhm | hwinfo</summary>
    public string CpuSensorMode { get; set; } = "none";

    /// <summary>是否启用无注入 ETW 主屏游戏帧率监控。</summary>
    public bool EnableEtwFps { get; set; } = true;

    /// <summary>内置主题 ID: obsidian | cyber | amber | aurora | daylight</summary>
    public string ThemeId { get; set; } = "obsidian";

    /// <summary>自定义色板覆写（仅保存用户修改过的字段）。</summary>
    public CustomPalette? CustomColors { get; set; }

    public WallpaperConfig Wallpaper { get; set; } = new();

    public AppConfig Clone()
    {
        return new AppConfig
        {
            Language = Language,
            TargetDisplayId = TargetDisplayId,
            RefreshIntervalMs = RefreshIntervalMs,
            WindowLayer = WindowLayer,
            AlwaysOnTop = AlwaysOnTop,
            Paused = Paused,
            DisplayMode = DisplayMode,
            ShowInTaskbar = ShowInTaskbar,
            AutoElevateOnStart = AutoElevateOnStart,
            PreventFocus = PreventFocus,
            CpuMaxFreqMhz = CpuMaxFreqMhz,
            GpuMaxFreqMhz = GpuMaxFreqMhz,
            SelectedGpuIndex = SelectedGpuIndex,
            CpuTempWarnC = CpuTempWarnC,
            GpuTempWarnC = GpuTempWarnC,
            CpuSensorMode = CpuSensorMode,
            EnableEtwFps = EnableEtwFps,
            ThemeId = ThemeId,
            CustomColors = CustomColors?.Clone(),
            Wallpaper = Wallpaper.Clone()
        };
    }

    public void Normalize()
    {
        if (Language is not ("zh" or "en" or "ja" or "ko" or "fr" or "de"))
        {
            Language = "zh";
        }

        if (RefreshIntervalMs is not (500 or 1000 or 2000))
        {
            RefreshIntervalMs = 1000;
        }

        if (DisplayMode is not ("maximized" or "fullscreen"))
        {
            DisplayMode = "maximized";
        }

        if (WindowLayer is not ("normal" or "bottom" or "topmost"))
        {
            WindowLayer = AlwaysOnTop ? "topmost" : "normal";
        }
        else if (AlwaysOnTop && WindowLayer == "normal")
        {
            // 兼容旧配置：仅当旧配置开启了 AlwaysOnTop 且未显式设置 WindowLayer 时自动升级
            WindowLayer = "topmost";
        }

        AlwaysOnTop = WindowLayer == "topmost";

        if (CpuMaxFreqMhz is <= 0) CpuMaxFreqMhz = null;
        if (GpuMaxFreqMhz is <= 0) GpuMaxFreqMhz = null;

        CpuTempWarnC = Math.Clamp(CpuTempWarnC, 50, 110);
        GpuTempWarnC = Math.Clamp(GpuTempWarnC, 50, 105);

        if (CpuSensorMode is not ("none" or "lhm" or "hwinfo"))
        {
            CpuSensorMode = "none";
        }

        if (ThemeId is not ("obsidian" or "cyber" or "amber" or "aurora" or "daylight"))
        {
            ThemeId = "obsidian";
        }

        Wallpaper ??= new WallpaperConfig();
        Wallpaper.Normalize();
    }
}

public sealed class CustomPalette
{
    public string? BgBase { get; set; }
    public string? CardBg { get; set; }
    public string? CardBorder { get; set; }
    public string? TextMain { get; set; }
    public string? TextMuted { get; set; }
    public string? CpuAccent { get; set; }
    public string? GpuAccent { get; set; }
    public string? FpsAccent { get; set; }
    public string? FreqTier1 { get; set; }
    public string? FreqTier2 { get; set; }
    public string? FreqTier3 { get; set; }
    public string? FreqTier4 { get; set; }
    public string? TempWarm { get; set; }
    public string? TempHot { get; set; }

    public CustomPalette Clone() => (CustomPalette)MemberwiseClone();
}

public sealed class WallpaperConfig
{
    /// <summary>位于 %LocalAppData%\SubScreenMonitor\wallpapers\ 下的文件名，空表示纯色模式。</summary>
    public string? FileName { get; set; }

    /// <summary>原始文件名仅用于界面展示。</summary>
    public string? DisplayName { get; set; }

    /// <summary>none | image | video | svg</summary>
    public string MediaType { get; set; } = "none";

    /// <summary>cover | contain</summary>
    public string FitMode { get; set; } = "cover";

    /// <summary>卡片不透明度 0..100</summary>
    public int CardOpacity { get; set; } = 72;

    /// <summary>卡片边框不透明度 0..100</summary>
    public int BorderOpacity { get; set; } = 45;

    /// <summary>壁纸压暗遮罩 0..85</summary>
    public int DimOpacity { get; set; } = 35;

    /// <summary>是否开启数字轻微阴影增强可读性</summary>
    public bool TextShadow { get; set; } = true;

    /// <summary>主屏游戏全屏时自动暂停视频/SVG 动画</summary>
    public bool PauseOnGame { get; set; } = true;

    [JsonIgnore]
    public bool HasWallpaper => !string.IsNullOrWhiteSpace(FileName) && MediaType is "image" or "video" or "svg";

    public WallpaperConfig Clone() => (WallpaperConfig)MemberwiseClone();

    public void Normalize()
    {
        if (MediaType is not ("none" or "image" or "video" or "svg") || string.IsNullOrWhiteSpace(FileName))
        {
            MediaType = "none";
            FileName = null;
            DisplayName = null;
        }

        if (FitMode is not ("cover" or "contain"))
        {
            FitMode = "cover";
        }

        CardOpacity = Math.Clamp(CardOpacity, 0, 100);
        BorderOpacity = Math.Clamp(BorderOpacity, 0, 100);
        DimOpacity = Math.Clamp(DimOpacity, 0, 85);
    }
}
