#!/usr/bin/env bash
# The pictures of the README (docs/images) from a throwaway MatOS with a real Docker engine, on a Docker host reached over SSH
# (never Docker Desktop on the development PC). Everything lives in a docker:dind container there, so the pictures show only the demo,
# never the other containers of that host, and one command removes it all again.
#
#   ./scripts/readme-shots.sh up      [ssh-host]   the engine (docker:dind, 3 GB at most), the images, a fresh MatOS, the tunnel
#   ./scripts/readme-shots.sh shoot   [ssh-host]   tests/e2e/readme-shots.js: setup (the first start), demo (apps, backups, files), shots
#   ./scripts/readme-shots.sh tunnel  [ssh-host]   only the tunnel again (the ports of the engine on 127.0.0.1)
#   ./scripts/readme-shots.sh down    [ssh-host]   removes the engine, its volume and its network, and ends the tunnel
#
# The host defaults to ve-docker-2 (MATOS_SHOTS_HOST). The image is ghcr.io/real-ttx/matos:nightly (MATOS_SHOTS_IMAGE): the state of dev.
# The browser reaches MatOS as http://homeserver.local:8030 (its resolver maps the name to 127.0.0.1) and the apps on their ports of this
# computer, tunnelled to the engine: 8030 MatOS, the engines (4455 MatDock, 4433 Matcad, 2300 MatIdentity, 2310 MatAi, 2525 MatSMTP, 4060 Matddns)
# and the ports of the apps (8100-8120). Nothing else may listen on those ports here.
set -euo pipefail

cmd="${1:-}"
host="${2:-${MATOS_SHOTS_HOST:-ve-docker-2}}"
image="${MATOS_SHOTS_IMAGE:-ghcr.io/real-ttx/matos:nightly}"
engine=mvshots-engine
ports="8030 4455 4433 2300 2310 2525 4060 $(seq -s ' ' 8100 8120)"
here="$(cd "$(dirname "$0")/.." && pwd)"

# the images MatOS installs on the way: loaded from the host when it has them, else pulled in the engine
images="$image ghcr.io/real-ttx/matdock:release ghcr.io/real-ttx/matsmtp:latest ghcr.io/real-ttx/matai:latest ghcr.io/real-ttx/matcad:latest
  ghcr.io/real-ttx/matcad-caddy:latest ghcr.io/real-ttx/matddns:latest ghcr.io/real-ttx/matidentity:latest ghcr.io/real-ttx/matdo:latest
  ghcr.io/real-ttx/matdrive:latest louislam/uptime-kuma:2 postgres:17"

# ends the ssh tunnels whose command line holds $1 (pkill where there is one; Git Bash on Windows has none)
stop_tunnel() {
  if command -v pkill >/dev/null 2>&1; then pkill -f "ssh -f -N .*$1" 2>/dev/null || true
  else powershell.exe -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name='ssh.exe'\" | Where-Object { \$_.CommandLine -like '*$1*' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force }" >/dev/null 2>&1 || true
  fi
}

engine_ip() { ssh "$host" "docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' $engine"; }

tunnel() {
  local ip forwards=""
  ip="$(engine_ip)"
  stop_tunnel "$ip:8030"
  for p in $ports; do forwards="$forwards -L 127.0.0.1:$p:$ip:$p"; done
  # shellcheck disable=SC2086
  ssh -f -N -o ExitOnForwardFailure=yes -o ServerAliveInterval=30 $forwards "$host"
  curl -fsS http://127.0.0.1:8030/healthz && echo
}

# the files of the volume "docs" (made by the demo in Volumes): pictures of MatOS's own wallpapers and two short letters, nothing of a real person
docs() {
  ssh "$host" bash -s -- "$engine" <<'REMOTE'
set -euo pipefail
engine="$1"
for w in coast dunes aurora; do
  docker exec "$engine" docker exec matos cat "/app/wwwroot/img/wallpapers/$w.jpg" \
    | docker exec -i "$engine" docker run -i --rm -v docs:/v alpine sh -c "mkdir -p /v/Photos && cat > /v/Photos/$w.jpg"
done
docker exec "$engine" docker run --rm -v docs:/v alpine sh -c 'mkdir -p /v/Letters /v/Scans
  echo "The summer party is on 20 June in the garden." > /v/Letters/summer-party.txt
  echo "coffee, bread, batteries" > /v/Letters/shopping-list.txt'
REMOTE
}

case "$cmd" in
  up)
    ssh "$host" bash -s -- "$engine" "$image" "$images" <<'REMOTE'
set -euo pipefail
engine="$1"; image="$2"; images="$3"
docker network inspect mvshots-net >/dev/null 2>&1 || docker network create mvshots-net >/dev/null
docker volume create mvshots-dind >/dev/null
if ! docker container inspect "$engine" >/dev/null 2>&1; then
  # only the Unix socket (no TCP port of its own), its own address pools, at most 3 GB: the other containers of the host stay untouched
  docker run -d --name "$engine" --privileged --network mvshots-net --memory 3g --memory-swap 5g -v mvshots-dind:/var/lib/docker \
    docker:27-dind dockerd --host=unix:///var/run/docker.sock --bip 10.231.255.1/24 --default-address-pool base=10.231.0.0/17,size=24 >/dev/null
fi
for i in $(seq 1 30); do docker exec "$engine" docker info >/dev/null 2>&1 && break; sleep 2; done
for i in $images; do
  # the layers from the host when it has them (no second download), then pulled in the engine all the same: only a pulled image has the digest
  # of its registry, without it MatOS takes itself (and an app) for built on this machine and Settings, Updates cannot check it
  if docker image inspect "$i" >/dev/null 2>&1; then docker save "$i" | docker exec -i "$engine" docker load -q >/dev/null; fi
  docker exec "$engine" docker pull -q "$i" >/dev/null
done
# MatOS as its release stack runs it; no --hostname: MatOS finds its own container by it and joins the network "matos".
# homeserver.local, the address of the first start, leads MatOS to the ports of the engine as it leads the browser to the tunnel.
docker exec "$engine" sh -c "docker rm -f matos >/dev/null 2>&1; docker volume rm matos-data >/dev/null 2>&1; \
  docker run -d --name matos --restart unless-stopped --add-host homeserver.local:host-gateway -p 8030:8030 -v matos-data:/data -v /var/run/docker.sock:/var/run/docker.sock $image >/dev/null"
for i in $(seq 1 30); do docker exec "$engine" wget -qO- http://127.0.0.1:8030/healthz >/dev/null 2>&1 && break; sleep 2; done
REMOTE
    tunnel
    ;;
  tunnel) tunnel ;;
  shoot)
    cd "$here/tests/e2e"
    [ -d node_modules ] || npm install --silent
    rm -f .readme-shots-state.json
    node readme-shots.js setup
    node readme-shots.js demo
    docs
    node readme-shots.js shots
    ;;
  down)
    ip="$(engine_ip 2>/dev/null || true)"
    [ -n "$ip" ] && stop_tunnel "$ip:8030"
    ssh "$host" "docker rm -f $engine >/dev/null 2>&1; docker volume rm mvshots-dind >/dev/null 2>&1; docker network rm mvshots-net >/dev/null 2>&1; echo removed"
    rm -f "$here/tests/e2e/.readme-shots-state.json"
    ;;
  *) sed -n '2,15p' "$0"; exit 2 ;;
esac
