<#
.SYNOPSIS
  Builds QuickShot: runs the tests, publishes a self-contained single-file exe and compiles the installer.
.EXAMPLE
  .\build.ps1                      # version 1.1.0
  .\build.ps1 -Version 1.1.0 -Iscc "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
#>
param(
    [string]$Version = "1.1.0",
    [string]$Iscc = "E:\tools\InnoSetup7\ISCC.exe",
    [switch]$SkipTests
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$appOut = Join-Path $artifacts "app"

if (-not $SkipTests) {
    dotnet test "$root\tests\QuickShot.Tests\QuickShot.Tests.csproj" -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
}

if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
dotnet publish "$root\src\QuickShot\QuickShot.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:Version=$Version -o $appOut
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

if (-not (Test-Path $Iscc)) { throw "Inno Setup compiler not found at $Iscc (pass -Iscc)" }
& $Iscc "/DAppVersion=$Version" "/DSourceDir=$appOut" "$root\installer\QuickShot.iss"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }

Get-ChildItem "$artifacts\installer" | Format-Table Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
