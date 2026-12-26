#requires -Version 5.1
<#
    Writes the three files the Windows Package Manager (winget) wants for a published release, into publish\winget\<version>.
    It only reads the release and writes files here. Sending them in is a separate step: see docs/PUBLISHING.md.
      .\build\winget.ps1 -Version 0.13.0
#>
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version, [string]$License = 'Freeware')
$ErrorActionPreference = 'Stop'
$id = 'Playstix.HostPilot'
$repo = 'spyalgol-dot/hostpilot'
$release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/tags/v$Version" -Headers @{ Accept = 'application/vnd.github+json' }
$asset = $release.assets | Where-Object name -eq 'HostPilot-Setup.exe' | Select-Object -First 1
if (-not $asset) { throw "Release v$Version has no HostPilot-Setup.exe." }
if ($asset.digest -notmatch '^sha256:([0-9a-f]{64})$') { throw 'GitHub has no SHA-256 for this installer.' }
$sha = $Matches[1].ToUpperInvariant()
$date = ([datetime]$release.published_at).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
$dir = Join-Path (Split-Path -Parent $PSScriptRoot) "publish\winget\$Version"
New-Item -ItemType Directory -Force $dir | Out-Null

$files = @{
  "$id.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.10.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.10.0
"@
  "$id.installer.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.10.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
MinimumOSVersion: 10.0.17763.0
InstallerType: nullsoft
Scope: user
UpgradeBehavior: install
ReleaseDate: $date
AppsAndFeaturesEntries:
- DisplayName: HostPilot
  Publisher: Playstix
  ProductCode: HostPilot
Installers:
- Architecture: x64
  InstallerUrl: $($asset.browser_download_url)
  InstallerSha256: $sha
ManifestType: installer
ManifestVersion: 1.10.0
"@
  "$id.locale.en-US.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.10.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: Playstix
PackageName: HostPilot
PackageUrl: https://github.com/$repo
License: $License
ShortDescription: Host Minecraft and other game servers for your friends from your own PC.
Description: |-
  Makes and runs Minecraft (Fabric, Paper, Purpur, NeoForge, Forge, Vanilla) and other game servers on your own PC, with
  mods, tested backups, a live console and an invite that walks friends through joining. Free, with no account.
Tags:
- dedicated-server
- game-server
- minecraft
- minecraft-server
- valheim
ReleaseNotesUrl: $($release.html_url)
ManifestType: defaultLocale
ManifestVersion: 1.10.0
"@
}
foreach ($f in $files.GetEnumerator()) { [IO.File]::WriteAllText((Join-Path $dir $f.Key), $f.Value.Replace("`r`n", "`n") + "`n") }
"Written to $dir. Check them with: winget validate --manifest `"$dir`""
