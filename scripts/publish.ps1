param(
    [ValidateSet("fdd", "self-contained", "release")]
    [string]$Mode = "release",
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\SubScreenMonitor\SubScreenMonitor.csproj"
$releaseDir = Join-Path $repoRoot "artifacts\release"

$dotnetExe = $null
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $sdks = & $dotnetCmd.Source --list-sdks 2>$null
    if ($sdks -match "^8\.") {
        $dotnetExe = $dotnetCmd.Source
    }
}
if (-not $dotnetExe) {
    $localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $localDotnet) {
        $env:DOTNET_ROOT = Split-Path -Parent $localDotnet
        $dotnetExe = $localDotnet
    } else {
        throw "未找到 .NET 8 SDK。请先安装 .NET 8 SDK 并重试。"
    }
}

function Invoke-PublishSingleFile([string]$outDir, [bool]$isSelfContained) {
    if (Test-Path $outDir) {
        Remove-Item -Path $outDir -Recurse -Force
    }
    $scArg = if ($isSelfContained) { "true" } else { "false" }
    $compressArg = if ($isSelfContained) { "true" } else { "false" }
    Write-Host "Publishing (self-contained=$scArg, compressed=$compressArg) -> $outDir"
    & $dotnetExe publish $projectPath `
        -c Release `
        -r win-x64 `
        --self-contained $scArg `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=$compressArg `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $outDir
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
    Get-ChildItem -Path $outDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem -Path $outDir -Filter "*.xml" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
}

function Build-ReleasePair([string]$variant, [bool]$isSelfContained) {
    $stagingDir = Join-Path $repoRoot "artifacts\_staging_$variant"
    Invoke-PublishSingleFile -outDir $stagingDir -isSelfContained $isSelfContained

    $exeSrc = Join-Path $stagingDir "SubScreenMonitor.exe"
    $exeDst = Join-Path $releaseDir "SubScreenMonitor-v$Version-win-x64-$variant.exe"
    Copy-Item -Path $exeSrc -Destination $exeDst -Force

    $zipStage = Join-Path $repoRoot "artifacts\_staging_zip_$variant\SubScreenMonitor-v$Version-win-x64-$variant"
    if (Test-Path $zipStage) { Remove-Item -Path $zipStage -Recurse -Force }
    New-Item -ItemType Directory -Path $zipStage -Force | Out-Null
    Copy-Item -Path $exeSrc -Destination (Join-Path $zipStage "SubScreenMonitor.exe") -Force
    Copy-Item -Path (Join-Path $stagingDir "wwwroot") -Destination (Join-Path $zipStage "wwwroot") -Recurse -Force
    Copy-Item -Path (Join-Path $repoRoot "README.md") -Destination (Join-Path $zipStage "README.md") -Force
    Copy-Item -Path (Join-Path $repoRoot "LICENSE") -Destination (Join-Path $zipStage "LICENSE") -Force

    $zipDst = Join-Path $releaseDir "SubScreenMonitor-v$Version-win-x64-$variant.zip"
    Compress-Archive -Path "$zipStage\*" -DestinationPath $zipDst -Force

    Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $repoRoot "artifacts\_staging_zip_$variant") -Recurse -Force -ErrorAction SilentlyContinue
}

if ($Mode -eq "release") {
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    # 轻量推荐版（框架依赖，需 .NET 8 Desktop Runtime）
    Build-ReleasePair -variant "lite" -isSelfContained $false
    # 独立全量版（自包含免环境，已开启单文件压缩）
    Build-ReleasePair -variant "standalone" -isSelfContained $true

    Write-Host "=== RELEASE ARTIFACTS READY ==="
    Get-ChildItem -Path $releaseDir -File -Filter "SubScreenMonitor-v$Version-win-x64-*" | Sort-Object Name | Select-Object Name, @{Name="SizeMB"; Expression={[Math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
    exit 0
}

$outputDir = Join-Path $repoRoot "artifacts\SubScreenMonitor-win-x64-$Mode"
$selfContainedBool = ($Mode -eq "self-contained")
Invoke-PublishSingleFile -outDir $outputDir -isSelfContained $selfContainedBool

$files = Get-ChildItem -Path $outputDir -Recurse -File
$totalMb = [Math]::Round((($files | Measure-Object -Property Length -Sum).Sum) / 1MB, 2)
Write-Host "=== PUBLISH COMPLETE ==="
Write-Host "Files: $($files.Count), Total size: $totalMb MB"
