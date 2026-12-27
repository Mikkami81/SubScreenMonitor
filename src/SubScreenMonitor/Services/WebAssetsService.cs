using System.Reflection;

namespace SubScreenMonitor.Services;

/// <summary>
/// 解析前端 wwwroot 静态资源目录：
/// 1. 若可执行文件同级存在 wwwroot\index.html（开发目录或便携 ZIP），直接使用；
/// 2. 否则自动将 exe 内嵌的 wwwroot 资源释放到 %LocalAppData%\SubScreenMonitor\app-assets\<version>\，
///    使单个 SubScreenMonitor.exe 具备零外部目录依赖的真·单文件运行能力。
/// </summary>
public static class WebAssetsService
{
    private const string ResourcePrefix = "wwwroot/";

    public static string EnsureWwwRootDirectory(string dataDirectory)
    {
        var adjacent = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (File.Exists(Path.Combine(adjacent, "index.html")))
        {
            return adjacent;
        }

        var assembly = Assembly.GetExecutingAssembly();
        var version = assembly.GetName().Version?.ToString() ?? "1.0.0";
        var targetRoot = Path.Combine(dataDirectory, "app-assets", version);

        // 若目标版本已完整释放，直接复用（避免每次启动重复写盘）
        var markerFile = Path.Combine(targetRoot, ".ready");
        if (File.Exists(markerFile) && File.Exists(Path.Combine(targetRoot, "index.html")))
        {
            return targetRoot;
        }

        Directory.CreateDirectory(targetRoot);

        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = resourceName[ResourcePrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            var destPath = Path.Combine(targetRoot, relative);
            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null) continue;
            using var file = File.Create(destPath);
            stream.CopyTo(file);
        }

        try { File.WriteAllText(markerFile, version); } catch { }
        return targetRoot;
    }
}
