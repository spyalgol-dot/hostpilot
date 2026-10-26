#requires -Version 5.1
<#
    Builds HostPilot for Windows x64.
      publish\app\HostPilot.exe   the app (self-contained: no .NET install needed) with the Link mod jar inside
      publish\HostPilot-Setup.exe per-user installer (no admin): Start Menu + desktop shortcut, uninstaller
    -SkipMod reuses link\build\libs\*.jar instead of running Gradle (Gradle is heavy; skip it while gaming).
#>
param([switch]$SkipMod, [string]$Version = '0.1.0')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $SkipMod) {
    Push-Location (Join-Path $root 'link')
    & .\gradlew.bat jar --no-daemon -q
    if ($LASTEXITCODE -ne 0) { throw 'Link mod build failed' }
    Pop-Location
}
if (-not (Get-ChildItem (Join-Path $root 'link\build\libs\hostpilot-link-*.jar') -ErrorAction SilentlyContinue)) {
    throw 'No Link mod jar: run without -SkipMod once.'
}

$app = Join-Path $root 'publish\app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish (Join-Path $root 'app\HostPilot\HostPilot.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version -o $app
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$nsis = @("${env:ProgramFiles(x86)}\NSIS\makensis.exe", "$env:ProgramFiles\NSIS\makensis.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($nsis) {
    & $nsis /V2 "/DAPP_VERSION=$Version" (Join-Path $PSScriptRoot 'HostPilot.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'makensis failed' }
} else {
    Write-Warning 'NSIS not found: skipped the installer (the app folder still works on its own).'
}
Get-ChildItem (Join-Path $root 'publish') | Select-Object Name, @{n='MB';e={[math]::Round(($_ | Get-ChildItem -Recurse -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum / 1MB, 1)}}
