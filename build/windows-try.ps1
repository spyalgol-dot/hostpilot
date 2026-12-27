# Installs the packaged HostPilot on this (throwaway) Windows computer, checks that it starts and answers, updates it
# while it runs, and takes it off again. For the build on GitHub.
$ErrorActionPreference = 'Stop'
$setup = Join-Path (Split-Path -Parent $PSScriptRoot) 'publish\HostPilot-Setup.exe'
$usual = "$env:LOCALAPPDATA\Programs\HostPilot"
$data = "$env:LOCALAPPDATA\HostPilot"
$crash = Join-Path ([IO.Path]::GetTempPath()) 'HostPilot-crash.txt'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\HostPilot'

function Until([string]$what, [int]$seconds, [scriptblock]$test) {
    for ($i = 0; $i -lt $seconds; $i++) {
        try { if (& $test) { Write-Host "ok: $what"; return } } catch { }
        Start-Sleep 1
    }
    if (Test-Path $crash) { Get-Content $crash | Select-Object -First 40 }
    Get-Process HostPilot -ErrorAction SilentlyContinue | Format-List Id, Path, MainWindowTitle, StartTime | Out-String | Write-Host
    throw "Waited too long: $what"
}
function Check([string]$what, [bool]$yes) { if ($yes) { Write-Host "ok: $what" } else { throw "Wrong: $what" } }
function Install([string]$to) {
    # Not Start-Process -Wait: that would also wait for the HostPilot the installer starts.
    $p = if ($to) { Start-Process $setup "/S /D=$to" -PassThru } else { Start-Process $setup '/S' -PassThru }
    if (-not $p.WaitForExit(180000)) { throw 'The installer is still busy after three minutes.' }
    if ($p.ExitCode -ne 0) { throw "The installer ended with $($p.ExitCode)." }
}
function Uninstall([string]$from) {
    Start-Process "$from\Uninstall.exe" '/S'
    Until "$from is gone" 60 { -not (Test-Path $from) }
    Check 'nothing left in the list of installed apps' (-not (Test-Path $key))
    Check 'HostPilot is closed' (-not (Get-Process HostPilot -ErrorAction SilentlyContinue))
}
function Get-Pid { (Get-Process HostPilot -ErrorAction SilentlyContinue | Select-Object -First 1).Id }
function Answers { (Invoke-RestMethod http://127.0.0.1:8765/api/system -TimeoutSec 5).version }

Install
Check 'the program is in its folder' (Test-Path "$usual\HostPilot.exe")
Check 'it has a Start menu entry' (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\HostPilot.lnk")
Until 'it starts by itself and answers' 60 { Answers }
Check 'the page is there' ((Invoke-WebRequest http://127.0.0.1:8765/ -UseBasicParsing).Content -match 'app\.js')
Start-Sleep 8
Check 'it keeps running with its window open' ((Get-Process HostPilot).Count -eq 1 -and -not (Test-Path $crash))

$before = Get-Pid
Install
Until 'an update closes it and starts the new one' 60 { $now = Get-Pid; $now -and $now -ne $before -and (Answers) }

New-Item -ItemType Directory -Force "$data\servers\mine" | Out-Null
Set-Content "$data\servers\mine\world.txt" 'a world'
Uninstall $usual
Check 'servers stay' (Test-Path "$data\servers\mine\world.txt")

# In a folder that already holds something else.
$other = Join-Path ([IO.Path]::GetTempPath()) 'My games'
New-Item -ItemType Directory -Force $other | Out-Null
Set-Content "$other\keep.txt" 'not HostPilot'
Install $other
Check 'it makes a folder of its own there' (Test-Path "$other\HostPilot\HostPilot.exe")
Until 'it starts from there' 60 { Answers }
Install
Check 'an update stays in that folder' (-not (Test-Path $usual))
Until 'and starts again' 60 { Answers }
Uninstall "$other\HostPilot"
Check 'the other files are still there' (Test-Path "$other\keep.txt")

# The folder with the servers is never the program's folder.
Install $data
Check 'the servers keep their folder to themselves' ((Test-Path "$usual\HostPilot.exe") -and -not (Test-Path "$data\HostPilot.exe"))
Uninstall $usual
Check 'servers stay' (Test-Path "$data\servers\mine\world.txt")
