#!/usr/bin/env bash
# Starts the API image the way IntegrationTests/AppServer.cs starts `dotnet run`: the container shares the
# host network and inherits ASPNETCORE_URLS plus the run's configuration (the synthetic ApiKeys__* variables,
# Database__ConnectionString, and the other documented Prefix__* options the tests set). the staging workflow and the
# local command in DEPLOYMENT.md §5 set APP_SERVER_COMMAND to this script so the integration
# tier reaches the image.
#
# Usage: bash scripts/run-app-image.sh <image>
#
# AppServer launches the command through /bin/sh -c (cmd.exe on Windows) after putting those variables in the
# process environment. They are forwarded with `docker run -e NAME` (the name only), so their values never
# appear on the docker command line or in this script's output. --network host makes the port AppServer chose
# reachable on the host's loopback; with it, the image reaches the job's Postgres at localhost. ASPNETCORE_URLS
# must bind 127.0.0.1, localhost or [::1], because host networking would otherwise expose every interface.
# Only the prefixes in ALLOWED_CONFIG_SECTIONS are forwarded, not every X__y variable. That list is every
# bound options section in the app plus Logging (the host section the tests raise). AllowedHosts is forwarded
# too, as the bare name rather than a Section__Key prefix, because a keyless API outside Development needs it.
# A new bound section must be added here in the same PR; scripts/tests/run-app-image.test.sh fails when one is missing.
#
# Each run uses a deterministic container name (run-app-image-<pid>-<random>, or RUN_APP_IMAGE_NAME) and the
# label dev.wheel-strategy-dashboard.run-app-image=1. A trap on EXIT/INT/TERM runs `docker stop` and `docker rm -f` on that
# name. `docker run` is started in the background and waited on, so a TERM or INT sent to this PID runs the
# trap at once (bash otherwise defers a trap until a foreground child exits). Before `docker run`, the script
# also removes a leftover with the same name and every container that still carries the label (a previous run
# left behind). AppServer.DisposeAsync SIGKILLs the process tree; SIGKILL cannot be trapped, and the docker
# CLI does not proxy it to the container, so --rm never runs for that case. The next invocation's labelled
# sweep is how those leftovers are removed. A caller can do the same sweep by hand (GNU xargs -r skips the
# call when the list is empty):
#   docker ps -aq --filter label=dev.wheel-strategy-dashboard.run-app-image | xargs -r docker rm -f
# The script does not exec docker, so the trap can run. Needs bash 4.2+ ([[ -v ]], mapfile).
set -euo pipefail

image="${1:?usage: scripts/run-app-image.sh <image>}"
if [ "$#" -ne 1 ]; then
  echo "run-app-image.sh: unexpected arguments; usage: scripts/run-app-image.sh <image>" >&2
  exit 2
fi

if [ -z "${ASPNETCORE_URLS:-}" ]; then
  echo "run-app-image.sh: ASPNETCORE_URLS is unset; AppServer.cs must hand the loopback URL it chose." >&2
  exit 1
fi

# Every URL must bind only a loopback host. Do not print the value.
loopback_urls() {
  local urls="$1" url rest host
  while [ -n "$urls" ]; do
    url="${urls%%;*}"
    if [ "$urls" = "$url" ]; then
      urls=
    else
      urls="${urls#*;}"
    fi
    url="${url#"${url%%[![:space:]]*}"}"
    url="${url%"${url##*[![:space:]]}"}"
    [ -n "$url" ] || return 1
    case "$url" in
      http://*|https://*) rest="${url#*://}" ;;
      *) return 1 ;;
    esac
    if [[ "$rest" == \[* ]]; then
      host="${rest#\[}"
      case "$host" in
        *]*) host="${host%%]*}" ;;
        *) return 1 ;;
      esac
    else
      host="${rest%%[:/]*}"
    fi
    case "$host" in
      127.0.0.1|::1) ;;
      *)
        if [ "$(printf '%s' "$host" | tr '[:upper:]' '[:lower:]')" != localhost ]; then
          return 1
        fi
        ;;
    esac
  done
  return 0
}

if ! loopback_urls "$ASPNETCORE_URLS"; then
  echo "run-app-image.sh: ASPNETCORE_URLS must bind 127.0.0.1, localhost or [::1]; --network host would otherwise expose every interface." >&2
  exit 1
fi

# Bound options sections (AddOptions / GetSection / BindConfiguration) plus Logging. Keep in C locale order.
# A new bound section must be added here in the same PR.
ALLOWED_CONFIG_SECTIONS=(
  AllowedHosts
  Alpaca
  ApiKeys
  Backtest
  Cors
  Database
  History
  Logging
  ScanRetention
  Scanner
  SyntheticMarket
)

allowed_config_name() {
  local name="$1" section
  for section in "${ALLOWED_CONFIG_SECTIONS[@]}"; do
    case "$name" in
      "${section}"__*) return 0 ;;
    esac
    # AllowedHosts is one value, not Section__Key. The other sections stay prefixes.
    if [ "$section" = AllowedHosts ] && [ "$name" = AllowedHosts ]; then
      return 0
    fi
  done
  return 1
}

# Names only, never values. Always-forward first, then the documented config prefixes in C locale order.
forward=(ASPNETCORE_URLS)
for name in DOTNET_ENVIRONMENT ASPNETCORE_ENVIRONMENT; do
  if [[ -v $name ]]; then
    forward+=("$name")
  fi
done

prefixes=()
while IFS= read -r name; do
  [ -n "$name" ] || continue
  if allowed_config_name "$name"; then
    prefixes+=("$name")
  fi
done < <(compgen -e)

if [ "${#prefixes[@]}" -gt 0 ]; then
  mapfile -t prefixes < <(printf '%s\n' "${prefixes[@]}" | LC_ALL=C sort)
  forward+=("${prefixes[@]}")
fi

docker_e=()
for name in "${forward[@]}"; do
  docker_e+=(-e "$name")
done

# Name and label so a leftover can be found after SIGKILL. RUN_APP_IMAGE_NAME overrides the generated name.
CONTAINER_PREFIX=run-app-image
CONTAINER_LABEL_KEY=dev.wheel-strategy-dashboard.run-app-image
CONTAINER_LABEL="${CONTAINER_LABEL_KEY}=1"
if [[ -v RUN_APP_IMAGE_NAME ]]; then
  container_name="$RUN_APP_IMAGE_NAME"
  if [[ ! "$container_name" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]*$ ]]; then
    echo "run-app-image.sh: RUN_APP_IMAGE_NAME must be a Docker container name ([A-Za-z0-9][A-Za-z0-9_.-]*)." >&2
    exit 2
  fi
else
  container_name="${CONTAINER_PREFIX}-$$-${RANDOM}"
fi

remove_container() {
  local name="$1"
  docker stop -- "$name" >/dev/null 2>&1 || true
  docker rm -f -- "$name" >/dev/null 2>&1 || true
}

# Pre-run: drop a stale container with this name, then every leftover that still carries the label
# (including a previous SIGKILL, whose name used a different suffix).
remove_container "$container_name"
stale_ids=()
mapfile -t stale_ids < <(docker ps -aq --filter "label=${CONTAINER_LABEL_KEY}" 2>/dev/null || true)
if [ "${#stale_ids[@]}" -gt 0 ]; then
  docker rm -f -- "${stale_ids[@]}" >/dev/null 2>&1 || true
fi

# shellcheck disable=SC2329  # invoked from trap cleanup EXIT
cleanup() {
  remove_container "$container_name"
}
interrupted=0
trap cleanup EXIT
trap 'interrupted=130' INT
trap 'interrupted=143' TERM

# docker run [OPTIONS] IMAGE [COMMAND] [ARG...] — cobra/pflag treats -- as the end of flags, so
# `docker run [OPTIONS] -- IMAGE` is accepted and args[0] is the image (docker/cli container/run.go).
# Do not exec: the EXIT trap must still run on INT/TERM and a normal exit. Background the client
# and wait, so a TERM or INT to this PID is not deferred until the client exits on its own.
docker run --rm --network host --name "$container_name" --label "$CONTAINER_LABEL" "${docker_e[@]}" -- "$image" &
docker_pid=$!

# wait returns 128+signum when a trap interrupts it, but a client that exits on its own
# with a status >= 128 (for example 137) also looks like that. Re-wait only while the
# INT/TERM trap actually fired and the child is still alive (`kill -0`); otherwise
# propagate the client's status unchanged, including >= 128. Looping on status >= 128
# alone never ends: bash wait of a reaped child keeps returning that same status.
set +e
wait "$docker_pid"
docker_status=$?
if [ "$interrupted" -ne 0 ]; then
  remove_container "$container_name"
  while kill -0 "$docker_pid" 2>/dev/null; do
    wait "$docker_pid"
    docker_status=$?
  done
  set -e
  exit "$interrupted"
fi
set -e
exit "$docker_status"
