using System.Text.Json;
using SubScreenMonitor.Models;

namespace SubScreenMonitor.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _lock = new();
    private AppConfig _current = new();

    public string DataDirectory { get; }
    public string ConfigPath { get; }
    public string WallpapersDirectory { get; }
    public string WebView2DataDirectory { get; }

    public ConfigService()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SubScreenMonitor");
        ConfigPath = Path.Combine(DataDirectory, "config.json");
        WallpapersDirectory = Path.Combine(DataDirectory, "wallpapers");
        WebView2DataDirectory = Path.Combine(DataDirectory, "WebView2");

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(WallpapersDirectory);
        Directory.CreateDirectory(WebView2DataDirectory);
    }

    public AppConfig Current
    {
        get
        {
            lock (_lock)
            {
                return _current.Clone();
            }
        }
    }

    public AppConfig Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                    if (parsed is not null)
                    {
                        parsed.Normalize();
                        // 若壁纸文件已被外部删除，自动回退纯色模式
                        if (parsed.Wallpaper.HasWallpaper)
                        {
                            var fullPath = Path.Combine(WallpapersDirectory, parsed.Wallpaper.FileName!);
                            if (!File.Exists(fullPath))
                            {
                                parsed.Wallpaper.FileName = null;
                                parsed.Wallpaper.DisplayName = null;
                                parsed.Wallpaper.MediaType = "none";
                            }
                        }

                        _current = parsed;
                        return _current.Clone();
                    }
                }
            }
            catch
            {
                // 配置文件损坏时回退默认值
            }

            _current = new AppConfig();
            SaveInternal(_current);
            return _current.Clone();
        }
    }

    public AppConfig Update(AppConfig next)
    {
        next.Normalize();
        lock (_lock)
        {
            _current = next.Clone();
            SaveInternal(_current);
            return _current.Clone();
        }
    }

    public (string FileName, string DisplayName, string MediaType)? ImportWallpaper(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        var mediaType = ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" => "image",
            ".mp4" or ".webm" => "video",
            ".svg" => "svg",
            _ => null
        };

        if (mediaType is null)
        {
            return null;
        }

        Directory.CreateDirectory(WallpapersDirectory);
        var fileName = $"wp_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{ext}";
        var destPath = Path.Combine(WallpapersDirectory, fileName);
        File.Copy(sourcePath, destPath, overwrite: true);

        // 顺手清理旧壁纸文件，避免反复换图堆积磁盘空间
        CleanupOldWallpapers(fileName);

        return (fileName, Path.GetFileName(sourcePath), mediaType);
    }

    public void CleanupOldWallpapers(string? keepFileName)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(WallpapersDirectory))
            {
                var name = Path.GetFileName(file);
                if (!string.Equals(name, keepFileName, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(file); } catch { /* 正在播放的文件可能被锁定，忽略即可 */ }
                }
            }
        }
        catch
        {
            // 忽略目录清理失败
        }
    }

    private void SaveInternal(AppConfig config)
    {
        var tempPath = ConfigPath + ".tmp";
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigPath, overwrite: true);
    }
}
