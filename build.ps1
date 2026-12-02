<#
.SYNOPSIS
  Tests, publishes and packages Battery Monitor into an installer.
.EXAMPLE
  ./build.ps1                    # win-x64 installer in artifacts\installer
  ./build.ps1 -Runtime win-arm64
  ./build.ps1 -SkipTests -SkipInstaller
#>
param(
    [ValidateSet('win-x64', 'win-arm64')] [string] $Runtime = 'win-x64',
    [switch] $SkipTests,
    [switch] $SkipInstaller
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\BatteryMonitor\BatteryMonitor.csproj'
$publishDir = Join-Path $root "artifacts\publish\$Runtime"
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'BatteryMonitor.slnx') -c Release --nologo
    if ($LASTEXITCODE) { throw 'Tests failed' }
}

if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
# Self-contained folder (not single-file): assemblies are memory-mapped rather than
# unpacked into private memory, which roughly halves the tray-only footprint.
dotnet publish $project -c Release -r $Runtime --self-contained -p:PublishReadyToRun=true -o $publishDir --nologo
if ($LASTEXITCODE) { throw 'Publish failed' }

if ($SkipInstaller) { return }

$iscc = @(
    (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup' }

$arch = $Runtime -replace '^win-', ''
& $iscc /Q "/DAppVersion=$version" "/DPublishDir=$publishDir" "/DArch=$arch" (Join-Path $root 'installer\BatteryMonitor.iss')
if ($LASTEXITCODE) { throw 'Installer build failed' }
Get-ChildItem (Join-Path $root 'artifacts\installer') -Filter "*$version*"
