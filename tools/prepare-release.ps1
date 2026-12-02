<#
.SYNOPSIS
  Collects the files to attach to a GitHub Release into artifacts\release.
.DESCRIPTION
  Run after build.ps1. Produces:
    BatteryMonitor-Setup-<version>-x64.exe   the versioned installer
    BatteryMonitor-Setup.exe                 same file, fixed name, so the README can link to
                                             releases/latest/download/BatteryMonitor-Setup.exe
    SHA256SUMS.txt                           checksums (sha256sum format) for both
  When -Tag is given it must equal "v<version from the csproj>", so a mistyped tag can't
  publish an installer with a different version inside.
.EXAMPLE
  ./tools/prepare-release.ps1 -Tag v2.0.1
#>
param([string] $Tag)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\BatteryMonitor\BatteryMonitor.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

if ($Tag -and $Tag -ne "v$version") {
    throw "Tag '$Tag' does not match the project version 'v$version'. Update <Version> in BatteryMonitor.csproj or fix the tag."
}

$installer = Join-Path $root "artifacts\installer\BatteryMonitor-Setup-$version-x64.exe"
if (-not (Test-Path $installer)) { throw "Installer not found: $installer (run ./build.ps1 first)" }

$out = Join-Path $root 'artifacts\release'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory $out | Out-Null

$versioned = Join-Path $out (Split-Path $installer -Leaf)
$stable = Join-Path $out 'BatteryMonitor-Setup.exe'
Copy-Item $installer $versioned
Copy-Item $installer $stable

# "<hash> *<file>" is the format `sha256sum -c` expects (the * marks binary mode).
$sums = foreach ($file in $versioned, $stable) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash *$(Split-Path $file -Leaf)"
}
# Plain ASCII, LF endings: no BOM or CRLF to trip up sha256sum on other systems.
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), [Text.Encoding]::ASCII)

Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
