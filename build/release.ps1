#requires -Version 5.1
<#
    Publishes a HostPilot release from this PC (GitHub Actions doesn't run on this account, same as Syntrix):
      tests -> build (versioned) -> tag -> GitHub release with HostPilot-Setup.exe.
    Installed copies see the new release within 6 hours (or when "HostPilot vX" in the sidebar is clicked).
      .\build\release.ps1 -Version 0.2.0            (also rebuilds the Link mod with Gradle)
      .\build\release.ps1 -Version 0.2.0 -SkipMod   (reuse the built mod jar; Gradle is heavy while gaming)
#>
param([Parameter(Mandatory)][string]$Version, [switch]$SkipMod, [string]$Notes = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tag = "v$Version"
Set-Location $root

if (git status --porcelain) { throw 'Commit your changes first: a release is built from a clean checkout.' }
dotnet test app/HostPilot.Tests -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
& (Join-Path $PSScriptRoot 'publish.ps1') -Version $Version -SkipMod:$SkipMod

if (-not (git tag --list $tag)) { git tag $tag }
git push -q origin main
git push -q origin $tag

$jar = Get-ChildItem (Join-Path $root 'link\build\libs\hostpilot-link-*.jar') | Select-Object -First 1
$body = "Download **HostPilot-Setup.exe** and run it (no admin needed). Already installed? HostPilot offers this update by itself.`n`n$Notes"
# Through a file: Windows PowerShell mangles double quotes inside arguments to native programs.
$notesFile = Join-Path $env:TEMP "hostpilot-$tag-notes.md"
[IO.File]::WriteAllText($notesFile, $body) # UTF-8 without the BOM Set-Content adds in PowerShell 5.1
gh release create $tag (Join-Path $root 'publish\HostPilot-Setup.exe') $jar.FullName --title "HostPilot $tag" --notes-file $notesFile --generate-notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
gh release view $tag --json url -q .url
