#!/bin/bash
# Installs the packaged HostPilot on this (throwaway) Linux computer the way a person would, signs in, runs a real
# lobby server, and checks that it survives a restart of HostPilot. For the build on GitHub.
set -euo pipefail
cd "$(dirname "$0")/.."

export XDG_RUNTIME_DIR=/run/user/$(id -u)
sudo loginctl enable-linger "$USER"
for _ in $(seq 20); do systemctl --user show-environment >/dev/null 2>&1 && break; sleep 0.5; done

url=http://localhost:8765
jar=$(mktemp)
call() { curl -fsS -b "$jar" -H 'X-HostPilot: 1' -H 'Content-Type: application/json' "$@"; }
until_true() { # what, seconds, command...
  local what=$1 left=$2; shift 2
  until "$@" >/dev/null 2>&1; do
    left=$((left - 1))
    if [ "$left" -le 0 ]; then echo "Waited too long: $what"; journalctl --user -u hostpilot --no-pager | tail -40; exit 1; fi
    sleep 1
  done
  echo "ok: $what"
}

HOSTPILOT_FROM=file://$PWD/publish sh build/install.sh | sed -E 's/#[A-Za-z0-9_-]+/#.../'
hostpilot=~/.local/bin/hostpilot
systemctl --user is-active hostpilot
[ "$(stat -c %a ~/.local/share/HostPilot)" = 700 ]

[ "$(curl -s -o /dev/null -w '%{http_code}' "$url/api/state")" = 401 ]
echo "ok: nobody gets in without a link"
code=$($hostpilot link | grep -o '#.*' | head -1 | cut -c2-)
curl -fsS -c "$jar" -H 'X-HostPilot: 1' -H 'Content-Type: application/json' -d "{\"code\":\"$code\"}" "$url/owner/in"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H 'X-HostPilot: 1' -H 'Content-Type: application/json' -d "{\"code\":\"$code\"}" "$url/owner/in")" = 401 ]
call "$url/api/system" | grep -q '"windows":false'
echo "ok: signed in, and the link works once"

call -d '{"game":"lobby","name":"Hub","maxPlayers":20,"port":25577}' "$url/api/games/servers" >/dev/null
server() { call "$url/api/state" | python3 -c 'import json,sys; s=json.load(sys.stdin)["servers"][0]; print(s[sys.argv[1]])' "$1"; }
until_true "the lobby is installed, with its own Java" 180 server id
id=$(server id)
call -X POST "$url/api/servers/$id/start"
running() { [ "$(server state)" = running ]; }
until_true "the lobby runs" 120 running
pid=$(pgrep -f velocity | head -1)

systemctl --user restart hostpilot
until_true "HostPilot is back after a restart, and still knows the lobby" 40 running
[ "$(pgrep -f velocity | head -1)" = "$pid" ]
echo "ok: the lobby kept running all along"

systemctl --user kill --kill-whom=main -s KILL hostpilot
sleep 1
until_true "HostPilot comes back after a crash" 40 running
[ "$(pgrep -f velocity | head -1)" = "$pid" ]

$hostpilot uninstall
if pgrep -f velocity; then echo "The lobby is still running."; exit 1; fi
[ ! -e ~/.local/lib/hostpilot ] && [ ! -e $hostpilot ] && [ -d ~/.local/share/HostPilot/servers ]
echo "ok: gone, with the servers still there"
