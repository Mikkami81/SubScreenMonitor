param(
    [ValidateSet("fdd", "self-contained", "release")]
    [string]$Mode = "release",
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\SubScreenMonitor\SubScreenMonitor.csproj"
$releaseDir = Join-Path $repoRoot "artifacts\release"

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $dotnetExe = $dotnetCmd.Source
} else {
    $localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $localDotnet) {
        $env:DOTNET_ROOT = Split-Path -Parent $localDotnet
        $dotnetExe = $localDotnet
    } else {
        throw "未找到 .NET 8 SDK。请先安装 .NET 8 SDK 并重试。"
    }
}

function Invoke-PublishSingleFile([string]$outDir, [bool]$isSelfContained, [bool]$excludeWwwRoot) {
    if (Test-Path $outDir) {
        Remove-Item -Path $outDir -Recurse -Force
    }
    $scArg = if ($isSelfContained) { "true" } else { "false" }
    Write-Host "Publishing (self-contained=$scArg) -> $outDir"
    & $dotnetExe publish $projectPath `
        -c Release `
        -r win-x64 `
        --self-contained $scArg `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $outDir
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
    Get-ChildItem -Path $outDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem -Path $outDir -Filter "*.xml" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
    if ($excludeWwwRoot) {
        $w = Join-Path $outDir "wwwroot"
        if (Test-Path $w) { Remove-Item -Path $w -Recurse -Force }
    }
}

if ($Mode -eq "release") {
    if (Test-Path $releaseDir) {
        Remove-Item -Path $releaseDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    $stagingDir = Join-Path $repoRoot "artifacts\_staging_sc"
    Invoke-PublishSingleFile -outDir $stagingDir -isSelfContained $true -excludeWwwRoot $false

    $singleExeSrc = Join-Path $stagingDir "SubScreenMonitor.exe"
    $singleExeDst = Join-Path $releaseDir "SubScreenMonitor-v$Version-win-x64.exe"
    Copy-Item -Path $singleExeSrc -Destination $singleExeDst -Force

    # 打包便携 ZIP（包含单文件 exe、外置 wwwroot、README、LICENSE）
    $zipStage = Join-Path $repoRoot "artifacts\_staging_zip\SubScreenMonitor-v$Version-win-x64"
    if (Test-Path $zipStage) { Remove-Item -Path $zipStage -Recurse -Force }
    New-Item -ItemType Directory -Path $zipStage -Force | Out-Null
    Copy-Item -Path $singleExeSrc -Destination (Join-Path $zipStage "SubScreenMonitor.exe") -Force
    Copy-Item -Path (Join-Path $stagingDir "wwwroot") -Destination (Join-Path $zipStage "wwwroot") -Recurse -Force
    Copy-Item -Path (Join-Path $repoRoot "README.md") -Destination (Join-Path $zipStage "README.md") -Force
    Copy-Item -Path (Join-Path $repoRoot "LICENSE") -Destination (Join-Path $zipStage "LICENSE") -Force

    $zipDst = Join-Path $releaseDir "SubScreenMonitor-v$Version-win-x64.zip"
    Compress-Archive -Path "$zipStage\*" -DestinationPath $zipDst -Force

    Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $repoRoot "artifacts\_staging_zip") -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "=== RELEASE ARTIFACTS READY ==="
    Get-ChildItem -Path $releaseDir -File | Select-Object Name, @{Name="SizeMB"; Expression={[Math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
    exit 0
}

$outputDir = Join-Path $repoRoot "artifacts\SubScreenMonitor-win-x64-$Mode"
$selfContainedBool = ($Mode -eq "self-contained")
Invoke-PublishSingleFile -outDir $outputDir -isSelfContained $selfContainedBool -excludeWwwRoot $false

$files = Get-ChildItem -Path $outputDir -Recurse -File
$totalMb = [Math]::Round((($files | Measure-Object -Property Length -Sum).Sum) / 1MB, 2)
Write-Host "=== PUBLISH COMPLETE ==="
Write-Host "Files: $($files.Count), Total size: $totalMb MB"
