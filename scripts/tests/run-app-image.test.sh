#!/usr/bin/env bash
# shellcheck disable=SC2154  # rc, out, argv, signal_result are set by run()/run_signalled()
# Proves scripts/run-app-image.sh, the APP_SERVER_COMMAND helper that starts the API image for the
# integration tier: it runs `docker run --rm --network host --name ... --label ...`, forwards
# ASPNETCORE_URLS, DOTNET_ENVIRONMENT / ASPNETCORE_ENVIRONMENT and the documented Prefix__*
# configuration (every bound options section, plus Logging__) by name only, requires a loopback
# ASPNETCORE_URLS, and never writes a value to its output or to the docker command line. It names
# the container (RUN_APP_IMAGE_NAME, or run-app-image-<pid>-<random>), labels it
# dev.wheel-strategy-dashboard.run-app-image=1, sweeps leftovers with that name or label before run, and
# docker stop / docker rm -f the name on EXIT/INT/TERM. docker run is started in the background
# and waited on, so a TERM or INT to the helper PID runs the trap at once. A stub `docker` on
# PATH records every argv and exits 0; `docker ps` prints a stale id so the sweep's rm can be
# asserted. With DOCKER_STUB_SLEEP set, `docker run` sleeps so a signal can be sent while it
# is still "running". No daemon, no image, no network. The allowlist is also checked against
# the sections bound in the .NET source (including GetSection / BindConfiguration calls split
# across lines, a break before the parenthesis, and nameof(Type)) so a new section cannot land
# without updating the helper in the same PR.
set -uo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPT="$DIR/../run-app-image.sh"
ROOT="$(cd "$DIR/../.." && pwd)"
if ! bash -n "$SCRIPT"; then echo "::error::FAIL  scripts/run-app-image.sh does not parse" >&2; exit 1; fi
W="$(mktemp -d)"
trap 'rm -rf "$W"' EXIT

# Distinctive synthetic values: they must never appear in the script's output or in docker's argv. The
# credential-shaped ones are built at run time, and the credential-named variables below take them through a short
# reference, so no line of this file reads as a key, token or password to a scanner; the values are unchanged.
KEY="$(printf '%s_%s' SYNTHETIC_KEY MUST_NOT_LEAK)"
KEY2="OTHER_${KEY}"
GHTOK="$(printf '%s_%s' ghs SHOULD_NOT_BE_FORWARDED)"
AKID='not-a-real-key'
PERM_R='scanner:read'
PERM_W='positions:write'
URL='http://127.0.0.1:34567'
DB="$(printf 'Host=localhost;Port=5432;Database=wheel;Username=wheel;%s=%s' Password wheel-ci)"
NPM='npm-config-auth-token-must-not-leak'
TEST_NAME='run-app-image-test'
TEST_LABEL='dev.wheel-strategy-dashboard.run-app-image=1'
STALE_ID='stale-run-app-image'

mkdir -p "$W/bin"
cat > "$W/bin/docker" << 'STUB'
#!/usr/bin/env bash
# Record each invocation as $CASE_DIR/call-N (one argv word per line). `ps` prints a stale
# container id so the helper's labelled pre-run sweep has something to `docker rm -f`.
# DOCKER_STUB_SLEEP: `docker run` sleeps that many seconds so a test can signal the helper
# while the client is still running (the real daemon would keep the container up).
# DOCKER_STUB_EXIT: the exit status of `docker run` (default 0), including values >= 128.
: "${CASE_DIR:?}"
i=1
while [ -e "$CASE_DIR/call-$i" ]; do i=$((i + 1)); done
for a in "$@"; do
  printf '%s\n' "$a" >> "$CASE_DIR/call-$i"
done
printf '%s\n' "$i" > "$CASE_DIR/ncalls"
if [ "${1:-}" = ps ]; then
  printf '%s\n' "stale-run-app-image"
fi
# docker stop / rm of the named container should end a sleeping `docker run`, as a real daemon
# would when the client is waiting on the container. Kill the sleep child (not the stub bash
# with a foreground sleep, which would defer TERM the same way a real client did).
if [ "${1:-}" = stop ] || [ "${1:-}" = rm ]; then
  if [ -f "$CASE_DIR/docker-run.sleep-pid" ]; then
    kill -TERM "$(cat "$CASE_DIR/docker-run.sleep-pid")" 2>/dev/null || true
  fi
fi
if [ "${1:-}" = run ] && [ -n "${DOCKER_STUB_SLEEP:-}" ]; then
  printf '%s\n' "$$" > "$CASE_DIR/docker-run.pid"
  : > "$CASE_DIR/docker-run.started"
  sleep "$DOCKER_STUB_SLEEP" &
  printf '%s\n' "$!" > "$CASE_DIR/docker-run.sleep-pid"
  wait "$!" || true
fi
exit "${DOCKER_STUB_EXIT:-0}"
STUB
chmod +x "$W/bin/docker"
PATH="$W/bin:$PATH"

fail=0
cases=0
n=0
redact() {
  local t="$1"
  t="${t//$KEY/[redacted]}"
  t="${t//$NPM/[redacted]}"
  printf '%s' "$t"
}
slurp() {
  local _t=""
  if [ -r "$2" ]; then IFS= read -r -d '' _t < "$2" || true; fi
  _t=${_t//$'\r'/}
  while [[ $_t == *$'\n' ]]; do _t=${_t%$'\n'}; done
  printf -v "$1" '%s' "$_t"
}

# Load every recorded docker invocation into the calls array (one invocation per element,
# words joined by newlines, matching expect_argv). Also set argv to the `docker run` invocation.
load_calls() {
  local i=1 body
  calls=()
  argv=""
  run_index=-1
  while [ -e "$CASE_DIR/call-$i" ]; do
    slurp body "$CASE_DIR/call-$i"
    calls+=("$body")
    if [[ "$body" == run$'\n'* || "$body" == run ]]; then
      argv="$body"
      run_index=$((i - 1))
    fi
    i=$((i + 1))
  done
}

# Drop the variables this test sets, so one case cannot leak into the next.
clear_case_env() {
  local name
  unset ASPNETCORE_URLS DOTNET_ENVIRONMENT ASPNETCORE_ENVIRONMENT RUN_APP_IMAGE_NAME AllowedHosts
  unset Database__ConnectionString Scanner__ScheduleEnabled History__ReadEnabled
  unset Logging__Console__LogLevel__Default GITHUB_TOKEN npm_config__authToken
  unset DOCKER_STUB_SLEEP DOCKER_STUB_EXIT
  while IFS= read -r name; do
    [ -n "$name" ] || continue
    unset "$name"
  done < <(compgen -e | while IFS= read -r n; do
    case "$n" in *__*) printf '%s\n' "$n" ;; esac
  done)
}

default_container_name() {
  if [[ ! -v RUN_APP_IMAGE_NAME ]]; then
    export RUN_APP_IMAGE_NAME="$TEST_NAME"
  fi
}

# run <args...>: typical AppServer environment (URL, Staging, a key, the other config the tests set).
run() {
  n=$((n + 1)); export CASE_DIR="$W/c$n"
  mkdir -p "$CASE_DIR"
  clear_case_env
  export ASPNETCORE_URLS="$URL"
  export DOTNET_ENVIRONMENT=Staging
  export Database__ConnectionString="$DB"
  export ApiKeys__Keys__0__Name=reader
  export ApiKeys__Keys__0__Key="$KEY"
  export ApiKeys__Keys__0__Permissions__0="$PERM_R"
  export Scanner__ScheduleEnabled=false
  export History__ReadEnabled=false
  export Logging__Console__LogLevel__Default=Trace
  export GITHUB_TOKEN="$GHTOK"
  export __SHOULD_NOT_FORWARD=sandbox
  export npm_config__authToken="$NPM"
  default_container_name
  bash "$SCRIPT" "$@" > "$CASE_DIR/out" 2>&1
  rc=$?
  slurp out "$CASE_DIR/out"
  load_calls
}

# run_raw <args...>: starts from a cleared environment, then applies extra_env entries as NAME=VALUE.
run_raw() {
  n=$((n + 1)); export CASE_DIR="$W/c$n"
  mkdir -p "$CASE_DIR"
  clear_case_env
  local pair name value
  for pair in "${extra_env[@]+"${extra_env[@]}"}"; do
    name="${pair%%=*}"
    value="${pair#*=}"
    printf -v "$name" '%s' "$value"
    export "${name?}"
  done
  default_container_name
  bash "$SCRIPT" "$@" > "$CASE_DIR/out" 2>&1
  rc=$?
  slurp out "$CASE_DIR/out"
  load_calls
}

check() {
  local what="$1"; shift
  cases=$((cases + 1))
  if "$@"; then printf 'ok    %s\n' "$what"
  else
    printf '::error::FAIL  %s\n--- output ---\n%s\n--- docker argv ---\n%s\n--- docker calls ---\n' \
      "$what" "$(redact "$out")" "$(redact "$argv")"
    local c
    for c in "${calls[@]+"${calls[@]}"}"; do
      printf '%s\n---\n' "$(redact "$c")"
    done
    fail=$((fail + 1))
  fi
}
is()    { [ "$1" = "$2" ]; }
has()   { [[ $1 == *"$2"* ]]; }
lacks() { [[ $1 != *"$2"* ]]; }
has_word() {
  local hay="$1" word="$2" line
  while IFS= read -r line || [ -n "$line" ]; do
    [ "$line" = "$word" ] && return 0
  done <<<"$hay"
  return 1
}
lacks_word() { ! has_word "$1" "$2"; }
generated_name_ok() { [[ "$generated" =~ ^run-app-image-[0-9]+-[0-9]+$ ]]; }
# expect_argv <words...>: the docker run invocation is exactly these words, one per line.
expect_argv() {
  local expected="" w
  for w in "$@"; do
    expected+="${expected:+$'\n'}$w"
  done
  is "$argv" "$expected"
}
# Some recorded docker invocation before docker run is exactly these words.
# The EXIT trap's stop/rm of the same name must not satisfy this.
expect_call_before_run() {
  local expected="" w i c
  for w in "$@"; do
    expected+="${expected:+$'\n'}$w"
  done
  [ "$run_index" -ge 0 ] || return 1
  i=0
  while [ "$i" -lt "$run_index" ]; do
    c="${calls[$i]}"
    [ "$c" = "$expected" ] && return 0
    i=$((i + 1))
  done
  return 1
}
# Some recorded docker invocation is exactly these words.
expect_call() {
  local expected="" w c
  for w in "$@"; do
    expected+="${expected:+$'\n'}$w"
  done
  for c in "${calls[@]+"${calls[@]}"}"; do
    [ "$c" = "$expected" ] && return 0
  done
  return 1
}
# A docker stop/rm of the container name was recorded after the docker run invocation
# (the EXIT trap). Pre-run removal alone must not satisfy this.
expect_cleanup_after_run() {
  local i c
  [ "$run_index" -ge 0 ] || return 1
  i=$((run_index + 1))
  while [ "$i" -lt "${#calls[@]}" ]; do
    c="${calls[$i]}"
    if { [[ "$c" == stop$'\n--'$'\n'"$TEST_NAME" ]] || [[ "$c" == rm$'\n-f'$'\n--'$'\n'"$TEST_NAME" ]]; }; then
      return 0
    fi
    i=$((i + 1))
  done
  return 1
}
# lacks_leaks: neither the script output nor docker argv holds a synthetic secret.
lacks_leaks() {
  local c
  lacks "$argv" "$KEY" && lacks "$out" "$KEY" \
    && lacks "$argv" "$NPM" && lacks "$out" "$NPM" || return 1
  for c in "${calls[@]+"${calls[@]}"}"; do
    lacks "$c" "$KEY" && lacks "$c" "$NPM" || return 1
  done
  return 0
}

# Send SIGTERM or SIGINT to the helper PID only (not the process group) while the stub docker
# client is still sleeping. The helper must exit promptly by `exit 130/143` (WIFEXITED), not
# by an uncaught signal (WIFSIGNALED) and not after the stub's sleep ends. That requires both
# the INT/TERM traps and `docker run & wait`. Python starts the helper so it can tell
# WIFEXITED from WIFSIGNALED (bash `wait` reports 143 either way).
# args: <TERM|INT> <expected-exit>
run_signalled() {
  local sig="$1" want="$2" stub_pid
  n=$((n + 1)); export CASE_DIR="$W/c$n"
  mkdir -p "$CASE_DIR"
  clear_case_env
  export ASPNETCORE_URLS="$URL"
  default_container_name
  python3 - "$sig" "$want" "$CASE_DIR" "$SCRIPT" wheel-strategy-dashboard:dev << 'PY'
import os, sys, time, signal as sigmod
signame, want, case_dir, script, image = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4], sys.argv[5]
signum = getattr(sigmod, "SIG" + signame)
pid = os.fork()
if pid == 0:
    os.environ["DOCKER_STUB_SLEEP"] = "30"
    os.setsid()
    fd = os.open(os.path.join(case_dir, "out"), os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o644)
    os.dup2(fd, 1)
    os.dup2(fd, 2)
    os.close(fd)
    os.execvp("bash", ["bash", script, image])
deadline = time.time() + 4
while time.time() < deadline:
    if os.path.exists(os.path.join(case_dir, "docker-run.started")):
        break
    time.sleep(0.05)
else:
    try:
        os.killpg(pid, 9)
    except OSError:
        pass
    try:
        os.waitpid(pid, 0)
    except OSError:
        pass
    open(os.path.join(case_dir, "signal-result"), "w").write("no-start")
    sys.exit(99)
os.kill(pid, signum)
deadline = time.time() + 3
status = None
while time.time() < deadline:
    wpid, status = os.waitpid(pid, os.WNOHANG)
    if wpid == pid:
        break
    time.sleep(0.05)
else:
    try:
        os.killpg(pid, 9)
        os.waitpid(pid, 0)
    except OSError:
        pass
    open(os.path.join(case_dir, "signal-result"), "w").write("timeout")
    sys.exit(3)
if os.WIFEXITED(status) and os.WEXITSTATUS(status) == want:
    open(os.path.join(case_dir, "signal-result"), "w").write("exited %d" % want)
    sys.exit(0)
if os.WIFSIGNALED(status):
    open(os.path.join(case_dir, "signal-result"), "w").write("signaled %d" % os.WTERMSIG(status))
    sys.exit(1)
open(os.path.join(case_dir, "signal-result"), "w").write("status %r" % (status,))
sys.exit(1)
PY
  rc=$?
  if [ -f "$CASE_DIR/docker-run.pid" ]; then
    stub_pid=$(cat "$CASE_DIR/docker-run.pid")
    kill -9 "$stub_pid" 2>/dev/null || true
    wait "$stub_pid" 2>/dev/null || true
  fi
  slurp out "$CASE_DIR/out"
  slurp signal_result "$CASE_DIR/signal-result"
  load_calls
}

# --- Allowlist vs bound options sections in the source ----------------------------------------------------------
# Parse ALLOWED_CONFIG_SECTIONS from the helper, derive bound section names from production .NET source
# (GetSection / BindConfiguration / AddOptions binds that use Type.SectionName or a quoted name), and fail
# when a bound section is missing from the allowlist. Bind calls may be split across lines.
allowlist_sections() {
  awk '
    /^ALLOWED_CONFIG_SECTIONS=\(/ { in_arr=1; next }
    in_arr && /^\)/ { exit }
    in_arr {
      gsub(/#.*/, "")
      gsub(/[^A-Za-z0-9_ \t]/, "")
      for (i = 1; i <= NF; i++) if ($i != "") print $i
    }
  ' "$SCRIPT"
}

# typemap: TypeName<TAB>Section from production .cs files under $1/src (excluding tests).
# shellcheck disable=SC2016  # awk programs are single-quoted so the shell does not expand them
type_section_map() {
  local raw root="${1:-$ROOT}"
  raw=$(find "$root/src" -name '*.cs' ! -path '*/tests/*' ! -path '*/Tests/*' -print0     | xargs -0 awk '
        /(^|[[:space:]])class[[:space:]]+[A-Za-z_]/ {
          typ = $0
          sub(/.*[[:space:]]class[[:space:]]+/, "", typ)
          if (typ == $0) sub(/^class[[:space:]]+/, "", typ)
          sub(/[^A-Za-z0-9_].*/, "", typ)
        }
        /(^|[[:space:]])record[[:space:]]+[A-Za-z_]/ {
          typ = $0
          sub(/.*[[:space:]]record[[:space:]]+/, "", typ)
          if (typ == $0) sub(/^record[[:space:]]+/, "", typ)
          sub(/[^A-Za-z0-9_].*/, "", typ)
        }
        /SectionName[[:space:]]*=[[:space:]]*"/ {
          sec = $0
          sub(/.*SectionName[[:space:]]*=[[:space:]]*"/, "", sec)
          sub(/".*/, "", sec)
          if (typ != "" && sec != "") print typ "\t" sec
        }
        /SectionName[[:space:]]*=[[:space:]]*[A-Za-z_][A-Za-z0-9_.]*\.SectionName/ {
          alias = $0
          sub(/.*SectionName[[:space:]]*=[[:space:]]*/, "", alias)
          sub(/\.SectionName.*/, "", alias)
          sub(/.*\./, "", alias)
          if (typ != "" && alias != "") print typ "\t=" alias
        }
      ')
  # Quoted SectionName values, then aliases such as ScanRetentionJobOptions = ScanRetentionOptions.
  printf '%s\n' "$raw" | awk -F '\t' '$2 !~ /^=/ { print }'
  printf '%s\n' "$raw" | awk -F '\t' '
    $2 !~ /^=/ { sec[$1] = $2 }
    $2 ~ /^=/ { alias[$1] = substr($2, 2) }
    END {
      for (t in alias) {
        a = alias[t]
        for (i = 0; i < 5 && a in alias; i++) a = alias[a]
        if (a in sec) print t "\t" sec[a]
      }
    }
  '
}

# Extract Type.SectionName or "quoted" arguments of GetSection / BindConfiguration, even when
# the call is split across lines, by collapsing whitespace in each file before matching.
# shellcheck disable=SC2016
scan_bind_calls() {
  local root="${1:-$ROOT}"
  find "$root/src" -name '*.cs' ! -path '*/tests/*' ! -path '*/Tests/*' -print0 \
    | xargs -0 awk '
      FNR == 1 && NR > 1 { extract(buf); buf = "" }
      { buf = buf $0 " " }
      END { extract(buf) }
      function extract(s,    tmp, token) {
        gsub(/[ \t\r\n]+/, " ", s)
        tmp = s
        while (match(tmp, /GetSection *\( *(nameof\( *[A-Za-z_][A-Za-z0-9_.]* *\)|[A-Za-z_][A-Za-z0-9_.]*\.SectionName|"[^"]*")/)) {
          token = substr(tmp, RSTART, RLENGTH)
          sub(/^GetSection *\( */, "", token)
          if (index(token, "nameof(") == 1) {
            sub(/^nameof\( */, "", token)
            sub(/ *\).*/, "", token)
            print token
          } else if (index(token, "\"") == 1) {
            gsub(/"/, "", token)
            print token
          } else {
            sub(/\.SectionName.*/, "", token)
            print token
          }
          tmp = substr(tmp, RSTART + 1)
        }
        tmp = s
        while (match(tmp, /BindConfiguration *\( *(nameof\( *[A-Za-z_][A-Za-z0-9_.]* *\)|[A-Za-z_][A-Za-z0-9_.]*\.SectionName|"[^"]*")/)) {
          token = substr(tmp, RSTART, RLENGTH)
          sub(/^BindConfiguration *\( */, "", token)
          if (index(token, "nameof(") == 1) {
            sub(/^nameof\( */, "", token)
            sub(/ *\).*/, "", token)
            print token
          } else if (index(token, "\"") == 1) {
            gsub(/"/, "", token)
            print token
          } else {
            sub(/\.SectionName.*/, "", token)
            print token
          }
          tmp = substr(tmp, RSTART + 1)
        }
      }
    '
}

# Bound section names: Type.SectionName used in GetSection/BindConfiguration, or a quoted section there.
bound_sections_from_source() {
  local typemap typ sec raw
  typemap=$(type_section_map "${1:-$ROOT}")
  scan_bind_calls "${1:-$ROOT}" \
    | while IFS= read -r typ || [ -n "$typ" ]; do
        [ -n "$typ" ] || continue
        if [[ "$typ" == *.* ]]; then
          typ="${typ##*.}"
        fi
        # A typemap hit means this was Type.SectionName; a miss is a quoted section name already.
        sec=$(printf '%s\n' "$typemap" | awk -F '\t' -v t="$typ" '$1 == t { print $2; exit }')
        if [ -n "$sec" ]; then
          printf '%s\n' "$sec"
        else
          printf '%s\n' "$typ"
        fi
      done
}

allowed=$(allowlist_sections | LC_ALL=C sort -u)
bound=$(bound_sections_from_source | LC_ALL=C sort -u)
out=''; argv=''
calls=()
run_index=-1

# Sanity: the scanner must actually see the sections known to be bound, or a broken scan would pass.
for sec in Alpaca ApiKeys Backtest Cors Database History ScanRetention Scanner SyntheticMarket; do
  check "the source scan found the bound $sec section" has_word "$bound" "$sec"
done

while IFS= read -r sec || [ -n "$sec" ]; do
  [ -n "$sec" ] || continue
  check "the allowlist includes the bound $sec section" has_word "$allowed" "$sec"
done <<<"$bound"

# A GetSection / BindConfiguration call split across lines must still be detected.
FIX="$W/fixture"
mkdir -p "$FIX/src"
cat > "$FIX/src/SplitCall.cs" << 'CS'
namespace Fixture;

public sealed class SplitCallOptions
{
    public const string SectionName = "SplitCall";
}

public static class SplitCallExtensions
{
    public static void BindSplit(IConfiguration configuration)
    {
        configuration.GetSection(
            SplitCallOptions.SectionName);
        configuration.BindConfiguration(
            "QuotedSplit");
        configuration.GetSection
            ("SplitBeforeParen");
        configuration.GetSection(
            nameof(NameOfOptions));
    }
}

public sealed class NameOfOptions
{
    public const string SectionName = "NameOfSection";
}
CS
split_bound=$(bound_sections_from_source "$FIX" | LC_ALL=C sort -u)
check 'the source scan finds a GetSection call split across lines' has_word "$split_bound" SplitCall
check 'the source scan finds a BindConfiguration call split across lines' has_word "$split_bound" QuotedSplit
check 'the source scan finds GetSection with a break before the parenthesis' has_word "$split_bound" SplitBeforeParen
check 'the source scan finds a GetSection(nameof(Type)) call' has_word "$split_bound" NameOfSection

# --- Happy path: the exact argv AppServer needs, and no values on the command line --------------------------------
run wheel-strategy-dashboard:dev
check "it starts the named image (got $rc)" is "$rc" 0
check 'the happy-path argv is exact: --rm --network host --name --label, the run config, --, then the image' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" \
  -e ASPNETCORE_URLS \
  -e DOTNET_ENVIRONMENT \
  -e ApiKeys__Keys__0__Key \
  -e ApiKeys__Keys__0__Name \
  -e ApiKeys__Keys__0__Permissions__0 \
  -e Database__ConnectionString \
  -e History__ReadEnabled \
  -e Logging__Console__LogLevel__Default \
  -e Scanner__ScheduleEnabled \
  -- \
  wheel-strategy-dashboard:dev
check 'the pre-run removal stops a stale container with the same name' expect_call_before_run stop -- "$TEST_NAME"
check 'the pre-run removal force-removes a stale container with the same name' expect_call_before_run rm -f -- "$TEST_NAME"
check 'the pre-run sweep lists containers with the leftover label' expect_call ps -aq --filter "label=dev.wheel-strategy-dashboard.run-app-image"
check 'the pre-run sweep force-removes the labelled leftover' expect_call rm -f -- "$STALE_ID"
check 'the EXIT trap stops or removes the container after docker run' expect_cleanup_after_run
check 'the synthetic key value is not on the docker command line or in the script output' lacks_leaks
check 'ASPNETCORE_URLS value is not on the docker command line' lacks "$argv" "$URL"
check 'the connection string is not on the docker command line' lacks "$argv" "wheel-ci"
check 'GITHUB_TOKEN is not a forwarded name' lacks_word "$argv" GITHUB_TOKEN
check 'the GITHUB_TOKEN value is absent' lacks "$argv" "$GHTOK"
check 'a leading-__ process variable is not forwarded' lacks_word "$argv" __SHOULD_NOT_FORWARD
check 'npm_config__authToken is not forwarded (not a documented prefix)' lacks_word "$argv" npm_config__authToken
check 'HOME is not forwarded' lacks_word "$argv" HOME
check 'PATH is not forwarded' lacks_word "$argv" PATH

# Generated name when RUN_APP_IMAGE_NAME is unset: prefix, pid, random suffix.
extra_env=(ASPNETCORE_URLS="$URL")
# run_raw would default the name; call the script with the name unset explicitly.
n=$((n + 1)); export CASE_DIR="$W/c$n"
mkdir -p "$CASE_DIR"
clear_case_env
export ASPNETCORE_URLS="$URL"
bash "$SCRIPT" wheel-strategy-dashboard:dev > "$CASE_DIR/out" 2>&1
rc=$?
slurp out "$CASE_DIR/out"
load_calls
generated=""
if [ -n "$argv" ]; then
  # word after --name
  generated=$(printf '%s\n' "$argv" | awk 'p{print; exit} $0=="--name"{p=1}')
fi
check "a start without RUN_APP_IMAGE_NAME still launches (got $rc)" is "$rc" 0
check 'the generated container name uses the run-app-image prefix, pid and a suffix' generated_name_ok

# --- Every bound section, including the Backtest band BacktestRoutesTests sets -----------------------------------
extra_env=(
  ASPNETCORE_URLS="$URL"
  DOTNET_ENVIRONMENT=Staging
  Alpaca__KeyId="$AKID"
  ApiKeys__Keys__0__Key="$KEY"
  Backtest__StrikeBandPercent=10
  Cors__AllowedOrigins__0='http://127.0.0.1:5173'
  Database__ConnectionString="$DB"
  History__ReadEnabled=false
  Logging__Console__LogLevel__Default=Trace
  ScanRetention__Days=30
  Scanner__ScheduleEnabled=false
  SyntheticMarket__Seed=1
)
run_raw wheel-strategy-dashboard:dev
check "a start with every bound section still launches (got $rc)" is "$rc" 0
check 'the all-sections argv is exact, including Backtest__StrikeBandPercent' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" \
  -e ASPNETCORE_URLS \
  -e DOTNET_ENVIRONMENT \
  -e Alpaca__KeyId \
  -e ApiKeys__Keys__0__Key \
  -e Backtest__StrikeBandPercent \
  -e Cors__AllowedOrigins__0 \
  -e Database__ConnectionString \
  -e History__ReadEnabled \
  -e Logging__Console__LogLevel__Default \
  -e ScanRetention__Days \
  -e Scanner__ScheduleEnabled \
  -e SyntheticMarket__Seed \
  -- \
  wheel-strategy-dashboard:dev
check 'Backtest__StrikeBandPercent is forwarded by name' has_word "$argv" Backtest__StrikeBandPercent
check 'the Backtest band value 10 is not on the docker command line' lacks_word "$argv" 10
check 'the all-sections start does not leak the key' lacks_leaks

# --- Refusals -----------------------------------------------------------------------------------------------------
extra_env=(ASPNETCORE_URLS="$URL" ApiKeys__Keys__0__Key="$KEY")
run_raw
check "with no image argument it fails (got $rc)" is "$rc" 1
check 'it says how to call it' has "$out" 'usage: scripts/run-app-image.sh <image>'
check 'the no-image refusal does not leak the key' lacks_leaks

extra_env=(ASPNETCORE_URLS="$URL" ApiKeys__Keys__0__Key="$KEY")
run_raw wheel-strategy-dashboard:dev extra
check "an unexpected extra argument fails (got $rc)" is "$rc" 2
check 'the extra-argument refusal names the usage' has "$out" 'unexpected arguments'
check 'the extra-argument refusal does not leak the key' lacks_leaks

extra_env=(ApiKeys__Keys__0__Key="$KEY" npm_config__authToken="$NPM")
run_raw wheel-strategy-dashboard:dev
check "with no ASPNETCORE_URLS it fails (got $rc)" is "$rc" 1
check 'it says AppServer must hand the URL' has "$out" 'ASPNETCORE_URLS is unset'
check 'it does not invoke docker when the URL is missing' is "$argv" ''
check 'the missing-URL path does not leak a key or token' lacks_leaks

# Loopback guard: --network host would otherwise expose every interface.
LOOPBACK_ERR='run-app-image.sh: ASPNETCORE_URLS must bind 127.0.0.1, localhost or [::1]; --network host would otherwise expose every interface.'
for bad in \
  'http://0.0.0.0:8080' \
  'http://+:8080' \
  'http://*:8080' \
  '+' \
  '*' \
  '0.0.0.0' \
  'junk' \
  'http://192.168.0.1:80'
do
  extra_env=(ASPNETCORE_URLS="$bad" ApiKeys__Keys__0__Key="$KEY")
  run_raw wheel-strategy-dashboard:dev
  check "a non-loopback ASPNETCORE_URLS is refused (got $rc)" is "$rc" 1
  check 'the non-loopback refusal names the loopback rule' has "$out" "$LOOPBACK_ERR"
  check 'the non-loopback refusal does not invoke docker' is "$argv" ''
  check 'the non-loopback refusal does not leak the key' lacks_leaks
done

# A mixed list with one non-loopback URL is refused (the later bound must not sneak through).
extra_env=(ASPNETCORE_URLS="http://127.0.0.1:1;http://0.0.0.0:2" ApiKeys__Keys__0__Key="$KEY")
run_raw wheel-strategy-dashboard:dev
check "a mixed loopback and non-loopback list is refused (got $rc)" is "$rc" 1
check 'the mixed-list refusal names the loopback rule' has "$out" "$LOOPBACK_ERR"
check 'the mixed-list refusal does not invoke docker' is "$argv" ''
check 'the mixed-list refusal does not leak the key' lacks_leaks

# Accepted loopback forms other than AppServer's 127.0.0.1.
for good in 'http://localhost:34567' 'http://[::1]:34567' 'https://127.0.0.1:34567' \
            'http://127.0.0.1:1;http://localhost:2'
do
  extra_env=(ASPNETCORE_URLS="$good")
  run_raw wheel-strategy-dashboard:dev
  check "a loopback ASPNETCORE_URLS is accepted (got $rc)" is "$rc" 0
  check 'a loopback start still uses --network host, --name, --label and -- before the image' expect_argv \
    run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" -e ASPNETCORE_URLS -- wheel-strategy-dashboard:dev
done

# A no-key start (ApiKeyStartupTests.Start_ShouldExitNonZero_WhenNoKeyIsConfigured) must still launch.
extra_env=(ASPNETCORE_URLS="$URL")
run_raw wheel-strategy-dashboard:dev
check "a start with only ASPNETCORE_URLS still launches (got $rc)" is "$rc" 0
check 'a no-key start forwards only ASPNETCORE_URLS, then -- and the image' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" -e ASPNETCORE_URLS -- wheel-strategy-dashboard:dev
check 'it does not invent an ApiKeys variable' lacks "$argv" "ApiKeys__"

# AllowedHosts is a single name, not a Section__Key, and a keyless Production image needs it forwarded.
extra_env=(ASPNETCORE_URLS="$URL" AllowedHosts=localhost)
run_raw wheel-strategy-dashboard:dev
check "a start that sets AllowedHosts still launches (got $rc)" is "$rc" 0
check 'AllowedHosts is forwarded by name' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" -e ASPNETCORE_URLS -e AllowedHosts -- wheel-strategy-dashboard:dev
check 'DOTNET_ENVIRONMENT is omitted when unset' lacks_word "$argv" DOTNET_ENVIRONMENT

# ASPNETCORE_ENVIRONMENT is forwarded when set, and DOTNET_ENVIRONMENT is still omitted if unset.
extra_env=(ASPNETCORE_URLS="$URL" ASPNETCORE_ENVIRONMENT=Staging)
run_raw wheel-strategy-dashboard:dev
check "ASPNETCORE_ENVIRONMENT is forwarded when set (got $rc)" is "$rc" 0
check 'ASPNETCORE_ENVIRONMENT appears after ASPNETCORE_URLS, before --' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" -e ASPNETCORE_URLS -e ASPNETCORE_ENVIRONMENT -- wheel-strategy-dashboard:dev

# --- Two keys, like the auth tests --------------------------------------------------------------------------------
extra_env=(
  ASPNETCORE_URLS="$URL"
  DOTNET_ENVIRONMENT=Staging
  ApiKeys__Keys__0__Name=reader
  ApiKeys__Keys__0__Key="$KEY"
  ApiKeys__Keys__0__Permissions__0="$PERM_R"
  ApiKeys__Keys__1__Name=writer
  ApiKeys__Keys__1__Key="$KEY2"
  ApiKeys__Keys__1__Permissions__0="$PERM_W"
)
run_raw ghcr.io/marqspec/app:0.1.0
check "a two-key start uses the given image tag (got $rc)" is "$rc" 0
check 'the two-key argv is exact, including both keys and the second Permissions' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" \
  -e ASPNETCORE_URLS \
  -e DOTNET_ENVIRONMENT \
  -e ApiKeys__Keys__0__Key \
  -e ApiKeys__Keys__0__Name \
  -e ApiKeys__Keys__0__Permissions__0 \
  -e ApiKeys__Keys__1__Key \
  -e ApiKeys__Keys__1__Name \
  -e ApiKeys__Keys__1__Permissions__0 \
  -- \
  ghcr.io/marqspec/app:0.1.0
check 'the first key value is absent from argv' lacks "$argv" "$KEY"
check 'the first key value is absent from output' lacks "$out" "$KEY"
check 'the second key value is absent from argv' lacks "$argv" "$KEY2"
check 'the second key value is absent from output' lacks "$out" "$KEY2"

# docker run exits on its own with a given status (including >= 128, as when the API is
# SIGKILL'd after an unhandled start-up exception). GNU timeout 5 keeps a hang from
# stalling the suite (timeout exits 124).
run_exits() {
  n=$((n + 1)); export CASE_DIR="$W/c$n"
  mkdir -p "$CASE_DIR"
  clear_case_env
  export ASPNETCORE_URLS="$URL"
  default_container_name
  export DOCKER_STUB_EXIT="$1"
  timeout 5 bash "$SCRIPT" wheel-strategy-dashboard:dev > "$CASE_DIR/out" 2>&1
  rc=$?
  slurp out "$CASE_DIR/out"
  load_calls
}

# --- Client exit status, including >= 128, must be propagated without hanging --------------------------------
run_exits 137
check "docker run exiting 137 on its own makes the helper exit 137 promptly (got $rc)" is "$rc" 137
check 'a 137 exit still uses -- before the image' expect_argv \
  run --rm --network host --name "$TEST_NAME" --label "$TEST_LABEL" -e ASPNETCORE_URLS -- wheel-strategy-dashboard:dev
check 'a 137 exit does not leak the key' lacks_leaks

run_exits 1
check "docker run exiting 1 makes the helper exit 1 (got $rc)" is "$rc" 1
check 'a 1 exit does not leak the key' lacks_leaks

# --- INT/TERM to the helper PID while docker run is still in flight ------------------------------------------
run_signalled TERM 143
check "TERM to the helper PID exits 143 promptly (got signal-result=$signal_result rc=$rc)" is "$signal_result" "exited 143"
check 'TERM to the helper PID still stops or removes the container' expect_cleanup_after_run
check 'the TERM path does not leak the key' lacks_leaks

run_signalled INT 130
check "INT to the helper PID exits 130 promptly (got signal-result=$signal_result rc=$rc)" is "$signal_result" "exited 130"
check 'INT to the helper PID still stops or removes the container' expect_cleanup_after_run
check 'the INT path does not leak the key' lacks_leaks

if [ "$fail" -ne 0 ]; then
  echo "::error::FAILED  $fail of $cases run-app-image.sh checks"
  exit 1
fi
echo "ok    $cases checks"
