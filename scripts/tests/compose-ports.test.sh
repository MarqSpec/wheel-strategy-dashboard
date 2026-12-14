#!/usr/bin/env bash
# Proves NFR-6: every port a compose file publishes is bound to 127.0.0.1, so nothing the stack runs answers from the
# network the machine is on (CONVENTIONS.md §12). It reads every compose file at the
# repository root (any *compose*.y[a]ml, so a renamed file stays covered; compose.yaml must be among them) with
# PyYAML and fails when:
#
#   P1  a short-syntax port ("HOST_IP:HOST:CONTAINER") does not start with exactly 127.0.0.1: no address at all (a
#       bare number, "HOST:CONTAINER"), any other address (0.0.0.0, ::, ::1, 127.0.0.10), or one set by a variable
#   P2  a long-syntax port does not carry host_ip: 127.0.0.1, exactly
#   P3  a service sets network_mode: host, which publishes every port the container opens on every interface
#   P4  a file publishes no port at all, an entry is neither a string, a number nor a mapping, or a file is missing:
#       a check that reports absence must first prove it read something (CONVENTIONS.md §8.4)
#
# Each rule is also proven here: the same check over a copy of the files with one change must find exactly the rule
# that change breaks, and a change the rules allow must pass. P1 and P4 are proven on every file it reads, so a file
# added beside compose.yaml is held by the same cases without naming it here, and the test runs wherever compose.yaml
# does. One Python process runs every case.
set -uo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$DIR/../.."
# A Windows Python reads a /c/... path only in its C:/... spelling.
if command -v cygpath >/dev/null 2>&1; then ROOT="$(cygpath -m "$ROOT")"; fi

# A Windows Store stub answers `command -v python3` and then does nothing, so the import itself is the check.
py=""
for cand in python3 python; do
  if command -v "$cand" >/dev/null 2>&1 && "$cand" -c 'import yaml' >/dev/null 2>&1; then py="$cand"; break; fi
done
if [ -z "$py" ]; then
  echo "compose-ports.test.sh needs Python 3 with PyYAML: python3 -m pip install pyyaml (or: sudo apt-get install -y python3-yaml)" >&2
  exit 1
fi

W="$(mktemp -d)"
trap 'rm -rf "$W"' EXIT

fail=0
cases=0
check() { # <status> <what> [detail]: one case the Python program decided
  cases=$((cases + 1))
  if [ "$1" = ok ]; then printf 'ok    %s\n' "$2"; else printf '::error::FAIL  %s\n%s\n' "$2" "${3:-}"; fail=1; fi
}

# The program on standard input, its answers to a file: no here-document inside a command substitution.
"$py" - "$ROOT" > "$W/results" 2>&1 <<'PY'
import copy
import re
import sys
from pathlib import Path

import yaml

ROOT = Path(sys.argv[1])
REQUIRED = ("compose.yaml",)
# The whole entry, anchored at both ends: 127.0.0.1, then a host port (empty means any free one), then the container
# port, with an optional /protocol. 127.0.0.10 and a variable that may expand to 127.0.0.1 are refused.
LOOPBACK = re.compile(r"\A127\.0\.0\.1:[0-9-]*:[0-9-]+(/(tcp|udp|sctp))?\Z")


def files():
    names = sorted({p.name for pattern in ("*compose*.yaml", "*compose*.yml") for p in ROOT.glob(pattern)})
    return {name: yaml.safe_load((ROOT / name).read_text(encoding="utf-8")) for name in names}


def findings(docs):
    """Every rule the compose documents break, as (rule, where) pairs."""
    out = []
    for name in REQUIRED:
        if name not in docs:
            out.append(("P4", f"{name} is missing"))
    for name, doc in docs.items():
        published = 0
        services = (doc or {}).get("services") or {}
        if not isinstance(services, dict):
            out.append(("P4", f"{name}: services is not a mapping"))
            continue
        for service, spec in services.items():
            spec = spec or {}
            where = f"{name} :: {service}"
            if str(spec.get("network_mode", "")).strip() == "host":
                out.append(("P3", f"{where}: network_mode: host"))
            ports = spec.get("ports") or []
            if not isinstance(ports, list):
                out.append(("P4", f"{where}: ports is not a list"))
                continue
            for entry in ports:
                published += 1
                if isinstance(entry, bool) or not isinstance(entry, (str, int, dict)):
                    out.append(("P4", f"{where}: {entry!r} is not a port"))
                elif isinstance(entry, dict):
                    if entry.get("host_ip") != "127.0.0.1":
                        out.append(("P2", f"{where}: {entry!r} has host_ip {entry.get('host_ip')!r}"))
                elif not LOOPBACK.match(str(entry).strip()):
                    out.append(("P1", f"{where}: {entry!r} is not bound to 127.0.0.1"))
        if published == 0:
            out.append(("P4", f"{name} publishes no port"))
    return out


def svc(docs, name, service):
    return docs[name]["services"][service]


def first_publisher(docs, name):
    """The first service in a file that publishes a port: the one each per-file case changes."""
    return next(service for service, spec in docs[name]["services"].items() if (spec or {}).get("ports"))


def set_port(value, name="compose.yaml", service="wheelstrategydashboard.api"):
    def change(docs):
        svc(docs, name, service or first_publisher(docs, name))["ports"] = [value]
    return change


def no_ports(name):
    def change(docs):
        for spec in docs[name]["services"].values():
            spec.pop("ports", None)
    return change


def host_network(docs):
    svc(docs, "compose.yaml", "postgres")["network_mode"] = "host"


def drop(name):
    def change(docs):
        del docs[name]
    return change


real = files()
found = findings(real)
print(f"real\t{'ok' if not found else 'fail'}\t" + "; ".join(f"{r} {w}" for r, w in found))
counted = sum(len((s or {}).get("ports") or []) for d in real.values() for s in ((d or {}).get("services") or {}).values())
print(f"read\t{'ok' if counted >= 3 else 'fail'}\t{len(real)} files ({', '.join(real)}), {counted} published ports")

# (what, change, the one rule it must break; None means it must pass)
CASES = [
    ("P1 a port published on every interface (0.0.0.0)", set_port("0.0.0.0:5080:8080"), "P1"),
    ("P1 a port with no address (HOST:CONTAINER)", set_port("5080:8080"), "P1"),
    ("P1 a bare container port", set_port(8080), "P1"),
    ("P1 a port on IPv6 any (::)", set_port("[::]:5080:8080"), "P1"),
    ("P1 a port on IPv6 loopback (::1), not 127.0.0.1", set_port("[::1]:5080:8080"), "P1"),
    ("P1 an address that only starts like loopback (127.0.0.10)", set_port("127.0.0.10:5080:8080"), "P1"),
    ("P1 an address set by a variable", set_port("${BIND:-127.0.0.1}:5080:8080"), "P1"),
    ("P1 a variable before the address", set_port("${PREFIX:-}127.0.0.1:5080:8080"), "P1"),
    ("P2 a long-syntax port with no host_ip", set_port({"target": 8080, "published": 5080}), "P2"),
    ("P2 a long-syntax port on 0.0.0.0", set_port({"target": 8080, "published": 5080, "host_ip": "0.0.0.0"}), "P2"),
    ("P3 a service on the host's network", host_network, "P3"),
    ("P4 a required compose file that is missing", drop("compose.yaml"), "P4"),
    ("P4 an entry that is not a port", set_port(["127.0.0.1:5080:8080"]), "P4"),
    ("allowed: a long-syntax port on 127.0.0.1",
     set_port({"target": 8080, "published": 5080, "host_ip": "127.0.0.1"}), None),
    ("allowed: 127.0.0.1 with any free host port", set_port("127.0.0.1::8080"), None),
    ("allowed: 127.0.0.1 with a protocol", set_port("127.0.0.1:5080:8080/tcp"), None),
    ("allowed: no change", lambda docs: None, None),
]
# P1 and P4 on every file read, compose.yaml included.
for name in real:
    CASES.append((f"P1 a port in {name} published on every interface", set_port("0.0.0.0:9:9", name, None), "P1"))
    CASES.append((f"P4 {name} publishing nothing", no_ports(name), "P4"))

for what, change, rule in CASES:
    docs = copy.deepcopy(real)
    before = repr(docs)
    change(docs)
    landed = rule is None or repr(docs) != before
    rules = sorted({r for r, _ in findings(docs)})
    want = [] if rule is None else [rule]
    status = "ok" if landed and rules == want else "fail"
    print(f"{what}\t{status}\twanted {want or 'none'}, found {rules or 'none'}{'' if landed else ' (the change did not land)'}")
PY
status=$?

if [ "$status" -ne 0 ]; then
  check fail "the Python program ran" "$(cat "$W/results")"
else
  while IFS=$'\t' read -r what result detail; do
    check "$result" "$what" "$detail"
  done < "$W/results"
fi

# 2 checks of the real files, 17 fixed cases and 2 per file: 21 with compose.yaml alone.
if [ "$fail" -ne 0 ] || [ "$cases" -lt 21 ]; then
  echo "compose-ports.test.sh: FAILED ($cases cases)" >&2
  exit 1
fi
echo "compose-ports.test.sh: all $cases cases passed"
