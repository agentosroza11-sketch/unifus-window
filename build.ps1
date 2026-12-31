<#
.SYNOPSIS
    Builds, tests, and packages Unifus as portable self-contained executables for win-x64 and win-arm64 only.
.EXAMPLE
    .\build.ps1
    .\build.ps1 -Rids win-x64
    .\build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",

    [ValidateSet("win-x64", "win-arm64")]
    [string[]]$Rids = @("win-x64", "win-arm64"),

    [string]$OutputDir = "dist",

    [switch]$SkipTests,

    [switch]$NoRestore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$AppProj = Join-Path $RepoRoot "src\Unifus.App\Unifus.App.csproj"
$TestProj = Join-Path $RepoRoot "tests\Unifus.Tests\Unifus.Tests.csproj"
$DistPath = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $RepoRoot $OutputDir }
$PublishRoot = Join-Path $RepoRoot "publish"

$PlatformMap = @{
    "win-x64"   = "x64"
    "win-arm64" = "ARM64"
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " Unifus Portable Build (x64 & ARM64 Only)" -ForegroundColor Cyan
Write-Host " Configuration : $Configuration" -ForegroundColor Gray
Write-Host " Targets       : $($Rids -join ', ')" -ForegroundColor Gray
Write-Host " Output        : $DistPath" -ForegroundColor Gray
Write-Host "============================================================" -ForegroundColor Cyan

# 1. Run Unit Tests
if (-not $SkipTests) {
    Write-Host "`n[1/2] Running unit tests..." -ForegroundColor Yellow
    $testArgs = @(
        "test", $TestProj,
        "-c", $Configuration,
        "-p:UseSharedCompilation=false"
    )
    if ($NoRestore) { $testArgs += "--no-restore" }

    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }
    Write-Host "Unit tests passed." -ForegroundColor Green
}

# 2. Publish Portable Single-File Executables (x64 & ARM64 only)
New-Item -ItemType Directory -Force -Path $DistPath | Out-Null

$BuiltArtifacts = @()

foreach ($rid in $Rids) {
    $platform = $PlatformMap[$rid]
    $publishDir = Join-Path $PublishRoot $rid
    $profileName = "$rid.pubxml"

    Write-Host "`n[2/2] Publishing portable executable for $rid ($platform)..." -ForegroundColor Yellow

    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    $pubArgs = @(
        "publish", $AppProj,
        "-c", $Configuration,
        "-r", $rid,
        "-p:Platform=$platform",
        "-p:PublishProfile=$profileName",
        "-p:SelfContained=true",
        "-p:WindowsAppSDKSelfContained=true",
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:IncludeAllContentForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true",
        "-p:DebugType=none",
        "-p:DebugSymbols=false",
        "-p:UseSharedCompilation=false",
        "-o", $publishDir
    )
    if ($NoRestore) { $pubArgs += "--no-restore" }

    & dotnet @pubArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Publish failed for $rid with exit code $LASTEXITCODE."
    }

    $exeSource = Join-Path $publishDir "Unifus.exe"
    if (-not (Test-Path $exeSource)) {
        throw "Expected portable executable not found at $exeSource"
    }

    $portableExe = Join-Path $DistPath "Unifus-$rid-portable.exe"
    Copy-Item -Path $exeSource -Destination $portableExe -Force

    $sizeMb = [Math]::Round((Get-Item $portableExe).Length / 1MB, 2)
    Write-Host "Built: $portableExe ($sizeMb MB)" -ForegroundColor Green

    $BuiltArtifacts += [PSCustomObject]@{
        RID        = $rid
        Platform   = $platform
        OutputPath = $portableExe
        SizeMB     = $sizeMb
    }
}

Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host " Portable Build Complete!" -ForegroundColor Green
$BuiltArtifacts | Format-Table -AutoSize
Write-Host "============================================================" -ForegroundColor Cyan
