# HostPilot

**Download:** [latest release](https://github.com/spyalgol-dot/hostpilot/releases/latest) → run `HostPilot-Setup.exe` (Windows, no admin needed).
HostPilot checks for new versions itself and updates in one click; your servers keep running while it does.

Host Minecraft servers for your friends from one desktop app: create or import (from Auto-MCS) Fabric servers,
run them detached with a live console, and, with the HostPilot Link mod, see and edit every player's
inventory, ender chest, position and stats.

- `app/` .NET 8 desktop app (WPF + WebView2) with the backend built in
- `app/HostPilot/wwwroot/` the panel UI (Preact + htm, no build step)
- `link/` the server-side Fabric companion mod (`gradlew jar`, `gradlew runGameTest`)
- `build/publish.ps1` packages the app folder and `publish/HostPilot-Setup.exe` (per-user installer)

Data lives in `%LOCALAPPDATA%\HostPilot`. `HOSTPILOT_HOME` overrides it (handy for test runs).

## Releasing

Bump nothing by hand: push a tag and GitHub Actions builds, tests and publishes the installer.

```
git tag v0.2.0
git push origin v0.2.0
```
