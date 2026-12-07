#!/usr/bin/env python3
"""Banned-API baseline (#4467). See Majik.Core.Analyzers/README.md.

--update   rebuild the solution and rewrite each BannedApiBaseline.tsv
           from what the analyzers report. Refuses to raise the total of any
           symbol (a moved or renamed file keeps the total, so it passes);
           --allow-growth overrides, for a newly banned member.
--check    compare the baselines with the reports of the last build made with
           -p:BannedApiReport=true. Rows that allow more uses than there are
           become warnings; rows that allow fewer fail.
"""

import argparse
import collections
import json
import os
import re
import subprocess
import sys
from urllib.parse import urlparse
from urllib.request import url2pathname

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROJECTS = [
    "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.TestSupport",
    "Majik.Core.Tests", "Majik.Core.Api.Tests", "Majik.Bot.Tests", "Majik.Bot.Tests.Integration",
]
RULES = {"RS0030", "MJKB01", "MJKB02", "MJKB03", "MJKB04", "MJKB05", "MJKB06", "MJKB08", "MJKB09"}
HEADER = (
    "# #4467 — existing uses of banned members: symbol<TAB>file<TAB>count. Counts only go down.\n"
    "# Regenerate with: python scripts/banned-api-baseline.py --update\n"
)


def key_of(symbol):
    """A constructor, named with its whole parameter list, is counted as "new Type"
    (as BannedApiBaselineSuppressor does)."""
    constructor = re.match(r"^(\w+)\.\1\(", symbol)
    return "new " + constructor.group(1) if constructor else symbol


def path_of(project, name):
    return os.path.join(ROOT, project, name)


def rows(path):
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            parts = line.rstrip("\r\n").split("\t")
            if len(parts) >= 3 and not parts[0].startswith("#"):
                yield parts


def baseline(project):
    return {(s, f): int(n) for s, f, n in rows(path_of(project, "BannedApiBaseline.tsv"))}


def reported(project):
    """(symbol, file) -> uses, from the project's SARIF report, funnels left out."""
    report = path_of(project, os.path.join("obj", "banned-api.sarif"))
    funnels = {(s, f) for s, f, _ in rows(path_of(project, "BannedApiFunnels.tsv"))}
    with open(report, encoding="utf-8-sig") as f:
        log = json.load(f)

    uses = collections.Counter()
    for run in log["runs"]:
        for result in run["results"]:
            if result["ruleId"] not in RULES:
                continue
            symbol = key_of(re.search(r"'([^']*)'", result["message"]["text"]).group(1))
            uri = result["locations"][0]["physicalLocation"]["artifactLocation"]["uri"]
            source = url2pathname(urlparse(uri).path)
            file = os.path.relpath(source, os.path.join(ROOT, project)).replace(os.sep, "/")
            if (symbol, file) not in funnels:
                uses[(symbol, file)] += 1
    return uses


def totals(counts):
    by_symbol = collections.Counter()
    for (symbol, _), n in counts.items():
        by_symbol[symbol] += n
    return by_symbol


def update(allow_growth):
    for project in PROJECTS:
        report = path_of(project, os.path.join("obj", "banned-api.sarif"))
        if os.path.exists(report):
            os.remove(report)

    subprocess.run(
        ["dotnet", "build", os.path.join(ROOT, "Majik.sln"),
         "--no-incremental", "-p:BannedApiReport=true", "-p:TreatWarningsAsErrors=false",
         "--verbosity", "quiet", "-clp:ErrorsOnly"],
        check=True)

    found = {project: reported(project) for project in PROJECTS}
    grown = []
    for project in PROJECTS:
        before = totals(baseline(project))
        for symbol, n in sorted(totals(found[project]).items()):
            if n > before[symbol]:
                grown.append(f"{project}: {symbol}: {before[symbol]} -> {n}")
    if grown and not allow_growth:
        sys.exit("The baseline only shrinks; use the replacement named in BannedSymbols.txt:\n  "
                 + "\n  ".join(grown))

    for project in PROJECTS:
        with open(path_of(project, "BannedApiBaseline.tsv"), "w", encoding="utf-8", newline="\n") as f:
            f.write(HEADER)
            for (symbol, file), n in sorted(found[project].items(), key=lambda r: (r[0][1], r[0][0])):
                f.write(f"{symbol}\t{file}\t{n}\n")
        print(f"{project}: {sum(found[project].values())} uses in {len(found[project])} rows")

    print("\nPer symbol (all projects):")
    combined = collections.Counter()
    for counts in found.values():
        combined.update(totals(counts))
    for symbol, n in sorted(combined.items()):
        print(f"{n:6}  {symbol}")


def check():
    failed = False
    checked = 0
    for project in PROJECTS:
        if not os.path.exists(path_of(project, os.path.join("obj", "banned-api.sarif"))):
            continue
        checked += 1
        allowed, found = baseline(project), reported(project)
        for key in sorted(set(allowed) | set(found), key=lambda k: (k[1], k[0])):
            symbol, file = key
            have, may = found.get(key, 0), allowed.get(key, 0)
            if have > may:
                failed = True
                print(f"::error file={project}/{file}::{symbol}: {have} uses, baseline {may}")
            elif have < may:
                print(f"::warning file={project}/{file}::{symbol}: {have} uses, baseline {may}. "
                      "Lower it: python scripts/banned-api-baseline.py --update")
    if not checked:
        sys.exit("No banned-api.sarif found: build with -p:BannedApiReport=true first.")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--update", action="store_true")
    mode.add_argument("--check", action="store_true")
    parser.add_argument("--allow-growth", action="store_true")
    args = parser.parse_args()
    if args.update:
        update(args.allow_growth)
    else:
        check()
