# Getting HostPilot to more people

Everything here is ready to use, and each step waits for the owner of the project: none of it happens by itself.

## The website and invite links

`site/` is a small website: what HostPilot does, and `invite.html`, the page behind an invite link. It needs no server.

1. On GitHub: **Settings > Pages > Source: GitHub Actions**.
2. **Actions > site > Run workflow**. After that it updates by itself when `site/` changes on `main`.

HostPilot looks for the page and shows **Copy a link** in "Invite a friend" once it's there. An invite link holds the whole
invite after the `#`. Browsers don't send that part to a website, so the site never sees who is invited where. The page has
its own words and only fills in names, addresses and keys, so a link can't make it say something else.

## winget

`.\build\winget.ps1 -Version 0.13.0` writes the three files for a release that's already published. To hand them in, fork
[microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs), put them in `manifests/p/Playstix/HostPilot/<version>/` and
open a pull request. Microsoft asks for a contributor agreement the first time. `License` says "Freeware" until the project
has a licence (`-License` changes it).

## A signed installer

Unsigned, Windows shows "Windows protected your PC" on a fresh download. The free way to sign is
[SignPath Foundation](https://signpath.org), which only takes projects with an open-source licence. Choosing a licence decides
what others may do with the code, and it's hard to take back.

## Microsoft Store

An `.exe` in the Store has to be signed first. The other way in is an MSIX package, which Microsoft signs, but such an app
sees its data folder in another place, so servers made with the normal installer wouldn't show up. Signing comes first.
