#!/usr/bin/env python3
"""Test sharding for CI (#5261).

  ci-shard.py filter <project> <shard>   print the `dotnet test --filter` expression for a shard
  ci-shard.py --self-test                check scripts/ci-shards.json against the test sources

A test belongs to the first shard (in file order) whose namespace prefix matches;
the shard with an empty list takes the rest. So every test runs in exactly one
shard by construction, and a new namespace lands in the catch-all shard.
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CONFIG = json.loads((ROOT / "scripts" / "ci-shards.json").read_text(encoding="utf-8"))


def shards(project):
    cfg = {k: v for k, v in CONFIG[project].items() if not k.startswith("_")}
    return cfg


def clause(project, prefix):
    return f"FullyQualifiedName~{project}.{prefix}."


def shard_filter(project, shard):
    cfg = shards(project)
    names = list(cfg)
    earlier = [p for n in names[: names.index(shard)] for p in cfg[n]]
    mine = cfg[shard]
    parts = []
    if mine:
        parts.append("(" + "|".join(clause(project, p) for p in mine) + ")")
        skip = earlier
    else:
        skip = [p for n in names for p in cfg[n]]
    parts += [clause(project, p).replace("~", "!~") for p in skip]
    return "&".join(parts) if parts else "FullyQualifiedName~."


def shard_of(project, namespace, cfg=None):
    cfg = cfg or shards(project)
    rel = namespace[len(project) + 1:] + "."
    for name, prefixes in cfg.items():
        if any(rel.startswith(p + ".") for p in prefixes):
            return name
    return next(n for n, p in cfg.items() if not p)


def self_test():
    errors = []
    for project in [k for k in CONFIG if not k.startswith("_")]:
        cfg = shards(project)
        empty = [n for n, p in cfg.items() if not p]
        if len(empty) != 1 or list(cfg)[-1] != empty[0]:
            errors.append(f"{project}: exactly one catch-all shard (empty list), and it must be last")
        namespaces = set()
        for f in (ROOT / project).rglob("*.cs"):
            if "obj" in f.parts or "bin" in f.parts:
                continue
            m = re.search(r"^namespace\s+([\w.]+)", f.read_text(encoding="utf-8", errors="replace"), re.M)
            if m:
                namespaces.add(m.group(1))
        used = {n: 0 for n in cfg}
        for ns in namespaces:
            used[shard_of(project, ns, cfg)] += 1
        for n, c in used.items():
            if c == 0:
                errors.append(f"{project}: shard '{n}' matches no test namespace")
        for n, prefixes in cfg.items():
            for p in prefixes:
                if not any((x + ".").startswith(f"{project}.{p}.") for x in namespaces):
                    errors.append(f"{project}: prefix '{p}' of shard '{n}' matches no namespace")
        print(f"{project}: " + ", ".join(f"{n}={c} namespaces" for n, c in used.items()))
    for name, required in (("ci.yml", ("core-tests", "api-tests", "bot-server-gate")), ("client-contract.yml", ("client-contract",))):
        ci = (ROOT / ".github" / "workflows" / name).read_text(encoding="utf-8")
        for job, body in re.findall(r"^  ([\w-]+):\n((?:    .*\n|\n)+)", ci, re.M):
            limit = re.search(r"^    timeout-minutes: (\d+)", body, re.M)
            env = re.search(r"^      JOB_LIMIT_MIN: (\d+)", body, re.M)
            if env and (not limit or limit.group(1) != env.group(1)):
                errors.append(f"{name} job {job}: JOB_LIMIT_MIN {env.group(1)} differs from timeout-minutes")
            if limit and not env and job in required:
                errors.append(f"{name} job {job}: no JOB_LIMIT_MIN")
    if errors:
        print("\n".join(errors))
        return 1
    return 0


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        sys.exit(self_test())
    if len(sys.argv) == 4 and sys.argv[1] == "filter":
        print(shard_filter(sys.argv[2], sys.argv[3]))
        sys.exit(0)
    print(__doc__)
    sys.exit(2)
