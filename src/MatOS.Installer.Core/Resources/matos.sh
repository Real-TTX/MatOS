#!/bin/sh
# MatOS on Windows: the script inside the WSL distribution "MatOS" (docs/WINDOWS.md). The Windows installer writes it to /usr/local/sbin/matos and calls it
# as root with one action; the start task of Windows keeps the distribution running with "keepalive".
#   matos install              Docker Engine and Compose from Alpine's packages, /etc/wsl.conf (dockerd starts with the distribution)
#   matos start                starts dockerd unless it runs, and waits until it answers
#   matos keepalive            start, then stay (the task's wsl.exe keeps the distribution running) and start dockerd again when it stops
#   matos deploy <port>        the compose file of MatOS from stdin to /opt/matos; starts the container matos, creates it with the port when it is missing
#   matos ip                   the IPv4 address of eth0 (Windows 10 forwards the ports of the network there)
#   matos remove [--data]      removes the container of MatOS, with --data also its volume
#   matos version              the version of the Docker Engine
set -eu
# the boot command of WSL starts this script with almost no PATH, and dockerd finds docker-proxy through it
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin

LOG=/var/log/matos.log
COMPOSE=/opt/matos/docker-compose.yml
mkdir -p /var/log

log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') $*" >> "$LOG"; }

docker_up() { docker info >/dev/null 2>&1; }

start_docker() {
  if docker_up; then return 0; fi
  # one start at a time: the boot command and a call of the installer start together when the distribution starts, and a second dockerd would take the
  # socket of the first
  (
    flock 9
    if ! pidof dockerd >/dev/null 2>&1; then
      # a pid file left by a distribution that was stopped hard keeps dockerd from starting
      for pidfile in /var/run/docker.pid /var/run/docker/containerd/containerd.pid; do
        if [ -f "$pidfile" ] && ! kill -0 "$(cat "$pidfile")" 2>/dev/null; then rm -f "$pidfile"; fi
      done
      log "starting dockerd"
      # setsid: dockerd outlives the wsl.exe that started it
      setsid dockerd >> /var/log/dockerd.log 2>&1 < /dev/null &
    fi
  ) 9> /var/run/matos-start.lock
  i=0
  while [ "$i" -lt 90 ]; do
    if docker_up; then log "dockerd answers"; return 0; fi
    sleep 1
    i=$((i + 1))
  done
  echo "Docker did not start within 90 seconds. The last lines of /var/log/dockerd.log:" >&2
  tail -n 20 /var/log/dockerd.log >&2 || true
  return 1
}

install_docker() {
  apk add --no-cache --upgrade docker docker-cli-compose
  cat > /etc/wsl.conf <<'CONF'
# Written by the MatOS installer (docs/WINDOWS.md): dockerd starts with the distribution.
[boot]
command = /usr/local/sbin/matos start

[user]
default = root

[interop]
appendWindowsPath = false
CONF
  mkdir -p /opt/matos
  log "docker installed: $(docker --version)"
}

deploy() {
  port="${1:-8030}"
  case "$port" in
    '' | *[!0-9]*) echo "The port must be a number, not '$port'." >&2; exit 64 ;;
  esac
  mkdir -p /opt/matos
  cat > "$COMPOSE.new"
  if [ ! -s "$COMPOSE.new" ]; then
    rm -f "$COMPOSE.new"
    echo "The compose file of MatOS is missing (expected on stdin)." >&2
    exit 65
  fi
  mv "$COMPOSE.new" "$COMPOSE"
  start_docker
  if docker container inspect matos >/dev/null 2>&1; then
    # an existing MatOS keeps its container: it updates itself (docs/ARCHITECTURE.md "How MatOS updates itself")
    docker start matos >/dev/null
    log "container matos started"
  else
    MATOS_PORT="$port" docker compose -f "$COMPOSE" up -d
    log "container matos created on port $port"
  fi
}

case "${1:-}" in
  install) install_docker ;;
  start) start_docker ;;
  keepalive)
    start_docker || true
    while :; do
      sleep 30
      docker_up || start_docker || true
    done
    ;;
  deploy) deploy "${2:-}" ;;
  ip) ip -4 addr show eth0 | sed -n 's/.*inet \([0-9.]*\).*/\1/p' | head -n 1 ;;
  remove)
    start_docker
    docker rm -f matos >/dev/null 2>&1 || true
    docker network rm matos_default >/dev/null 2>&1 || true
    if [ "${2:-}" = "--data" ]; then docker volume rm matos_matos-data >/dev/null 2>&1 || true; fi
    log "container matos removed${2:+ ($2)}"
    ;;
  version) docker version --format '{{.Server.Version}}' ;;
  *)
    echo "usage: matos install | start | keepalive | deploy <port> | ip | remove [--data] | version" >&2
    exit 64
    ;;
esac
